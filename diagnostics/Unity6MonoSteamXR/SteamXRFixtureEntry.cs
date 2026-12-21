using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;

public sealed class SteamXRFixtureEntry : MonoBehaviour
{
    const string Manifest = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json";
    const string LoaderDigest = "6E3D17B5AE139B964612ACFDC1A188FC8823539F8BA0DE2BC6693206DFA8AE3C";
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    readonly List<double> cadence = new List<double>(89);
    [SerializeField] string pipelineLabel = "Built-in";
    [SerializeField] RenderPipelineAsset authoredPipeline;
    [SerializeField] Material marker;
    SteamXRSrpEyes srp;
    Stopwatch clock;

    public void ConfigureSrp(string pipeline, RenderPipelineAsset asset, Material material)
    {
        pipelineLabel = pipeline;
        authoredPipeline = asset;
        marker = material;
    }
    Loader loader;
    ulong generation, submitted;
    long previousDisplay;
    string config, metrics;
    bool started, finished, poseCommanded, triggerCommanded;
    GraphicsFence failedEyeFence;
    bool failedEyeFenceQueued;
    double srpCleanupDeadline;
    int lastState = -1, lastFormat = -1;

    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        internal ulong Submitted;
        internal long DisplayTime;
        internal float Head, Relative, Trigger;
        internal uint Active, Moved, Recentered, Released;
        internal int Format, State, DestroyInput, EndSession;
        internal float OriginX, OriginY, OriginZ;
    }

    [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
    static extern Status UgevrD3D12SteamXRStatus();
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern ulong GetTickCount64();

    void Awake()
    {
        try
        {
#if ENABLE_IL2CPP
            throw new InvalidOperationException("Expected the Mono fixture");
#endif
            Require(Application.platform == RuntimePlatform.WindowsPlayer && IntPtr.Size == 8 &&
                Application.unityVersion == "6000.0.64f1" && GraphicsSettings.currentRenderPipeline == authoredPipeline &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 && !Application.isBatchMode &&
                !Screen.fullScreen && Screen.width == 640 && Screen.height == 480 &&
                Application.runInBackground, "Unity 6 Mono Built-in D3D12 window");
            var a = Environment.GetCommandLineArgs();
            Require(a.Length == 12 && a[1] == "-force-d3d12" && a[2] == "-screen-fullscreen" && a[3] == "0" &&
                a[4] == "-screen-width" && a[5] == "640" && a[6] == "-screen-height" && a[7] == "480" &&
                a[8] == "-logFile" && a[10] == "-ugevr-steamxr-compound", "exact SteamXR argv");
            Require(Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") == Manifest &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_API_LAYER_PATH")) &&
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("XR_ENABLE_API_LAYERS")), "child-only Valve runtime");
            config = Environment.GetEnvironmentVariable("VR_CONFIG_PATH");
            CheckPath(Path.Combine(config, "steamvr.vrsettings"));
            var scope = Directory.GetParent(config);
            Require(config == Path.Combine(scope.FullName, "config") &&
                Regex.IsMatch(scope.Name, @"\Aopenvr-[a-f0-9]{32}\z") &&
                Environment.GetEnvironmentVariable("VR_OVERRIDE") == Path.GetDirectoryName(Manifest) &&
                Environment.GetEnvironmentVariable("VR_LOG_PATH") == Path.Combine(scope.FullName, "logs") &&
                Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE") == Path.Combine(scope.FullName, "openvrpaths.vrpath") &&
                !File.Exists(Path.Combine(config, "pose.txt")) && !File.Exists(Path.Combine(config, "hands.txt")),
                "fresh private SteamVR environment");
            CheckPath(a[9]);
            Require(Path.GetFileName(a[9]) == "player.log", "private log name");
            metrics = Path.Combine(Path.GetDirectoryName(a[9]), "metrics.json");
            if (authoredPipeline) srp = new SteamXRSrpEyes(authoredPipeline, marker);
            loader = new Loader(a[11], srp != null);
            clock = Stopwatch.StartNew();
            UnityEngine.Debug.Log("UGEVR_DIRECT_SIMULATOR host=Unity6000.0.64f1 backend=Mono pipeline=" + pipelineLabel + " api=D3D12");
        }
        catch (Exception error) { Fail(error); }
    }

    void Update()
    {
        if (finished || loader == null) return;
        try
        {
            if (srpCleanupDeadline > 0)
            {
                DrainFailedSrp();
                return;
            }
            Require(clock.Elapsed.TotalSeconds < 35, "SteamXR callback deadline");
            var unity = Scheduler.Read();
            if (!started)
            {
                if (unity.Generation == 0 || unity.Result != Scheduler.Result.Ready) return;
                generation = unity.Generation;
                started = Scheduler.StartXR(generation, loader.Binding, loader, steamFixture: true, steamSrp: srp != null);
                Require(started, "D3D12 SteamXR scheduler admission");
                return;
            }
            Require(unity.Generation == generation && !unity.RetirementRequired, "original Unity device generation");
            if (unity.Outstanding) return;
            var xr = Scheduler.UgevrD3D12XRStatus();
            var status = UgevrD3D12SteamXRStatus();
            if (status.State != lastState || status.Format != lastFormat)
            {
                UnityEngine.Debug.Log("UGEVR_STEAMXR_D3D12 state=" + status.State + " format=" + status.Format);
                lastState = status.State;
                lastFormat = status.Format;
            }
            switch (xr.Phase)
            {
                case Scheduler.XRPhase.Waiting:
                case Scheduler.XRPhase.Ready:
                    if (status.Submitted > submitted) Record(xr, status);
                    if (submitted == 90) Advance(Scheduler.XRStep.ExitSteam);
                    else
                    {
                        var next = xr.Frame;
                        ++next.Number;
                        Advance(Scheduler.XRStep.Predict, next);
                    }
                    return;
                case Scheduler.XRPhase.Predicted:
                    Advance(srp == null ? Scheduler.XRStep.ProduceSteam : Scheduler.XRStep.PrepareSteamSrp);
                    return;
                case Scheduler.XRPhase.RenderingSrp:
                    try
                    {
                        srp.Render(xr, status.Format, new Vector3(status.OriginX, status.OriginY, status.OriginZ),
                            status.Recentered == 1 && status.Released == 1, out var left, out var right);
                        Require(Scheduler.AdvanceXR(Scheduler.XRStep.AdoptSteamSrp, xr.Frame, left, right), "SRP eye handoff");
                    }
                    catch (Exception error)
                    {
                        UnityEngine.Debug.LogError("UGEVR_STEAMXR_D3D12 SRP_RENDER_FAILED " + error.Message);
                        // Queue after any partial eye work. Keep both targets until this
                        // fence and the native owner's callback retirement are confirmed.
                        srpCleanupDeadline = clock.Elapsed.TotalSeconds + 5;
                        try
                        {
                            using (var commands = new CommandBuffer())
                            {
                                failedEyeFence = commands.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                                    SynchronisationStageFlags.AllGPUOperations);
                                Graphics.ExecuteCommandBuffer(commands);
                                failedEyeFenceQueued = true;
                            }
                        }
                        catch (Exception fenceError)
                        {
                            UnityEngine.Debug.LogError("UGEVR_STEAMXR_D3D12 SRP_RETIREMENT_UNCONFIRMED " + fenceError.Message);
                        }
                    }
                    return;
                case Scheduler.XRPhase.Producing:
                    Advance(Scheduler.XRStep.SubmitSteam);
                    return;
                case Scheduler.XRPhase.Copying:
                    Advance(Scheduler.XRStep.Fence);
                    return;
                case Scheduler.XRPhase.Exiting:
                    Advance(Scheduler.XRStep.PollSteamExit);
                    return;
                case Scheduler.XRPhase.Closing:
                    Advance(Scheduler.XRStep.Stop);
                    return;
                case Scheduler.XRPhase.Closed:
                    Complete(xr, status);
                    return;
                default: throw new InvalidOperationException("Unexpected XR phase " + xr.Phase);
            }
        }
        catch (Exception error) { Fail(error); }
    }

    void DrainFailedSrp()
    {
        Require(clock.Elapsed.TotalSeconds < srpCleanupDeadline, "SRP failure cleanup deadline");
        var unity = Scheduler.Read();
        Require(unity.Generation == generation && !unity.RetirementRequired, "original Unity device generation during SRP cleanup");
        if (unity.Outstanding) return;
        var xr = Scheduler.UgevrD3D12XRStatus();
        if (xr.Phase != Scheduler.XRPhase.Closed)
        {
            // Stop resolves the retained prediction with zero layers on the XR owner.
            Advance(Scheduler.XRStep.Stop);
            return;
        }
        Require(failedEyeFenceQueued, "SRP eye fence could not be queued");
        if (!failedEyeFence.passed) return;
        loader.Join(Scheduler.LastToken);
        Require(Scheduler.TryDrain(true), "SRP failure callback drain");
        started = false;
        srp.Dispose();
        finished = true;
        UnityEngine.Debug.LogError("UGEVR_STEAMXR_D3D12 SRP_RENDER_REFUSED cleanup completed");
        Application.Quit(2);
    }
    static void Advance(Scheduler.XRStep step, Scheduler.XRFrame frame = default)
    {
        Require(Scheduler.AdvanceXR(step, frame), "D3D12 XR rejected " + step);
    }

    void Record(Scheduler.XRStatus xr, Status s)
    {
        Require(s.Submitted == submitted + 1 && s.Submitted <= 90 &&
            s.DisplayTime > previousDisplay && xr.Frame.DisplayTime == s.DisplayTime &&
            xr.Outcome == Scheduler.XROutcome.Submitted && xr.Transfer == Scheduler.Result.Complete &&
            xr.Release == 0 && xr.End == 0 && xr.Width > 0 && xr.Height > 0, "exact fenced stereo submit");
        if (previousDisplay != 0) cadence.Add((s.DisplayTime - previousDisplay) / 1000000.0);
        previousDisplay = s.DisplayTime;
        submitted = s.Submitted;
        if (!poseCommanded)
        {
            Command("pose.txt", "0.15 1.7 0 0 0 0");
            poseCommanded = true;
        }
        else if (!triggerCommanded && s.Moved == 1 && s.Active == 1 && s.Trigger < .25f)
        {
            Command("hands.txt", GetTickCount64().ToString(Invariant) + " 600 0 0 0 0 1 0 0");
            triggerCommanded = true;
            UnityEngine.Debug.Log("UGEVR_STEAMXR right trigger pulse issued");
        }
        UnityEngine.Debug.Log(String.Format(Invariant,
            "UGEVR_STEAMXR submit frame={0} generation={1} display={2} width={3} height={4} headX={5:R} relativeX={6:R} trigger={7:R} active={8} moved={9} recentered={10} released={11}",
            submitted, xr.Frame.Generation, s.DisplayTime, xr.Width, xr.Height, s.Head, s.Relative, s.Trigger,
            s.Active, s.Moved, s.Recentered, s.Released));
    }

    void Complete(Scheduler.XRStatus xr, Status s)
    {
        loader.Join(Scheduler.LastToken);
        Require(Scheduler.TryDrain(true), "final Unity callback drain");
        started = false;
        srp?.Dispose();
        Require(submitted == 90 && xr.Failure == Int32.MinValue && xr.DestroyColor == 0 &&
            xr.DestroySpace == 0 && xr.DestroySession == 0 && xr.DestroyInstance == 0 &&
            s.DestroyInput == 0 && s.EndSession == 0 && cadence.Count == 89,
            "complete OpenXR graph drain, xr=" + xr.Failure);
        cadence.Sort();
        double sum = 0;
        foreach (double value in cadence) sum += value;
        double mean = sum / cadence.Count;
        bool input = s.Recentered == 1 && s.Released == 1;
        string json = String.Format(Invariant,
            "{{\"avg_ms\":{0:R},\"p50_ms\":{1:R},\"p95_ms\":{2:R},\"p99_ms\":{3:R},\"fps\":{4:R},\"sample_count\":89," +
            "\"basis\":\"OpenXR predicted display cadence\",\"pose\":{5},\"recenter\":{6},\"stereoMirrorVerified\":false}}",
            mean, Percentile(.50), Percentile(.95), Percentile(.99), 1000 / mean,
            s.Moved == 1 ? "true" : "false", input ? "true" : "false");
        WriteNew(metrics, json);
        finished = true;
        UnityEngine.Debug.Log("UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified");
        Application.Quit(s.Moved == 1 && input ? 0 : 2);
    }

    double Percentile(double q) => cadence[(int)Math.Ceiling(q * cadence.Count) - 1];

    void Command(string name, string line)
    {
        var path = Path.Combine(config, name);
        WriteNew(path + ".new", line + Environment.NewLine);
        File.Move(path + ".new", path);
    }

    static void WriteNew(string path, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
        }
    }

    static void CheckPath(string path)
    {
        Require(Path.GetPathRoot(path) == @"X:\" && Path.GetFullPath(path) == path,
            "canonical private X path");
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            Require(parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) == 0, "ordinary path ancestry");
    }

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    void Fail(Exception error)
    {
        finished = true;
        UnityEngine.Debug.LogError("UGEVR_STEAMXR_D3D12 " + (started ? "HELD " : "REFUSED ") + error.Message);
        if (!started)
        {
            loader?.Dispose();
            srp?.Dispose();
            Application.Quit(2);
        }
    }

    sealed class Loader : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        delegate bool Access(IntPtr context, IntPtr queue, IntPtr frame, IntPtr externalEyes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        delegate bool Joined(IntPtr context, IntPtr token);
        [StructLayout(LayoutKind.Sequential)]
        struct Owner { internal IntPtr Get, Destroy, Context, Access, Joined; }

        readonly Access access;
        readonly Joined joined;
        FileStream file;
        IntPtr module, token;
        internal IntPtr Binding { get; private set; }

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint capacity);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool FreeLibrary(IntPtr module);

        internal Loader(string path, bool srp)
        {
            CheckPath(path);
            Require(Path.GetFileName(path) == "openxr_loader.dll" &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                GetModuleHandleW("openxr_loader.dll") == IntPtr.Zero &&
                GetModuleHandleW("openxr_simulator.dll") == IntPtr.Zero &&
                GetModuleHandleW("openvr_api.dll") == IntPtr.Zero, "private Valve loader");
            access = (_, queue, frame, externalEyes) => queue != IntPtr.Zero && frame != IntPtr.Zero && (srp || externalEyes == IntPtr.Zero);
            joined = (_, actual) => token != IntPtr.Zero && actual == token;
            try
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using (var hash = SHA256.Create())
                    Require(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") == LoaderDigest, "Valve loader digest");
                module = LoadLibraryExW(path, IntPtr.Zero, 0x900);
                Require(module != IntPtr.Zero, "LoadLibraryExW error " + Marshal.GetLastWin32Error());
                var canonical = new StringBuilder(1024);
                uint length = GetModuleFileNameW(module, canonical, 1024);
                Require(length > 0 && length < 1024 && String.Equals(canonical.ToString(), path, StringComparison.OrdinalIgnoreCase),
                    "loaded Valve module identity");
                var owner = new Owner {
                    Get = GetProcAddress(module, "xrGetInstanceProcAddr"),
                    Destroy = GetProcAddress(module, "xrDestroyInstance"),
                    Access = Marshal.GetFunctionPointerForDelegate(access),
                    Joined = Marshal.GetFunctionPointerForDelegate(joined)
                };
                Require(owner.Get != IntPtr.Zero && owner.Destroy != IntPtr.Zero, "Valve loader dispatch");
                Binding = Marshal.AllocHGlobal(Marshal.SizeOf<Owner>());
                Marshal.StructureToPtr(owner, Binding, false);
            }
            catch { Dispose(); throw; }
        }

        internal void Join(IntPtr completed) { token = completed; }

        public void Dispose()
        {
            if (Binding != IntPtr.Zero) Marshal.FreeHGlobal(Binding);
            Binding = IntPtr.Zero;
            if (module != IntPtr.Zero) FreeLibrary(module);
            module = IntPtr.Zero;
            file?.Dispose();
            file = null;
        }
    }
}
