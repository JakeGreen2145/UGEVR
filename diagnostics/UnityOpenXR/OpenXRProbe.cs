using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

// A fresh standalone Mono player. No plugin framework, OpenVR installation or game files.
public sealed class OpenXRProbe : MonoBehaviour
{
    [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeBind(IntPtr texture);
    [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ProbeRead(out ulong submitted, out ulong validPairs, out ulong lastDisplayTime, out int failure);

    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    public Shader shader;
    object owner;
    MethodInfo pump, drain, read;
    Camera desktop;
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
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.transform.position = new Vector3(0, 0, .4f);
            marker.transform.localScale = new Vector3(.08f, .08f, .01f);
            marker.GetComponent<Renderer>().sharedMaterial = new Material(shader) { color = Color.white };
            bootstrap = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            if (!bootstrap.Create() || ProbeBind(bootstrap.GetNativeTexturePtr()) != 1)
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
                pump.Invoke(owner, new object[] { desktop });
                // Scheduled submissions alone cannot qualify the run.
                var args = new object[] { null };
                if ((bool)read.Invoke(owner, args))
                {
                    var status = args[0];
                    var outcome = status.GetType().GetField("LastOutcome", Instance).GetValue(status);
                    if (outcome.ToString() == "Submitted" && passes >= 16) stopping = true;
                }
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
                if (ProbeRead(out submitted, out valid, out time, out error) != 1 || error != 0 ||
                    submitted < 2 || valid != submitted || time == 0 || !desktop || !desktop.enabled ||
                    desktop.targetTexture || desktop.transform.position != Vector3.zero ||
                    desktop.transform.rotation != Quaternion.identity)
                    throw new InvalidOperationException("Invalid stereo evidence or restoration " +
                        submitted + "/" + valid + " time=" + time + " failure=" + error);
                Debug.Log("OPENXR_PROBE_OK pairs=" + valid + " time=" + time + " passes=" + passes);
            }
        }
        catch (Exception ex) { Fail(ex); }
        done = true;
        if (failure != null) Debug.LogError("OPENXR_PROBE_FAILED " + failure);
        Application.Quit(failure == null ? 0 : 1);
    }
}
