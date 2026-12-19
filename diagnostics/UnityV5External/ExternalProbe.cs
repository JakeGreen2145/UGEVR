using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;

// Separate disposable scene. Only the packaged injector opens OpenXR.
// These rows prove retired projections, never compositor visibility.
public sealed class ExternalProbe : MonoBehaviour
{
    public Shader grid;
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Field(object value, string name) { return value.GetType().GetField(name, Fields).GetValue(value); }
    static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    [DllImport("UgevrV5Transport")] static extern int V5BoundAdapter(out ulong luid);
    [StructLayout(LayoutKind.Sequential)]
    struct IdentityKey
    {
        public ulong generation, frame;
        public long time;
        public ulong revision, epoch;
    }
    [DllImport("UgevrV5Transport")] static extern int V5ExitAfter(ref IdentityKey id);
    IdentityKey final;
    int exitTicks;
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern uint GetModuleFileName(IntPtr module, StringBuilder path, int size);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern int GetCurrentProcessId();
    [DllImport("kernel32")] static extern bool GetProcessTimes(IntPtr process, out long start, out long exit, out long kernel, out long user);

    Camera desktop, attached;
    Behaviour injector;
    object lease, transport;
    string loader, run, failure;
    Material material;
    CommandBuffer buffer;
    bool done, winding;
    float deadline;
    readonly RenderTexture[] targets = new RenderTexture[2];
    readonly int[] masks = new int[2];
    ulong generation, revision, epoch, number, adapter;
    long predicted;
    int draws, retired;

    void Start()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            Require(args.Length == 14 && args[1] == "-force-d3d12" && args[2] == "-screen-fullscreen" &&
                    args[3] == "0" && args[4] == "-screen-width" && args[5] == "640" &&
                    args[6] == "-screen-height" && args[7] == "480" && args[8] == "-v5ExternalRun" &&
                    args[10] == "-ugevrOpenXRV5" && args[12] == "-logFile", "arguments");
            run = args[9];
            loader = args[11];
            Require(Regex.IsMatch(run, @"\Aopenvr-[0-9a-f]{32}\z") &&
                    Path.GetFileName(Path.GetDirectoryName(args[13])) == run && Path.GetFileName(args[13]) == "player.log" &&
                    Path.GetFullPath(loader) == loader && Path.GetFileName(loader) == "openxr_loader.dll", "paths");
            Require(!Application.isEditor && Application.platform == RuntimePlatform.WindowsPlayer &&
                    Application.unityVersion == "2019.4.31f1" && IntPtr.Size == 8 && !GraphicsSettings.renderPipelineAsset &&
                    SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 && grid && grid.isSupported, "player");
            long start, exit, kernel, user;
            Require(GetProcessTimes(GetCurrentProcess(), out start, out exit, out kernel, out user), "process");
            Debug.Log("V5_EXTERNAL begin " + run + " " + GetCurrentProcessId() + " " + DateTime.FromFileTimeUtc(start).Ticks);
            material = new Material(grid);
            desktop = new GameObject("Desktop").AddComponent<Camera>();
            desktop.tag = "MainCamera";
            desktop.clearFlags = CameraClearFlags.SolidColor;
            desktop.backgroundColor = Color.black;
            desktop.allowHDR = desktop.allowMSAA = false;
            winding = GL.invertCulling;
            Camera.onPreRender += Before;
            Camera.onPostRender += After;
            deadline = Time.realtimeSinceStartup + 20;
        }
        catch (Exception e) { End(e.Message); }
    }

    static int Mask(ulong generation, ulong frame, long time, string side)
    {
        string text = string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}:{3}", generation, frame, time, side);
        using (var hash = SHA256.Create())
        {
            var bytes = hash.ComputeHash(Encoding.ASCII.GetBytes(text));
            return bytes[0] * 256 + bytes[1];
        }
    }

    void Identity(bool first)
    {
        var id = Field(transport, "current");
        var frame = Field(id, "Frame");
        ulong g = (ulong)Field(frame, "Generation"), n = (ulong)Field(frame, "Number");
        ulong r = (ulong)Field(id, "Revision"), e = (ulong)Field(id, "Epoch");
        long t = (long)Field(frame, "DisplayTime");
        if (first)
        {
            Require(n > number && t > predicted && g != 0 && r == 1 && e != 0, "prediction");
            number = n;
            predicted = t;
            if (retired == 0) { generation = g; revision = r; epoch = e; }
        }
        Require(generation == g && revision == r && epoch == e && number == n && predicted == t, "identity");
    }

    void Before(Camera camera)
    {
        if (camera == desktop || failure != null) return;
        try
        {
            int eye = draws % 2;
            var binding = Field(lease, "eyes");
            var target = camera.targetTexture;
            Require(draws / 2 == retired && !attached && camera == (Camera)Field(Field(binding, "eyes"), "eye") &&
                    target && target.IsCreated() && ReferenceEquals(target, Field(binding, eye == 0 ? "left" : "right")) &&
                    target.antiAliasing == 1 && !target.sRGB && target.width >= 40 && target.height >= 40 &&
                    GL.invertCulling != winding, "camera");
            if (retired == 0) targets[eye] = target;
            Require(targets[eye] == target && target != targets[1 - eye], "target");
            Identity(eye == 0);
            int mask = Mask(generation, number, predicted, eye == 0 ? "L" : "R");
            Require(mask != 0 && mask != 65535 && (eye == 0 || mask != masks[0]), "ambiguous grid");
            masks[eye] = mask;
            var properties = new MaterialPropertyBlock();
            properties.SetVector("_Grid", new Vector4(target.width, target.height, mask, 0));
            buffer = new CommandBuffer { name = "V5 external eye grid" };
            buffer.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, properties);
            attached = camera;
            camera.AddCommandBuffer(CameraEvent.AfterEverything, buffer);
            ++draws;
        }
        catch (Exception e) { failure = e.Message; }
    }

    void After(Camera camera)
    {
        if (attached != camera || buffer == null) return;
        camera.RemoveCommandBuffer(CameraEvent.AfterEverything, buffer);
        buffer.Release();
        buffer = null;
        attached = null;
    }

    void Update()
    {
        if (done) return;
        try
        {
            Require(failure == null && !attached && Time.realtimeSinceStartup < deadline, failure ?? "deadline");
            if (lease == null)
            {
                foreach (var item in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                    if (item && item.GetType().FullName == "Injector" && item.GetType().Assembly.GetName().Name == "UnityVRInjector")
                    { Require(!injector, "duplicate injector"); injector = item; }
                if (!injector) return;
                lease = Field(injector, "v5");
                transport = Field(lease, "Transport");
            }
            Require(!((bool)Field(injector, "stopXR")) && ReferenceEquals(lease, Field(injector, "v5")) &&
                    desktop && desktop.enabled && Camera.main == desktop && !desktop.targetTexture &&
                    GL.invertCulling == winding, "owner");
            ulong pairs = (ulong)Field(lease, "Pairs");
            if (retired == 48)
            {
                Require(pairs == 48 && draws == 96 && ++exitTicks <= 90, "exit timeout or extra work");
                int status = V5ExitAfter(ref final);
                Require(status == 0 || status == 1, "session exit");
                if (status == 0) return;
                Debug.Log("V5_EXTERNAL STOPPING xrEndSession=0");
                End(null);
                return;
            }
            if (pairs == (ulong)retired) return;
            Require(pairs == (ulong)retired + 1 && draws == 2 * (retired + 1), "retirement");
            Identity(false);
            ulong luid;
            Require(V5BoundAdapter(out luid) == 1 && luid != 0 && (retired == 0 || luid == adapter), "adapter");
            adapter = luid;
            var module = GetModuleHandle("openxr_loader.dll");
            var path = new StringBuilder(32768);
            Require(module != IntPtr.Zero && GetModuleFileName(module, path, path.Capacity) == loader.Length &&
                    string.Equals(loader, path.ToString(), StringComparison.OrdinalIgnoreCase), "loader");
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "V5_EXTERNAL retired {0} {1} {2} {3} {4} {5:x16} {6:x4} {7:x4}",
                generation, revision, epoch, number, predicted, adapter, masks[0], masks[1]));
            if (++retired != 48) return;
            final = new IdentityKey { generation = generation, frame = number, time = predicted,
                                      revision = revision, epoch = epoch };
            Require(V5ExitAfter(ref final) == 0, "exit request");
            Debug.Log("V5_EXTERNAL xrRequestExitSession=0");
        }
        catch (Exception e) { End(e.Message); }
    }

    void End(string error)
    {
        done = true;
        Camera.onPreRender -= Before;
        Camera.onPostRender -= After;
        if (attached) After(attached);
        if (injector) injector.enabled = false;
        // A failed observer can interrupt a pending pair. Never quit while the
        // plugin may still refer to either eye. Leave custody to the validator.
        if (lease == null || !(bool)Field(lease, "Closed") || !injector || Field(injector, "v5") != null ||
            injector.GetType().GetField("retainedV5", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) != null ||
            (targets[0] && targets[0].IsCreated()) || (targets[1] && targets[1].IsCreated()))
        {
            Debug.LogError("V5_EXTERNAL unresolved retirement " + error);
            return;
        }
        if (material) Destroy(material);
        if (error == null) Debug.Log("V5_EXTERNAL closed 48 96");
        else Debug.LogError("V5_EXTERNAL refused " + error);
        Application.Quit(error == null ? 0 : 1);
    }
}
