using System;
using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Ugevr;
using Ugevr.Roomscale;
using Valve.VR;

public sealed class HeadContactGraphicsScenario : MonoBehaviour
{
    const int Width = 384, Height = 256;
    const long Source = 7;
    public Shader PanelShader, WorldShader, FadeShader, CopyShader;

    [Serializable]
    sealed class Receipt
    {
        public string step, action, hover, pressed, contact;
        public bool visible, applied, pending, graphicsRestored;
        public float opacity;
        public Vector3 head, origin, body, other;
    }

    readonly RecenterPanel panel = new RecenterPanel();
    readonly PoseCommands commands = new PoseCommands();
    StereoOptics optics;
    Camera eyeCamera;
    string output;
    Texture2D readback;
    RenderTexture[] raw, finished;
    CharacterControllerRoomscale owner;
    HeadContact probe;
    HeadContactWorldFade fade;
    RecenterPanelStereo panelRenderer;
    Transform local, other;
    readonly System.Collections.Generic.List<UnityEngine.Object> resources =
        new System.Collections.Generic.List<UnityEngine.Object>();

    IEnumerator Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-ugevr-head-contact-graphics");
        if (index < 0) yield break;
        bool passed = false;
        try
        {
            output = args[index + 1];
            if (!Directory.Exists(output) || Directory.GetFileSystemEntries(output).Length != 0)
                throw new InvalidOperationException("Capture needs an empty owned directory.");
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11
                || XRActive(args) || QualitySettings.activeColorSpace != ColorSpace.Gamma)
                throw new InvalidOperationException("Expected desktop D3D11 Gamma without XR.");
            CheckModules();
            Run();
            CheckModules();
            passed = true;
        }
        catch (Exception error) { Debug.LogException(error); }
        finally
        {
            panel.Close();
            panelRenderer?.Dispose();
            fade?.Dispose();
            owner?.Dispose();
            foreach (UnityEngine.Object resource in resources)
            {
                if (resource is RenderTexture target) target.Release();
                if (resource) Destroy(resource);
            }
        }
        yield return null;
        if (passed && resources.TrueForAll(resource => !resource))
        {
            File.WriteAllText(Path.Combine(output, "cleanup.txt"), "fixture resources destroyed\n");
            Application.Quit(0);
        }
        else Application.Quit(1);
    }

    static bool XRActive(string[] args) =>
        UnityEngine.XR.XRSettings.enabled || UnityEngine.XR.XRSettings.isDeviceActive
        || Array.IndexOf(args, "-vrmode") >= 0;

    internal static void CheckModules()
    {
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
        {
            foreach (System.Diagnostics.ProcessModule module in process.Modules)
            {
                string name = module.ModuleName.ToLowerInvariant();
                if (name.Contains("openvr") || name.Contains("openxr") || name.StartsWith("vrclient"))
                    throw new InvalidOperationException("Unexpected XR module: " + module.ModuleName);
            }
        }
    }

    void Run()
    {
        ValidateShaders();
        if (!RecenterPanelStereo.Supported)
            throw new InvalidOperationException("The panel renderer cannot resolve its supported shader.");
        optics = SyntheticOptics();
        eyeCamera = Keep(new GameObject("Fixture eye")).AddComponent<Camera>();
        eyeCamera.enabled = false;
        eyeCamera.clearFlags = CameraClearFlags.SolidColor;
        eyeCamera.backgroundColor = Color.black;
        eyeCamera.allowHDR = false;
        eyeCamera.allowMSAA = false;
        eyeCamera.stereoTargetEye = StereoTargetEyeMask.None;
        eyeCamera.cullingMask = 1 << 8;
        WorldBlock("Warm", -2, new Color32(184, 72, 44, 255));
        WorldBlock("Cool", 2, new Color32(48, 132, 200, 255));
        local = Keep(new GameObject("Local")).transform;
        local.position = Vector3.up;
        other = Keep(new GameObject("Other")).transform;
        other.position = new Vector3(12, 1, 0);
        other.gameObject.AddComponent<CharacterController>();
        owner = new CharacterControllerRoomscale(local.gameObject.AddComponent<CharacterController>());
        var blocker = Keep(new GameObject("Head-only box"));
        blocker.transform.position = new Vector3(0, 1.6f, .72f);
        blocker.AddComponent<BoxCollider>().size = new Vector3(.36f, .36f, .4f);
        Physics.SyncTransforms();
        probe = new HeadContact(owner, 1, .1f, .5f);
        fade = new HeadContactWorldFade(probe, FadeShader);
        panelRenderer = new RecenterPanelStereo();
        readback = Keep(new Texture2D(Width, Height, TextureFormat.RGB24, false));
        raw = new[] { Target(24), Target(24) };
        finished = new[] { Target(0), Target(0) };
        File.WriteAllText(Path.Combine(output, "device.txt"), SystemInfo.graphicsDeviceType + "\n"
            + SystemInfo.graphicsDeviceName + "\n" + Application.unityVersion + "\n");

        Open(1, 0);
        Capture("clear", 0, 0);
        Input("near-hover", 1, .22, 1, 1, false);
        Input("contact-press", 2, .48, 1, 2, true);
        Input("contact-release", 3, .48, 1, 3, false);
        Capture("separated", 4, 0);
        Open(2, 5);
        Input("duplicate-neutral", 6, .48, 2, 6, false);
        Input("duplicate-press", 7, .48, 2, 7, true);
        Input("duplicate-refused", 8, .48, 2, 7, false);
        Input("duplicate-no-late-release", 9, .48, 2, 9, false);
        Open(3, 10);
        Input("stale-neutral", 11, .48, 3, 11, false);
        Input("stale-press", 12, .48, 3, 12, true);
        Input("stale-refused", 13, .48, 3, 11, false);
        Open(4, 14);
        Input("loss-neutral", 15, .48, 4, 15, false);
        Input("loss-press", 16, .48, 4, 16, true);
        owner.Dispose();
        Input("owner-lost", 17, .48, 4, 17, false, false);
        Input("loss-no-late-release", 18, .48, 4, 18, false);
    }

    internal void ValidateShaders()
    {
        RequirePass(PanelShader, "Unlit/Texture");
        RequirePass(WorldShader, "Unlit/Color");
        RequirePass(FadeShader, "Hidden/UGEVR/HeadContactWorldFade");
        RequirePass(CopyShader, "Hidden/BlitCopy");
    }

    static void RequirePass(Shader shader, string expected)
    {
        if (!shader || shader.name != expected || !shader.isSupported)
            throw new InvalidOperationException("Missing or unsupported shader: " + expected);
        var material = new Material(shader);
        try
        {
            if (material.passCount < 1) throw new InvalidOperationException("No supported pass: " + expected);
            Debug.Log("Head-contact shader passes: " + expected + " " + material.passCount);
        }
        finally
        {
            if (Application.isPlaying) Destroy(material);
            else DestroyImmediate(material);
        }
    }

    void Open(long generation, long frame)
    {
        if (!panel.Open(generation, Source, frame, Head(0)))
            throw new InvalidOperationException("Panel refused explicit opening.");
    }

    void Input(string step, long renderFrame, double z, long generation, long pointerFrame, bool down,
        bool eligible = true)
    {
        var aim = new RigidPose(new Position(-.16, 1.6, 0), Orientation.Identity);
        double now = renderFrame * .01;
        PanelAction action = panel.Sample(generation, Source, pointerFrame, eligible, aim, down, now, commands);
        bool applied = commands.ApplyShortcut(now, eligible, Head(z), out bool keyboard);
        if (keyboard) throw new InvalidOperationException("Synthetic pointer lost its input identity.");
        if (applied) probe.Invalidate();
        Capture(step, renderFrame, z, action, applied);
    }

    void Capture(string step, long frame, double z, PanelAction action = PanelAction.None, bool applied = false)
    {
        RigidPose head = Head(z);
        Vector3 center = Vector(head.Position);
        var scene = local.gameObject.scene;
        var contact = probe.Sample((ulong)frame, scene, center);
        for (int i = 0; i < raw.Length; i++)
        {
            eyeCamera.transform.position = center + Vector(optics[i].EyeToHead.Position);
            eyeCamera.projectionMatrix = EyeCameraProjection.Projection(optics[i], .01f, 100);
            eyeCamera.targetTexture = raw[i];
            eyeCamera.Render();
            Save(step, i, "raw", raw[i]);
            CheckGraphicsState(() => fade.CompositeWorld(raw[i], finished[i], (ulong)frame, scene));
            Save(step, i, "world", finished[i]);
        }
        if (panel.Visible) CheckGraphicsState(() => panelRenderer.Draw(panel, head, optics, finished));
        for (int i = 0; i < finished.Length; i++) Save(step, i, "final", finished[i]);
        eyeCamera.targetTexture = null;
        File.AppendAllText(Path.Combine(output, "frames.jsonl"), JsonUtility.ToJson(new Receipt
        {
            step = step, action = action.ToString(), hover = panel.Hover.ToString(), pressed = panel.Pressed.ToString(),
            contact = contact.Status.ToString(), visible = panel.Visible, applied = applied,
            pending = commands.HasShortcut, graphicsRestored = true, opacity = contact.Opacity,
            head = center, origin = Vector(commands.Origin.Center), body = local.position, other = other.position
        }) + Environment.NewLine);
    }

    static void CheckGraphicsState(Action draw)
    {
        var previous = RenderTexture.active;
        bool srgb = GL.sRGBWrite, culling = GL.invertCulling;
        draw();
        if (RenderTexture.active != previous || GL.sRGBWrite != srgb || GL.invertCulling != culling)
            throw new InvalidOperationException("Graphics state leaked during composition.");
    }

    void Save(string step, int eye, string pass, RenderTexture target)
    {
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            File.WriteAllBytes(Path.Combine(output, step + "-" + eye + "-" + pass + ".rgb"),
                readback.GetRawTextureData());
        }
        finally { RenderTexture.active = previous; }
    }

    void WorldBlock(string label, float x, Color32 color)
    {
        var block = Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
        block.name = label;
        block.layer = 8;
        block.transform.position = new Vector3(x, 1.6f, 3);
        block.transform.localScale = new Vector3(4, 5, .1f);
        block.GetComponent<Collider>().enabled = false;
        var material = Keep(new Material(WorldShader));
        material.color = color;
        block.GetComponent<Renderer>().sharedMaterial = material;
    }

    RenderTexture Target(int depth)
    {
        var target = Keep(new RenderTexture(Width, Height, depth, RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.Linear));
        if (!target.Create()) throw new InvalidOperationException("Cannot create eye target.");
        return target;
    }

    T Keep<T>(T resource) where T : UnityEngine.Object
    {
        resources.Add(resource);
        return resource;
    }

    static RigidPose Head(double z) => new RigidPose(new Position(0, 1.6f, z), Orientation.Identity);
    static Vector3 Vector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);

    // Use the production managed optics consumer with a two-entry callback table.
    // No OpenVR entry point is called and no native module is staged.
    static StereoOptics SyntheticOptics()
    {
        var table = new IVRSystem { GetProjectionRaw = Projection, GetEyeToHeadTransform = EyeOffset };
        IntPtr address = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IVRSystem)));
        try
        {
            Marshal.StructureToPtr(table, address, false);
            return new StereoOptics(new CVRSystem(address));
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            GC.KeepAlive(table);
        }
    }

    static void Projection(EVREye eye, ref float left, ref float right, ref float top, ref float bottom)
    {
        float shift = eye == EVREye.Eye_Left ? -.02f : .02f;
        left = -.7f + shift;
        right = .7f + shift;
        top = -.5f;
        bottom = .5f;
    }

    static HmdMatrix34_t EyeOffset(EVREye eye) => new HmdMatrix34_t
    {
        m0 = 1, m5 = 1, m10 = 1, m3 = eye == EVREye.Eye_Left ? -.032f : .032f
    };
}
