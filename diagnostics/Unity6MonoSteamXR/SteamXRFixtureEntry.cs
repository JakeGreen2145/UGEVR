using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;

public sealed class SteamXRFixtureEntry : MonoBehaviour
{
    const string Manifest = @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json";
    const string LoaderDigest = "6E3D17B5AE139B964612ACFDC1A188FC8823539F8BA0DE2BC6693206DFA8AE3C";
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
#if ENABLE_IL2CPP && !UNITY_EDITOR
    const bool Il2Cpp = true;
#else
    const bool Il2Cpp = false;
#endif
    [SerializeField] bool builtForIl2Cpp;
    public void ConfigureBackend(bool value) { builtForIl2Cpp = value; }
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
    ulong generation, submitted, submittedGeneration;
    long previousDisplay;
    string config, metrics;
    bool started, finished, poseCommanded, triggerCommanded;
    bool predictAhead, aheadArmed;
    ulong fusedReceipts;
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
        internal uint PositionTracked;
        internal float OriginX, OriginY, OriginZ;
    }

    [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
    static extern Status UgevrD3D12SteamXRStatus();

    [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrD3D12TakeSteamXRReceipt(ulong generation, ulong sequence,
        out Scheduler.XRStatus report, out Status stream);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern ulong GetTickCount64();

    void Awake()
    {
        try
        {
            Require(builtForIl2Cpp == Il2Cpp && Application.platform == RuntimePlatform.WindowsPlayer && IntPtr.Size == 8 &&
                Application.unityVersion == "6000.0.64f1" && GraphicsSettings.currentRenderPipeline == authoredPipeline &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 && !Application.isBatchMode &&
                !Screen.fullScreen && Screen.width == 640 && Screen.height == 480 &&
                Application.runInBackground, "Unity 6 D3D12 window and authored backend");
            Require(authoredPipeline ? pipelineLabel == "URP" || pipelineLabel == "HDRP" :
                pipelineLabel == "Built-in", "typed authored pipeline");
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
            var ahead = Environment.GetEnvironmentVariable("UGEVR_STEAMXR_PREDICT_AHEAD");
            Require(String.IsNullOrEmpty(ahead) || (ahead == "1" && srp != null && Il2Cpp),
                "invalid SRP prediction comparison control");
            predictAhead = ahead == "1";
            UnityEngine.Debug.Log("UGEVR_STEAMXR_D3D12 predictAhead=" + (predictAhead ? "on" : "off"));
            loader = new Loader(a[11], srp != null);
            clock = Stopwatch.StartNew();
            UnityEngine.Debug.Log("UGEVR_DIRECT_SIMULATOR host=Unity6000.0.64f1 backend=" + (Il2Cpp ? "IL2CPP" : "Mono") + " pipeline=" + pipelineLabel + " api=D3D12");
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
                started = true;
                Require(Scheduler.StartXR(generation, loader.Binding, loader, steamFixture: true, steamSrp: srp != null),
                    "D3D12 SteamXR scheduler admission");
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
            if (aheadArmed && status.Submitted > submitted &&
                UgevrD3D12TakeSteamXRReceipt(submittedGeneration, submitted + 1, out var receipt, out var receiptStatus))
            {
                Record(receipt, receiptStatus);
                ++fusedReceipts;
            }
            switch (xr.Phase)
            {
                case Scheduler.XRPhase.Waiting:
                case Scheduler.XRPhase.Ready:
                    if (status.Submitted > submitted) Record(xr, status);
                    if (submitted == 90)
                    {
                        Require(!predictAhead || fusedReceipts > 0, "opt-in prediction path never exercised");
                        UnityEngine.Debug.Log("UGEVR_STEAMXR_D3D12 fusedReceipts=" + fusedReceipts);
                        Advance(Scheduler.XRStep.ExitSteam);
                    }
                    else
                    {
                        var next = xr.Frame;
                        ++next.Number;
                        if (predictAhead && !aheadArmed && poseCommanded && triggerCommanded && status.Released == 1 &&
                            xr.Phase == Scheduler.XRPhase.Ready && xr.Outcome == Scheduler.XROutcome.Submitted)
                        {
                            Advance(Scheduler.XRStep.PredictSteamSrpAhead, next);
                            aheadArmed = true;
                        }
                        else Advance(Scheduler.XRStep.Predict, next);
                    }
                    return;
                case Scheduler.XRPhase.Predicted:
                    Advance(srp == null ? Scheduler.XRStep.ProduceSteam : Scheduler.XRStep.PrepareSteamSrp);
                    return;
                case Scheduler.XRPhase.RenderingSrp:
                    Require(status.Submitted == submitted, "prior stereo receipt was not observed");
                    try
                    {
                        srp.Render(xr, status.Format, new Vector3(status.OriginX, status.OriginY, status.OriginZ),
                            status.Recentered == 1 && status.Released == 1, out var left, out var right);
                        Require(Scheduler.AdvanceXR(Scheduler.XRStep.AdoptSteamSrp, xr.Frame, left, right), "SRP eye handoff");
                    }
                    catch (Exception error)
                    {
                        BeginFailedSrp(error);
                        return;
                    }
                    if (Il2Cpp)
                        for (int eye = 0; eye < 2; ++eye)
                            UnityEngine.Debug.Log(String.Format(Invariant,
                                "UGEVR_STEAMXR_D3D12 eye pipeline={0} generation={1} nativeFrame={2} display={3} eye={4} detached=yes",
                                pipelineLabel, xr.Frame.Generation, xr.Frame.Number, xr.Frame.DisplayTime, eye));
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

    void BeginFailedSrp(Exception error)
    {
        UnityEngine.Debug.LogError("UGEVR_STEAMXR_D3D12 SRP_RENDER_FAILED " + error.Message);
        // Queue after any partial eye work and retain the original targets
        // through both GPU completion and native callback retirement.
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
        bool transferOk = xr.Transfer == Scheduler.Result.Complete ||
            (s.Submitted < 90 && (xr.Transfer == Scheduler.Result.Queued || xr.Transfer == Scheduler.Result.Pending));
        Require(s.Submitted == submitted + 1 && s.Submitted <= 90 &&
            s.DisplayTime > previousDisplay && xr.Frame.DisplayTime == s.DisplayTime &&
            xr.Outcome == Scheduler.XROutcome.Submitted && transferOk &&
            xr.Release == 0 && xr.End == 0 && xr.Width > 0 && xr.Height > 0, "exact fenced stereo submit");
        if (previousDisplay != 0) cadence.Add((s.DisplayTime - previousDisplay) / 1000000.0);
        previousDisplay = s.DisplayTime;
        submitted = s.Submitted;
        submittedGeneration = xr.Frame.Generation;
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
        string trace = String.Format(Invariant,
            "UGEVR_STEAMXR submit frame={0} generation={1} display={2} width={3} height={4} headX={5:R} relativeX={6:R} trigger={7:R} active={8} moved={9} recentered={10} released={11}",
            submitted, xr.Frame.Generation, s.DisplayTime, xr.Width, xr.Height, s.Head, s.Relative, s.Trigger,
            s.Active, s.Moved, s.Recentered, s.Released);
        if (Il2Cpp) trace += String.Format(Invariant,
            " nativeFrame={0} format={1} positionTracked={2} transfer={3} release={4} end={5} elapsedMs={6:F6}",
            xr.Frame.Number, s.Format, s.PositionTracked, xr.Transfer, xr.Release, xr.End, clock.Elapsed.TotalMilliseconds);
        UnityEngine.Debug.Log(trace);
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

        static readonly Access access = AllowQueue;
        static readonly Joined joined = IsJoined;
        static volatile Loader active;
        static readonly IntPtr OwnerContext = new IntPtr(1);
        readonly bool allowSrpEyes;
        FileStream file;
        IntPtr module, token, originalQueue;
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
            allowSrpEyes = srp;
            CheckPath(path);
            Require(Path.GetFileName(path) == "openxr_loader.dll" &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                GetModuleHandleW("openxr_loader.dll") == IntPtr.Zero &&
                GetModuleHandleW("openxr_simulator.dll") == IntPtr.Zero &&
                GetModuleHandleW("openvr_api.dll") == IntPtr.Zero, "private Valve loader");
            Require(active == null, "one SteamXR loader owner");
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
                    Context = OwnerContext,
                    Access = Marshal.GetFunctionPointerForDelegate(access),
                    Joined = Marshal.GetFunctionPointerForDelegate(joined)
                };
                Require(owner.Get != IntPtr.Zero && owner.Destroy != IntPtr.Zero, "Valve loader dispatch");
                Binding = Marshal.AllocHGlobal(Marshal.SizeOf<Owner>());
                Marshal.StructureToPtr(owner, Binding, false);
                active = this;
            }
            catch { Dispose(); throw; }
        }

        [AOT.MonoPInvokeCallback(typeof(Access))]
        static bool AllowQueue(IntPtr context, IntPtr queue, IntPtr frame, IntPtr eyes)
        {
            var owner = active;
            if (owner == null || context != OwnerContext || queue == IntPtr.Zero ||
                frame == IntPtr.Zero || (eyes != IntPtr.Zero && !owner.allowSrpEyes)) return false;
            var prior = Interlocked.CompareExchange(ref owner.originalQueue, queue, IntPtr.Zero);
            return prior == IntPtr.Zero || prior == queue;
        }

        [AOT.MonoPInvokeCallback(typeof(Joined))]
        static bool IsJoined(IntPtr context, IntPtr actual)
        {
            var owner = active;
            return context == OwnerContext && owner != null && actual != IntPtr.Zero &&
                Volatile.Read(ref owner.token) == actual;
        }

        internal void Join(IntPtr completed) { Volatile.Write(ref token, completed); }

        public void Dispose()
        {
            if (active == this) active = null;
            if (Binding != IntPtr.Zero) Marshal.FreeHGlobal(Binding);
            Binding = IntPtr.Zero;
            if (module != IntPtr.Zero) FreeLibrary(module);
            module = IntPtr.Zero;
            file?.Dispose();
            file = null;
        }
    }
}
