using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

// A fresh standalone Mono player. No plugin framework, OpenVR installation or game files.
public sealed class OpenXRProbe : MonoBehaviour
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr module);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Bind(IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadPixels(out ulong submitted, out ulong validPairs, out ulong lastDisplayTime, out int failure);

    IntPtr module;
    ReadPixels pixels;
    ulong scheduled, lastTime, lastFrame;

    object Status()
    {
        var args = new object[] { null };
        return (bool)read.Invoke(owner, args) ? args[0] : null;
    }

    static object Field(object value, string name)
    {
        return value.GetType().GetField(name, Instance).GetValue(value);
    }

    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    public Shader shader;
    object owner;
    MethodInfo pump, drain, read;
    Camera desktop;
    GameObject marker;
    RenderTexture bootstrap;
    bool stopping, done, exclusive;
    int passes, drains;
    string failure;

    void Start()
    {
        try
        {
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var loader = Path.Combine(root, "openxr_loader.dll");
            if (Application.isEditor || !File.Exists(loader) || File.Exists(Path.Combine(root, "openvr_api.dll")) ||
                Directory.Exists(Path.Combine(root, "BepInEx")) || !shader || !shader.isSupported)
                throw new InvalidOperationException("Expected an isolated probe player");
            desktop = new GameObject("Desktop").AddComponent<Camera>();
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.nearClipPlane = .05f;
            desktop.farClipPlane = 10;
            desktop.allowHDR = desktop.allowMSAA = false;
            marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.transform.position = new Vector3(0, 0, .4f);
            marker.transform.localScale = new Vector3(.08f, .08f, .01f);
            marker.GetComponent<Renderer>().sharedMaterial = new Material(shader) { color = Color.white };
            bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            // Restrict dependency lookup to the private fixture directory and System32.
            module = LoadLibraryExW(loader, IntPtr.Zero, 0x1100);
            if (module == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var bind = (Bind)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "ProbeBind"), typeof(Bind));
            pixels = (ReadPixels)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "ProbeRead"), typeof(ReadPixels));
            if (!bootstrap.Create() || bind(bootstrap.GetNativeTexturePtr()) != 1)
                throw new InvalidOperationException("Cannot bind scripted loader to Unity device");
            var assembly = Assembly.LoadFrom(Path.Combine(root, "UnityVRInjector.dll"));
            var type = assembly.GetType("Ugevr.OpenXRBuiltInOwner", true);
            pump = type.GetMethod("Pump", Instance);
            drain = type.GetMethod("TryDrain", Instance);
            read = type.GetMethod("Read", Instance);
            if (pump == null || drain == null || read == null) throw new MissingMethodException("Owner API");
            exclusive = true;
            owner = Activator.CreateInstance(type, Instance, null,
                new object[] { loader, new Func<bool>(() => exclusive), 1.0, true }, null);
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Fail(Exception ex)
    {
        if (failure == null) failure = ex.GetBaseException().ToString();
        stopping = true;
    }

    void LateUpdate()
    {
        if (done) return;
        if (!stopping)
        {
            try
            {
                if (++passes > 360) throw new TimeoutException("Missing completed projections");
                if (scheduled < 8)
                {
                    // Give each scheduled pair a distinct position. A delayed copy
                    // of a previous pair must fail even with correct frame metadata.
                    marker.transform.position = new Vector3(((int)scheduled * 4 - 14) * .4f / 128, 0, .4f);
                    if (pump.Invoke(owner, new object[] { desktop }).ToString() == "Submitted")
                    {
                        var frame = owner.GetType().GetProperty("LastScheduled", Instance).GetValue(owner, null);
                        var time = checked((ulong)(long)Field(frame, "DisplayTime"));
                        var number = (ulong)Field(frame, "Number");
                        if (time <= lastTime || number <= lastFrame)
                            throw new InvalidOperationException("Stale prediction");
                        lastTime = time;
                        lastFrame = number;
                        ++scheduled;
                    }
                    return;
                }
                // Do not stop while the last completion is still in Unity's queue.
                var status = Status();
                if (status == null) return;
                if (Field(status, "State").ToString() == "Failed")
                    throw new InvalidOperationException("Native frame failure " + Field(status, "LastOutcome"));
                stopping = (ulong)Field(status, "Finished") == lastFrame &&
                    Field(status, "LastOutcome").ToString() == "Submitted";
            }
            catch (Exception ex) { Fail(ex); }
            return;
        }
        try
        {
            if (owner != null && !(bool)drain.Invoke(owner, null))
            {
                if (++drains < 120) return;
                throw new TimeoutException("Render owner did not drain");
            }
            exclusive = false;
            if (bootstrap) { bootstrap.Release(); Destroy(bootstrap); }
            if (failure == null)
            {
                ulong submitted, valid, time;
                int error;
                var status = Status();
                if (status == null || Field(status, "State").ToString() != "Drained" ||
                    (int)Field(status, "Failure") != int.MinValue)
                    throw new InvalidOperationException("Missing clean drain");
                foreach (var name in new[] { "DestroyColor", "DestroySpace", "DestroySession", "DestroyInstance" })
                    if ((int)Field(status, name) != 0) throw new InvalidOperationException(name + " failed");
                if (pixels(out submitted, out valid, out time, out error) != 1 || error != 0 ||
                    submitted != scheduled || valid != submitted || time != lastTime || !desktop || !desktop.enabled ||
                    desktop.targetTexture || desktop.transform.position != Vector3.zero ||
                    desktop.transform.rotation != Quaternion.identity)
                    throw new InvalidOperationException("Invalid stereo evidence or restoration " +
                        submitted + "/" + valid + " time=" + time + " failure=" + error);
                Debug.Log("OPENXR_PROBE_OK pairs=" + valid + " time=" + time + " passes=" + passes);
            }
        }
        catch (Exception ex) { Fail(ex); }
        if (!exclusive && module != IntPtr.Zero && !FreeLibrary(module) && failure == null)
            failure = "Could not release the probe loader";
        done = true;
        if (failure != null) Debug.LogError("OPENXR_PROBE_FAILED " + failure);
        Application.Quit(failure == null ? 0 : 1);
    }
}
