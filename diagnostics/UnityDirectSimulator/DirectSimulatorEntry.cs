using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class DirectSimulatorEntry : MonoBehaviour
{
    const string Plugin = "UgevrDirectSimulator.dll";
    const string Digest = "4E6036A22FFDC773F52C9A0F6CD49110CFDB9A90FA26DE8D229BBD6BC4EB4581";

    [StructLayout(LayoutKind.Sequential)]
    struct Result
    {
        internal int Phase, Failure;
        internal uint Generation, Sequence, Image, Width, Height;
        internal ulong Session, Swapchain;
        internal long Time;
        internal double Near, Far;
        internal uint LeftNear, LeftFar, RightNear, RightFar;
        internal int Color, Space, SessionDestroy, Instance, Drained;
    }

    [DllImport(Plugin, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectConfigure(string path, IntPtr anchor);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern IntPtr UgevrDirectEvent();
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectObservers(ulong first, uint firstPid, ulong firstCreation,
        ulong second, uint secondPid, ulong secondCreation);
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectQueue();
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectRead(out Result result);

#if UGEVR_DIRECT_SRP
    public string pipeline = "Built-in";
    public MonoBehaviour eyeSettings;
    public Material marker;
    DirectSrpEyes srp;
    bool abortPending;
#else
    const string pipeline = "Built-in";
#endif

    FileStream lockedRuntime;
    RenderTexture anchor;
    IntPtr callback;
    float deadline;
    uint generation = 1, sequence;
    bool running;
    string observerBinding;

    void Start()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
#if ENABLE_IL2CPP && !UNITY_EDITOR
            const string backend = "IL2CPP";
            const string entry = "-ugevr-aot-direct-simulator";
#else
            const string backend = "Mono";
            const string entry = "-ugevr-direct-simulator";
#endif
#if ENABLE_IL2CPP || UGEVR_DIRECT_SRP
            bool observed = false;
#else
            bool observed = args.Length == 14 && args[10] == "-ugevr-joint-observer";
#endif
            Require((observed || (args.Length == 12 && args[10] == entry)) &&
                args[1] == "-force-d3d11" && args[2] == "-screen-fullscreen" &&
                args[3] == "0" && args[4] == "-screen-width" && args[5] == "640" && args[6] == "-screen-height" &&
                args[7] == "480" && args[8] == "-logFile", "exact opt-in arguments");
            Require(!Application.isEditor && Application.platform == RuntimePlatform.WindowsPlayer &&
                Application.unityVersion == "2019.4.31f1" && IntPtr.Size == 8 &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
                QualitySettings.activeColorSpace == (pipeline == "HDRP" ? ColorSpace.Linear : ColorSpace.Gamma),
                "Unity 2019.4.31f1 D3D11 and exact route color space required");
#if UGEVR_DIRECT_SRP
            Require(SrpEyePass.Identify() == pipeline && (pipeline == "URP" || pipeline == "HDRP"),
                "exact authored SRP required");
#else
            Require(GraphicsSettings.currentRenderPipeline == null, "Built-in pipeline required");
#endif
#if ENABLE_IL2CPP && !UNITY_EDITOR
            Require(Screen.fullScreenMode == FullScreenMode.Windowed && Screen.width == 640 &&
                Screen.height == 480 && Application.runInBackground, "actual bounded Unity player window");
#else
            Require(Type.GetType("Mono.Runtime") != null, "Mono required");
#endif
            string runtime = args[11];
            OrdinaryXParent(runtime);
            Require(Path.GetFileName(runtime) == "openxr_simulator.dll" && File.Exists(runtime) &&
                (File.GetAttributes(runtime) & FileAttributes.ReparsePoint) == 0, "ordinary exact simulator path");
            OrdinaryXParent(args[9]);
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            OrdinaryXParent(Path.Combine(local, "runtime-config"));
            Require(Directory.GetFileSystemEntries(local).Length == 0, "fresh simulator local configuration directory");
            Require(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENXR_SIMULATOR_CONFIG")) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_RUNTIME_JSON")) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_API_LAYER_PATH")) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_ENABLE_API_LAYERS")), "ambient configuration refused");

            string digest = observed ? args[12] : Digest;
            if (observed)
            {
                observerBinding = args[13];
                OrdinaryXParent(observerBinding);
            }
            lockedRuntime = new FileStream(runtime, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var hash = SHA256.Create())
                Require(BitConverter.ToString(hash.ComputeHash(lockedRuntime)).Replace("-", "") == digest, "reviewed simulator bytes");
            anchor = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGB32);
            Require(anchor.Create() && UgevrDirectConfigure(runtime, anchor.GetNativeTexturePtr()), "D3D11 anchor");
            callback = UgevrDirectEvent();
            Require(callback != IntPtr.Zero, "render callback");
#if UGEVR_DIRECT_SRP
            srp = new DirectSrpEyes(pipeline, eyeSettings as IAuthoredEyeSettings, marker);
#endif
            Debug.Log("UGEVR_DIRECT_SIMULATOR host=Unity2019.4.31f1 backend=" + backend + " pipeline=" + pipeline + " api=D3D11");
            running = true;
            deadline = Time.realtimeSinceStartup + 30;
            if (!observed) Issue();
        }
        catch (Exception error) { Refuse(error.Message, running); }
    }

    void Update()
    {
        if (!running) return;
        try
        {
            if (Time.realtimeSinceStartup >= deadline)
            {
                Refuse("callback exceeded deadline", true);
                return;
            }
            if (observerBinding != null)
            {
                if (!File.Exists(observerBinding)) return;
                var file = new FileInfo(observerBinding);
                Require(file.Length <= 160 && (file.Attributes & FileAttributes.ReparsePoint) == 0,
                    "ordinary bounded observer binding");
                var parts = File.ReadAllText(observerBinding).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                Require(parts.Length == 6, "two exact observer identities");
                Require(UgevrDirectObservers(Parse(parts[0]), checked((uint)Parse(parts[1])), Parse(parts[2]),
                    Parse(parts[3]), checked((uint)Parse(parts[4])), Parse(parts[5])), "native observer binding refused");
                observerBinding = null;
                Issue();
                return;
            }
            Result result;
            if (!UgevrDirectRead(out result)) return;
#if UGEVR_DIRECT_SRP
            if (result.Phase == 4)
            {
                abortPending = !srp.Queue(generation, sequence + 1);
                GL.IssuePluginEvent(callback, 1);
                return;
            }
#endif
            if (result.Phase < 0)
            {
                bool held = result.Drained != 1;
#if UGEVR_DIRECT_SRP
                held = held || abortPending;
#endif
                Refuse("native failure " + result.Failure + " drained=" + result.Drained, held);
                return;
            }
            Require(result.Generation == generation && result.Sequence == sequence + 1 && result.Sequence <= 5 && result.Session != 0 && result.Swapchain != 0 &&
                result.Time > 0 && result.Width > 0 && result.Height > 0 &&
                result.Near > result.Far + 1 && result.Far > 0, "joint receipt");
            sequence = result.Sequence;
            Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "UGEVR_DIRECT_SIMULATOR joint generation={0} seq={1} session={2} swapchain={3} image={4} display={5} width={6} height={7} near={8:F3} far={9:F3} samples={10},{11},{12},{13}",
                generation, sequence, result.Session, result.Swapchain, result.Image, result.Time, result.Width, result.Height,
                result.Near, result.Far, result.LeftNear, result.LeftFar, result.RightNear, result.RightFar));
            if (result.Phase == 2 || result.Phase == 3)
            {
                Require(sequence == 5 && result.Drained == 1 && result.Color == 0 &&
                    result.Space == 0 && result.SessionDestroy == 0 && result.Instance == 0, "explicit graph drain");
#if UGEVR_DIRECT_SRP
                srp.Retire();
#endif
#if ENABLE_IL2CPP && !UNITY_EDITOR
                Debug.Log("UGEVR_DIRECT_SIMULATOR drained generation=" + generation +
                    " state=EXITING color=" + result.Color + " space=" + result.Space +
                    " session=" + result.SessionDestroy + " instance=" + result.Instance + " runtime=" + result.Drained);
#else
                Debug.Log("UGEVR_DIRECT_SIMULATOR drained generation=" + generation);
#endif
                if (result.Phase == 3)
                {
                    Require(generation == 1, "one restart only");
                    generation = 2;
                    sequence = 0;
                    Issue();
                }
                else
                {
                    Require(generation == 2, "restart was not observed");
                    running = false;
                    Debug.Log("UGEVR_DIRECT_SIMULATOR PASS two drained generations; ten stereo projections");
                    Application.Quit(0);
                }
            }
            else Issue();
        }
        catch (Exception error) { Refuse(error.Message, true); }
    }

    void Issue()
    {
        Require(UgevrDirectQueue(), "render request refused");
        GL.IssuePluginEvent(callback, 1);
    }

    static ulong Parse(string value)
    {
        return ulong.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    static void OrdinaryXParent(string path)
    {
        Require(!String.IsNullOrEmpty(path) && Path.GetPathRoot(path) == @"X:\" &&
            Path.GetFullPath(path) == path, "canonical X path required");
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            Require(parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) == 0, "ordinary X directory required");
    }

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    void Refuse(string message, bool held)
    {
        running = false;
        Debug.LogError("UGEVR_DIRECT_SIMULATOR " + (held ? "HELD " : "REFUSED ") + message);
        if (!held) Application.Quit(2);
        // Leave managed texture, render callback, native module and runtime graph
        // in place on uncertainty. The external owner reconciles the private Job.
    }
}
