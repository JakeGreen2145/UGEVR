using System;
using System.Globalization;
using System.Collections.Generic;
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
    [StructLayout(LayoutKind.Sequential)]
    internal struct SteamSample
    {
        internal float HeadX, RelativeX, Trigger;
        internal uint Active, Moved, Recentered, Released, PositionTracked;
    }
    [DllImport(Plugin, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrSteamXRConfigure(string loader, IntPtr anchor);
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool UgevrSteamXRRead(out SteamSample input);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern uint UgevrSteamXRColorFormat();
    [StructLayout(LayoutKind.Sequential)]
    struct InitDiagnostic
    {
        internal IntPtr Call;
        internal int Xr;
        internal uint Win32;
        internal int Hresult;
    }
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectInitDiagnostic(out InitDiagnostic result);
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
    bool steamXR;
#if ENABLE_IL2CPP && !UNITY_EDITOR
    readonly System.Diagnostics.Stopwatch submitClock = new System.Diagnostics.Stopwatch();
#endif
    string metricsPath, steamConfig;
    bool commandedPose, commandedHand;
    long previousDisplay;
    readonly List<double> displayIntervals = new List<double>(89);
    const string SteamManifest = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json";
    const string SteamLoaderDigest = "6E3D17B5AE139B964612ACFDC1A188FC8823539F8BA0DE2BC6693206DFA8AE3C";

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
            steamXR = args.Length == 12 && args[10] == "-ugevr-steamxr-compound";
            Require((steamXR || observed || (args.Length == 12 && args[10] == entry)) &&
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
            Require(Path.GetFileName(runtime) == (steamXR ? "openxr_loader.dll" : "openxr_simulator.dll") && File.Exists(runtime) &&
                (File.GetAttributes(runtime) & FileAttributes.ReparsePoint) == 0, "ordinary exact simulator path");
            OrdinaryXParent(args[9]);
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            OrdinaryXParent(Path.Combine(local, "runtime-config"));
            Require(Directory.GetFileSystemEntries(local).Length == 0, "fresh simulator local configuration directory");
            Require(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENXR_SIMULATOR_CONFIG")) &&
                (steamXR ? Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") == SteamManifest :
                    String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_RUNTIME_JSON"))) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_API_LAYER_PATH")) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_ENABLE_API_LAYERS")), "ambient configuration refused");

            if (steamXR) VerifySteamEnvironment(args[9]);
            string digest = steamXR ? SteamLoaderDigest : observed ? args[12] : Digest;
            if (observed)
            {
                observerBinding = args[13];
                OrdinaryXParent(observerBinding);
            }
            lockedRuntime = new FileStream(runtime, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var hash = SHA256.Create())
                Require(BitConverter.ToString(hash.ComputeHash(lockedRuntime)).Replace("-", "") == digest, "reviewed simulator bytes");
            anchor = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGB32);
            Require(anchor.Create(), "D3D11 anchor");
            var native = anchor.GetNativeTexturePtr();
            Require(steamXR ? UgevrSteamXRConfigure(runtime, native) : UgevrDirectConfigure(runtime, native),
                "D3D11 fixture configuration");
            callback = UgevrDirectEvent();
            Require(callback != IntPtr.Zero, "render callback");
#if UGEVR_DIRECT_SRP
            srp = new DirectSrpEyes(pipeline, eyeSettings as IAuthoredEyeSettings, marker, steamXR);
#endif
            Debug.Log("UGEVR_DIRECT_SIMULATOR host=Unity2019.4.31f1 backend=" + backend + " pipeline=" + pipeline + " api=D3D11");
#if ENABLE_IL2CPP && !UNITY_EDITOR
            if (steamXR)
            {
                Debug.Log("UGEVR_STEAMXR route=" + pipeline + " backend=" + backend + " api=D3D11");
                submitClock.Start();
            }
#endif
            running = true;
            deadline = Time.realtimeSinceStartup + 30;
            if (!observed) Issue();
        }
        catch (Exception error) { Refuse(error.Message, running); }
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern void UgevrSteamXRProgress(out int state, out int begin, out int firstWait,
        out uint entered, out uint completed, out uint renderAllowed);

    [StructLayout(LayoutKind.Sequential)]
    struct SteamFrameDiagnostic
    {
        internal IntPtr Step;
        internal int Xr, State, Outcome, Wait, Begin, Locate, Acquire, ImageWait, Retry, Release, End, Input, Transfer;
    }
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrSteamXRFrameDiagnostic(out SteamFrameDiagnostic result);

    int lastSteamState, lastSteamBegin = int.MaxValue, lastSteamWait = int.MaxValue;

    static string SteamCall(int result)
    {
        if (result == int.MaxValue) return "not-called";
        return result == int.MaxValue - 1 ? "entered" : result.ToString(CultureInfo.InvariantCulture);
    }

    void LogSteamProgress(bool terminal = false)
    {
        UgevrSteamXRProgress(out int state, out int begin, out int firstWait,
            out uint entered, out uint completed, out uint renderAllowed);
        if (!terminal && state == lastSteamState && begin == lastSteamBegin && firstWait == lastSteamWait) return;
        Debug.Log("UGEVR_STEAMXR state=" + state + " xrBeginSession=" + SteamCall(begin) +
            " firstXrWaitFrame=" + SteamCall(firstWait) + " waitEntered=" + entered +
            " waitCompleted=" + completed + " shouldRender=" + renderAllowed);
        lastSteamState = state;
        lastSteamBegin = begin;
        lastSteamWait = firstWait;
    }

    void Update()
    {
        if (!running) return;
        try
        {
            if (steamXR) LogSteamProgress();
            if (Time.realtimeSinceStartup >= deadline)
            {
                if (steamXR) LogSteamProgress(terminal: true);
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
            if (result.Phase == 6)
            {
                Require(steamXR && abortPending && result.Failure == 10, "original SRP abort exit");
                Issue();
                return;
            }
#endif
            if (result.Phase < 0)
            {
                InitDiagnostic diagnostic;
                if (result.Failure == 1 && UgevrDirectInitDiagnostic(out diagnostic))
                    Debug.LogError(String.Format(CultureInfo.InvariantCulture,
                        "UGEVR_DIRECT_INIT step={0} xr={1} win32={2} hresult=0x{3:X8}",
                        Marshal.PtrToStringAnsi(diagnostic.Call), diagnostic.Xr, diagnostic.Win32, diagnostic.Hresult));
                SteamFrameDiagnostic frame;
                if (steamXR && result.Failure == 3 && UgevrSteamXRFrameDiagnostic(out frame))
                    Debug.LogError(String.Format(CultureInfo.InvariantCulture,
                        "UGEVR_STEAMXR_FRAME step={0} xr={1} state={2} outcome={3} wait={4} begin={5} locate={6} acquire={7} imageWait={8} retry={9} release={10} end={11} input={12} transfer={13}",
                        Marshal.PtrToStringAnsi(frame.Step), SteamCall(frame.Xr), frame.State, frame.Outcome,
                        SteamCall(frame.Wait), SteamCall(frame.Begin), SteamCall(frame.Locate), SteamCall(frame.Acquire),
                        SteamCall(frame.ImageWait), SteamCall(frame.Retry), SteamCall(frame.Release), SteamCall(frame.End),
                        SteamCall(frame.Input), SteamCall(frame.Transfer)));
                bool held = result.Drained != 1;
#if UGEVR_DIRECT_SRP
                held = held || abortPending;
#endif
                Refuse("native failure " + result.Failure + " drained=" + result.Drained, held);
                return;
            }
            if (steamXR)
            {
                ReadSteam(result);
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

    void VerifySteamEnvironment(string log)
    {
        string config = Environment.GetEnvironmentVariable("VR_CONFIG_PATH");
        OrdinaryXParent(Path.Combine(config, "steamvr.vrsettings"));
        var scope = Directory.GetParent(config);
        string root = Path.GetDirectoryName(SteamManifest);
        Require(config == Path.Combine(scope.FullName, "config") &&
            System.Text.RegularExpressions.Regex.IsMatch(scope.Name, @"\Aopenvr-[a-f0-9]{32}\z") &&
            Environment.GetEnvironmentVariable("VR_OVERRIDE") == root &&
            Environment.GetEnvironmentVariable("VR_LOG_PATH") == Path.Combine(scope.FullName, "logs") &&
            Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE") == Path.Combine(scope.FullName, "openvrpaths.vrpath"),
            "exact private SteamVR process paths");
        steamConfig = config;
        Require(!File.Exists(Path.Combine(steamConfig, "pose.txt")) &&
            !File.Exists(Path.Combine(steamConfig, "hands.txt")), "fresh private simulator command paths");
        metricsPath = Path.Combine(Path.GetDirectoryName(log), "metrics.json");
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern ulong GetTickCount64();

    void WriteSteamCommand(string name, string text)
    {
        string path = Path.Combine(steamConfig, name);
        string temp = path + ".new";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] data = System.Text.Encoding.ASCII.GetBytes(text + Environment.NewLine);
            stream.Write(data, 0, data.Length);
            stream.Flush(true);
        }
        File.Move(temp, path);
    }

    double Percentile(double fraction)
    {
        return displayIntervals[(int)Math.Ceiling(fraction * displayIntervals.Count) - 1];
    }

    void ReadSteam(Result result)
    {
        if (result.Phase == 5) { Issue(); return; }
        Require(result.Generation == 1 && result.Sequence == sequence + 1 && result.Sequence <= 90 &&
            result.Session != 0 && result.Swapchain != 0 && result.Time > previousDisplay &&
            result.Width > 0 && result.Height > 0, "exact original SteamXR submission");
        SteamSample input;
        Require(UgevrSteamXRRead(out input), "missing original SteamXR input sample");
        if (!commandedPose)
        {
            WriteSteamCommand("pose.txt", "0.15 1.7 0 0 0 0");
            commandedPose = true;
        }
        else if (!commandedHand && input.Moved == 1 && input.Active == 1 && input.Trigger < .25f)
        {
            WriteSteamCommand("hands.txt", GetTickCount64().ToString(CultureInfo.InvariantCulture) + " 600 0 0 0 0 1 0 0");
            commandedHand = true;
            Debug.Log("UGEVR_STEAMXR right trigger pulse issued");
        }
        sequence = result.Sequence;
        if (previousDisplay != 0) displayIntervals.Add((result.Time - previousDisplay) / 1000000.0);
        previousDisplay = result.Time;
        string trace = String.Format(CultureInfo.InvariantCulture,
            "UGEVR_STEAMXR submit frame={0} session={1} swapchain={2} image={3} display={4} width={5} height={6} headX={7:R} relativeX={8:R} trigger={9:R} active={10} moved={11} recentered={12} released={13}",
            sequence, result.Session, result.Swapchain, result.Image, result.Time, result.Width, result.Height,
            input.HeadX, input.RelativeX, input.Trigger, input.Active, input.Moved, input.Recentered, input.Released);
#if ENABLE_IL2CPP && !UNITY_EDITOR
        uint format = UgevrSteamXRColorFormat();
        Require(format == 28 || format == 29 || format == 87 || format == 91, "original SteamXR swapchain format");
        trace += String.Format(CultureInfo.InvariantCulture, " elapsedMs={0:F6} format={1} positionTracked={2}",
            submitClock.Elapsed.TotalMilliseconds, format, input.PositionTracked);
#endif
        Debug.Log(trace);
        if (result.Phase != 2) { Issue(); return; }
        Require(sequence == 90 && result.Drained == 1 && result.Color == 0 &&
            result.Space == 0 && result.SessionDestroy == 0 && result.Instance == 0, "complete SteamXR graph drain");
        displayIntervals.Sort();
#if UGEVR_DIRECT_SRP
        srp.Retire();
#endif
        double sum = 0;
        foreach (double interval in displayIntervals) sum += interval;
        double average = sum / displayIntervals.Count;
        var bytes = System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
            "{{\"avg_ms\":{0:R},\"p50_ms\":{1:R},\"p95_ms\":{2:R},\"p99_ms\":{3:R},\"fps\":{4:R},\"sample_count\":{5}," +
            "\"basis\":\"OpenXR predicted display cadence\",\"pose\":{6},\"recenter\":{7},\"stereoMirrorVerified\":false}}",
            average, Percentile(.50), Percentile(.95), Percentile(.99), 1000 / average,
            displayIntervals.Count, input.Moved == 1 ? "true" : "false",
            input.Recentered == 1 && input.Released == 1 ? "true" : "false"));
        using (var stream = new FileStream(metricsPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes, 0, bytes.Length);
        running = false;
        Debug.Log("UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified");
        Application.Quit(input.Moved == 1 && input.Recentered == 1 && input.Released == 1 ? 0 : 2);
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
