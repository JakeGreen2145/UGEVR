using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ugevr;
using Scheduler = Ugevr.UnityD3D12Scheduler;

internal sealed class SceneEntry
{
    const string Plugin = "UgevrUnityD3D12.dll";
    const string Runtime = @"X:\UGEVR\private-runtime-candidates\SteamVR-il2cpp-provider-free";
    const string LoaderSha = "31F3FE4852266A8B01911505FF088259CEA7560AFEF361B6996CECADEFBA176A";
    const string OptIn = "-ugevr-d3d12-openvr-scene";

    [DllImport(Plugin, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr UgevrSceneOpen(string path);
    [DllImport(Plugin, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr UgevrSceneOpenAuthenticated(string path, byte[] nonce, uint size, uint brokerPid);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern ulong UgevrSceneAdapterLuid(IntPtr device);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern IntPtr UgevrSceneCurrent();
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneIdentity(out uint pid, out ulong created);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneReadPrepare(out PrepareDiagnostic diagnostic);
    enum PrepareStage
    {
        Ready, Preconditions, Factory, Adapter, Device, Clock, Query, CompositorView,
        MissingResource, TextureInterface, TextureDevice, Layout, Format, EyeExtent,
        Staging, AliasedEyes, CpuAllocation
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PrepareDiagnostic
    {
        internal PrepareStage Stage;
        internal int Eye, Hresult, Compositor;
        internal uint Width, Height, TextureFormat, ViewFormat, Dimension, MostDetailedMip, ViewMips,
            TextureMips, ArraySize, Samples, Quality, Usage, Bind, Cpu, Misc;
    }
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrScenePace();
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrScenePaceTimed(out double waitMs);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneEnableExplicitTiming();
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneTimingReceipt(ulong frame, out int code);
    [StructLayout(LayoutKind.Sequential)]
    struct QueueCopy
    {
        internal ulong AdapterLuid, LeftTextureToken, RightTextureToken, LeftFence, RightFence;
    }
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrD3D12SceneQueueCopy(ref Scheduler.Frame frame, out QueueCopy copy);

    [StructLayout(LayoutKind.Sequential)]
    struct InputStatus
    {
        internal float Raw, Relative;
        internal uint Pressed, Moved, Recentered, Released;
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneInteraction(out InputStatus input);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneArm(IntPtr device, ref Scheduler.Frame frame, uint minimumPresent, out uint baseline);
    [StructLayout(LayoutKind.Sequential)]
    struct Presentation
    {
        internal uint Timing, Pid, Focus, Renderer, CanRender, Index, Presents;
        internal float Grid, Fade;
        internal double SystemTime;
        internal bool Ready(uint prior) => Timing == 1 && Pid != 0 && Focus == Pid && Renderer == Pid &&
            CanRender == 1 && Index > prior && Presents != 0 &&
            Grid >= 0 && Grid <= .01f && Fade >= 0 && Fade <= .01f;
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrScenePresentation(out Presentation presentation);
    [StructLayout(LayoutKind.Sequential)]
    struct TimedPresentation
    {
        internal Presentation Row;
        internal float PreSubmitGpuMs, CompositorGpuMs, TotalRenderGpuMs, SubmitCpuMs;
        internal static readonly uint Size = (uint)Marshal.SizeOf(typeof(TimedPresentation));
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrScenePresentationTimed(out TimedPresentation presentation, uint size);

    [StructLayout(LayoutKind.Sequential)]
    struct MirrorReceipt
    {
        internal uint Width, Height, PriorPresent, Present, AfterCopies, AfterRead, LeftFormat, RightFormat, Pid;
        internal ulong ProcessCreated, OpeningQpc, ClosingQpc, QpcFrequency;
    }

    enum CaptureStage
    {
        None, Device, OpeningClock, OpeningSnapshot, OpeningIndex, AfterCopiesSnapshot, AfterCopiesIndex,
        Query, QueryDeadline, GpuReadySnapshot, GpuReadyIndex, Map, MapLayout,
        AfterReadSnapshot, AfterReadIndex, Tags, ClosingClock, PeerLost
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CaptureDiagnostic
    {
        internal CaptureStage FirstRefusal;
        internal int QueryResult, DeviceStatus, MapResult;
        internal uint OpeningIndex, AfterCopiesIndex, GpuReadyIndex, AfterReadIndex, TagsReadMask, Attempt, FirstAttempt;
        internal ulong OpeningQpc, AfterCopiesQpc, GpuReadyQpc, AfterReadQpc, QpcFrequency;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)] internal byte[] Observed;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)] internal byte[] Expected;
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneReadCapture(out CaptureDiagnostic diagnostic);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneObserve(out MirrorReceipt receipt);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneRead(uint eye, [Out] byte[] pixels, uint length);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneClose();

    readonly string output, nonce, moduleObservation;
    readonly Func<int> cameraFrame;
    readonly FixturePipeline pipeline;
    int scoredCameraFrame, sentinelCameraFrame;
    string sentinelSubmitSha256;
    string scoredSubmitSha256;
    string expectedModuleObservation;
    Stopwatch moduleDeadline;
    const int ModuleObservationSeconds = 12;
    readonly Stopwatch deadline = Stopwatch.StartNew();
    UnityD3D12FixtureTextures textures;
    Scheduler.Frame frame;
    IntPtr compositor;
    UnityD3D12OpenVROwner.Binding binding;
    bool attempted, submitted, openAttempted, captureReported;
    const ulong ScoredFrame = 65;
    const ulong FinalSentinel = ScoredFrame + 4;
    const int MinimumWarmups = 24, MinimumWarmupMs = 1800, WarmupSpacingMs = 33, RequiredFreshRows = 4;
    Stopwatch warmupClock, scoredClock;
    long lastWarmupMs;
    uint readyHighWater, priorPresent;
    int consecutive;
    bool handoff;
    readonly bool compound;
    readonly bool independent;
    readonly string brokerNonce;
    readonly uint brokerPid;
    readonly ulong approvedAdapter;
    bool armWritten, mirrorDone, observerReadyWritten;
    readonly bool explicitTiming;
    Presentation beforeWait;
    readonly string simulatorConfig;
    bool poseCommanded, handCommanded;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern ulong GetTickCount64();

    void Command(string name, string value)
    {
        string target = Path.Combine(simulatorConfig, name);
        string temporary = target + "." + nonce + ".new";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(value);
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
        }
        File.Move(temporary, target);
    }
    readonly List<double> frameTimes = new List<double>(64);
    uint timingIndex;
    double timingTime;
    InputStatus input;

    long priorOutcomeTicks, poseReturnTicks;
    int spacingFloorMs;
    double priorOutcomeToPoseMs, waitGetPosesMs;

    static double ElapsedMs(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;

    void PacePair(int warmupSpacing = 0)
    {
        if (explicitTiming)
        {
            Require(UgevrScenePresentation(out beforeWait) == 1, "pre-wait timing unavailable");
            spacingFloorMs = warmupSpacing;
            priorOutcomeToPoseMs = priorOutcomeTicks == 0 ? -1 :
                ElapsedMs(priorOutcomeTicks, Stopwatch.GetTimestamp());
            Require(UgevrScenePaceTimed(out waitGetPosesMs) == 1, "simulator pose refused");
            poseReturnTicks = Stopwatch.GetTimestamp();
        }
        else Require(UgevrScenePace() == 1, "simulator pose refused");
        if (!compound) return;
        int sampled = UgevrSceneInteraction(out input);
        if (sampled != 1)
        {
            string reason;
            switch (sampled)
            {
                case -1: reason = "Scene identity"; break;
                case -2: reason = "Scene focus"; break;
                case -3: reason = "right hand missing"; break;
                case -4: reason = "right hand serial"; break;
                case -5: reason = "right hand state"; break;
                case -6: reason = "pose or trigger transition"; break;
                default: reason = "unknown status"; break;
            }
            throw new InvalidOperationException("private simulator pose/input sample refused: " + reason);
        }
        if (!poseCommanded)
        {
            Command("pose.txt", "0.15 1.7 0 0 0 0\n");
            poseCommanded = true;
        }
        else if (input.Moved == 1 && input.Pressed == 0 && !handCommanded)
        {
            Command("hands.txt", GetTickCount64().ToString(CultureInfo.InvariantCulture) +
                " 400 0 0 0 0 1 0 0\n");
            handCommanded = true;
            UnityEngine.Debug.Log("UGEVR_D3D12_COMPOUND right trigger pulse issued");
        }
        UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "UGEVR_D3D12_COMPOUND input frame={0} raw={1:R} relative={2:R} pressed={3} moved={4} recentered={5} released={6}",
            frame.Number, input.Raw, input.Relative, input.Pressed, input.Moved, input.Recentered, input.Released));
    }

    bool SampleTiming(Presentation row)
    {
        if (!compound || row.Timing != 1 || row.Renderer != row.Pid || row.Focus != row.Pid ||
            row.CanRender != 1 || row.Index <= timingIndex || row.Presents == 0 ||
            row.Grid < 0 || row.Grid > .01f || row.Fade < 0 || row.Fade > .01f ||
            Double.IsNaN(row.SystemTime) || Double.IsInfinity(row.SystemTime) || row.SystemTime <= 0)
            return false;
        // Keep the historical metrics filter unchanged. Only a strictly advancing
        // timestamp supplies a usable GPU sample in the supplemental record.
        bool fresh = timingIndex != 0 && row.SystemTime > timingTime;
        if (fresh)
            frameTimes.Add((row.SystemTime - timingTime) * 1000);
        timingIndex = row.Index;
        timingTime = row.SystemTime;
        return fresh;
    }

    static float TimingMs(float value) => value > 0 && !Single.IsInfinity(value) ? value : -1;

    void ReportBudget(TimedPresentation sample, bool fresh)
    {
        var row = sample.Row;
        // The newest accepted compositor row can predate this pose call.
        // It is a historical sample, never an exact Unity eye-pair duration.
        bool gpuSample = fresh && row.Pid != 0;
        UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "UGEVR_D3D12_BUDGET generation={0} frame={1} warmupSpacingFloorMs={2} priorOutcomeToPoseCallMs={3:F3} " +
            "waitGetPosesMs={4:F3} poseReturnToOutcomeMs={5:F3} compositorIndex={6} compositorSample={7} " +
            "preSubmitGpuMs={8:F3} compositorGpuMs={9:F3} totalRenderGpuMs={10:F3} compositorSubmitCpuMs={11:F3}",
            frame.Generation, frame.Number, spacingFloorMs, priorOutcomeToPoseMs, waitGetPosesMs,
            ElapsedMs(poseReturnTicks, priorOutcomeTicks), row.Index, gpuSample ? 1 : 0,
            gpuSample ? TimingMs(sample.PreSubmitGpuMs) : -1, gpuSample ? TimingMs(sample.CompositorGpuMs) : -1,
            gpuSample ? TimingMs(sample.TotalRenderGpuMs) : -1, gpuSample ? TimingMs(sample.SubmitCpuMs) : -1));
    }

    static double Percentile(List<double> ordered, double probability)
    {
        return ordered[(int)Math.Ceiling(ordered.Count * probability) - 1];
    }

    void WriteMetrics()
    {
        frameTimes.Sort();
        double sum = 0;
        foreach (double sample in frameTimes) sum += sample;
        double average = sum / frameTimes.Count;
        byte[] data = System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
            "{{\"avg_ms\":{0:R},\"p50_ms\":{1:R},\"p95_ms\":{2:R},\"p99_ms\":{3:R},\"fps\":{4:R},\"sample_count\":{5}," +
            "\"basis\":\"focused compositor sample intervals\",\"componentPassed\":true,\"matrixQualified\":false}}\n",
            average, Percentile(frameTimes, .50), Percentile(frameTimes, .95), Percentile(frameTimes, .99),
            1000 / average, frameTimes.Count));
        using (var stream = new FileStream(Path.Combine(Path.GetDirectoryName(output), "metrics.json"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(data, 0, data.Length);
    }

    static bool HudVisible(byte[] pixels, uint width, uint height)
    {
        // The source HUD center is y=9/64. OpenVR Submit reverses its V bounds.
        uint row = height - 1 - height * 9 / 64;
        int index = checked((int)((row * width + width / 2) * 4));
        return pixels[index] == 0 && pixels[index + 1] == 255 && pixels[index + 2] == 0 &&
            pixels[index + 3] == 255;
    }

    internal SceneEntry(string[] args, FixturePipeline pipeline, Func<int> cameraFrame)
    {
        Require(args.Length == 13 && args[1] == "-force-d3d12" && args[2] == "-screen-fullscreen" &&
            args[3] == "0" && args[4] == "-screen-width" && args[5] == "640" && args[6] == "-screen-height" &&
            args[7] == "480" && args[8] == "-logFile" && args[10] == OptIn &&
            args[11] == "-ugevr-openvr-nonce" && Regex.IsMatch(args[12], "\\A[0-9a-f]{32}\\z"), "exact Scene argv");
        nonce = args[12];
        compound = Env("UGEVR_D3D12_COMPOUND") == "1";
        independent = Env("UGEVR_D3D12_ASSOCIATION") == nonce;
        this.pipeline = pipeline;
        this.cameraFrame = cameraFrame;
        Require(cameraFrame == null || independent, "SRP Scene requires authenticated association");
        if (independent)
        {
            brokerNonce = Env("UGEVR_D3D12_BROKER_NONCE");
            Require(compound && brokerNonce != null && Regex.IsMatch(brokerNonce, "\\A[0-9a-f]{64}\\z") &&
                UInt32.TryParse(Env("UGEVR_D3D12_BROKER_PID"), NumberStyles.None, CultureInfo.InvariantCulture, out brokerPid) &&
                brokerPid != 0 && UInt64.TryParse(Env("UGEVR_D3D12_OBSERVER_ADAPTER"), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out approvedAdapter) && approvedAdapter != 0, "association expectations refused");
        }
        explicitTiming = compound && Env("UGEVR_D3D12_TIMING_NONCE") == nonce;
        Require(nonce == Env("UGEVR_OPENVR_FIXTURE_NONCE"), "fixture nonce");
        string scope = Full(Env("UGEVR_OPENVR_FIXTURE_SCOPE"));
        Require(Regex.IsMatch(Path.GetFileName(scope), "\\Aopenvr-[0-9a-f]{32}\\z"), "private scope name");
        Same(Env("UGEVR_OPENVR_FIXTURE_RUNTIME"), Runtime);
        Same(Env("VR_OVERRIDE"), Runtime);
        Same(Env("VR_PATHREG_OVERRIDE"), Path.Combine(scope, "openvrpaths.vrpath"));
        simulatorConfig = Path.Combine(scope, "config");
        Same(Env("VR_CONFIG_PATH"), simulatorConfig);
        if (compound)
        {
            Require(Env("UGEVR_D3D12_COMPOUND_NONCE") == nonce &&
                !File.Exists(Path.Combine(simulatorConfig, "pose.txt")) &&
                !File.Exists(Path.Combine(simulatorConfig, "hands.txt")), "fresh compound simulator commands");
            for (var dir = new DirectoryInfo(simulatorConfig); dir != null; dir = dir.Parent)
                Require(dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0, "ordinary simulator configuration");
        }
        Same(Env("VR_LOG_PATH"), Path.Combine(scope, "logs"));
        string log = Full(args[9]);
        Require(Path.GetFileName(log) == "player.log", "private player log name");
        string audit = Path.GetDirectoryName(log);
        output = Path.Combine(audit, "mirrors");
        moduleObservation = Path.Combine(audit, "module-observed.txt");
        Require(!File.Exists(moduleObservation) && !Directory.Exists(moduleObservation), "stale module observation");
        for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
            Require(dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0, "ordinary mirror directory");
        Require(Directory.GetFileSystemEntries(output).Length == 0, "fresh mirror directory");
    }

    static string Env(string name) { return Environment.GetEnvironmentVariable(name); }

    static string Full(string path)
    {
        Require(!String.IsNullOrEmpty(path) && Path.IsPathRooted(path) &&
            String.Equals(Path.GetPathRoot(path), @"X:\", StringComparison.OrdinalIgnoreCase), "private absolute path");
        string normalized = Path.GetFullPath(path);
        Require(String.Equals(normalized, path, StringComparison.OrdinalIgnoreCase), "canonical private path");
        return normalized;
    }

    static void Same(string left, string right)
    {
        Require(String.Equals(Full(left), Full(right), StringComparison.OrdinalIgnoreCase), "private OpenVR paths");
    }

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    bool ModuleObserved()
    {
        // This includes supervisor module enumeration, file hashing and durable
        // publication. The Scene still requires the original exact acknowledgement.
        if (moduleDeadline.Elapsed.TotalSeconds >= ModuleObservationSeconds)
            throw new TimeoutException("live module observation not acknowledged");
        if (!File.Exists(moduleObservation)) return false;
        Require((File.GetAttributes(moduleObservation) & FileAttributes.ReparsePoint) == 0, "module observation reparse");
        var expected = System.Text.Encoding.ASCII.GetBytes(expectedModuleObservation);
        using (var stream = new FileStream(moduleObservation, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Require(stream.Length == expected.Length, "module observation length");
            foreach (byte value in expected)
                Require(stream.ReadByte() == value, "module observation identity");
            Require(stream.ReadByte() == -1, "module observation trailing bytes");
        }
        return true;
    }

    static void ReportPrepare()
    {
        PrepareDiagnostic d;
        Require(UgevrSceneReadPrepare(out d) == 1, "mirror preparation diagnostic unavailable");
        UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "UGEVR_D3D12_SCENE mirror_prepare stage={0} eye={1} hr=0x{2:X8} compositor={3} texture={4} srv={5} dim={6} " +
            "extent={7}x{8} mostDetailedMip={9} viewMips={10} textureMips={11} array={12} samples={13}:{14} usage={15} bind={16} cpu={17} misc={18}",
            d.Stage, d.Eye, d.Hresult, d.Compositor, d.TextureFormat, d.ViewFormat, d.Dimension,
            d.Width, d.Height, d.MostDetailedMip, d.ViewMips, d.TextureMips, d.ArraySize, d.Samples, d.Quality,
            d.Usage, d.Bind, d.Cpu, d.Misc));
    }

    void ReportCapture()
    {
        CaptureDiagnostic d;
        if (captureReported || UgevrSceneReadCapture(out d) != 1) return;
        captureReported = true;
        var tags = new string[6];
        for (int i = 0; i < tags.Length; i++)
        {
            string observed = (d.TagsReadMask & (1u << i)) == 0 ? "unread" :
                BitConverter.ToString(d.Observed, 4 * i, 4).Replace("-", "");
            tags[i] = observed + "/" + BitConverter.ToString(d.Expected, 4 * i, 4).Replace("-", "");
        }
        UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "UGEVR_D3D12_SCENE mirror_capture first={0} opening={1} afterCopies={2} gpuReady={3} afterRead={4} " +
            "qpc={5},{6},{7},{8} frequency={9} query=0x{10:X8} device=0x{11:X8} map=0x{12:X8} mask=0x{13:X2} tags={14} attempt={15} firstAttempt={16}",
            d.FirstRefusal, d.OpeningIndex, d.AfterCopiesIndex, d.GpuReadyIndex, d.AfterReadIndex,
            d.OpeningQpc, d.AfterCopiesQpc, d.GpuReadyQpc, d.AfterReadQpc, d.QpcFrequency,
            d.QueryResult, d.DeviceStatus, d.MapResult, d.TagsReadMask, String.Join(",", tags), d.Attempt, d.FirstAttempt));
    }

    // Returns null while pending. Never drain or dispose this pair after queue
    // transfer. Even after an orderly shutdown, no consumer retirement is inferred.
    internal string Step()
    {
        var state = Scheduler.Read();
        if (deadline.Elapsed.TotalSeconds >= 20)
            throw new TimeoutException("Scene submission or mirror deadline");
        int renderedFrame = cameraFrame?.Invoke() ?? 0;
        if (!openAttempted && cameraFrame != null && renderedFrame <= 0) return null;
        if (!attempted)
        {
            if (!openAttempted)
            {
                if (state.Generation == 0 || state.Result != Scheduler.Result.Ready) return null;
                frame = new Scheduler.Frame { Generation = state.Generation, Number = 1, Revision = 1 };
                Require(frame.Generation <= 254, "frame tag generation");
                textures = UnityD3D12FixtureTextures.Allocate(frame.Generation);
                Require(textures != null, "typed Scene textures");
                binding = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
                Require(binding.Device != IntPtr.Zero && binding.Queue != IntPtr.Zero, "v7 direct binding");

                string loader = Path.Combine(Runtime, "bin", "win64", "openvr_api.dll");
                // Controller admission separately establishes private runtime custody.
                using (var file = new FileStream(loader, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var hash = SHA256.Create())
                {
                    Require(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") == LoaderSha, "private loader bytes");
                    openAttempted = true;
                    if (independent)
                    {
                        Require(UgevrSceneAdapterLuid(binding.Device) == approvedAdapter, "Scene adapter differs before Init");
                        var bytes = System.Text.Encoding.ASCII.GetBytes(brokerNonce + "\0");
                        try { compositor = UgevrSceneOpenAuthenticated(loader, bytes, (uint)bytes.Length, brokerPid); }
                        finally { Array.Clear(bytes, 0, bytes.Length); }
                    }
                    else compositor = UgevrSceneOpen(loader);
                }
                Require(compositor != IntPtr.Zero, "private Scene refused");
                uint pid;
                ulong created;
                Require(UgevrSceneIdentity(out pid, out created) == 1 && pid > 0 && created > 0, "original Scene process identity");
                expectedModuleObservation = String.Format(CultureInfo.InvariantCulture, "{0} {1} {2}\n", nonce, pid, created);
                UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                    "UGEVR_D3D12_SCENE module_gate nonce={0} pid={1} created={2}", nonce, pid, created));
                moduleDeadline = Stopwatch.StartNew();
            }
            Require(state.Generation == frame.Generation && UgevrSceneCurrent() == compositor, "Scene changed before observation");
            if (!ModuleObserved()) return null;
            if (explicitTiming)
                Require(UgevrSceneEnableExplicitTiming() == 1, "explicit application timing mode refused");
            PacePair();
            attempted = true;
            warmupClock = Stopwatch.StartNew();
            Require(textures.Queue(frame, compositor, UgevrSceneCurrent, _ => false, _ => false), "geometry ticket refused");
            return null;
        }
        Require(state.Generation == frame.Generation, "Scene generation changed");
        if (state.Outstanding) return null;
        if (state.InFlight)
        {
            // Keep the WaitGetPoses frame open while producer and copy fences advance.
            // Another WaitGetPoses here would start a compositor frame before these eyes submit.
            Require(Scheduler.Poll(), "Scene callback refused");
            return null;
        }
        if (!submitted)
        {
            if (explicitTiming) priorOutcomeTicks = Stopwatch.GetTimestamp();
            var outcome = Scheduler.UgevrD3D12Outcome();
            Require(outcome.Frame.Generation == frame.Generation && outcome.Frame.Number == frame.Number &&
                outcome.Frame.Revision == frame.Revision, "wrong submit frame");
            UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "UGEVR_D3D12_SCENE submit nonce={0} generation={1} frame={2} revision={3} status={4} transfer={5} left={6} right={7}",
                nonce, frame.Generation, frame.Number, frame.Revision, outcome.Status, outcome.Transfer, outcome.Left, outcome.Right));
            Require(state.Result == Scheduler.Result.Complete && outcome.Transfer == Scheduler.Result.Complete &&
                outcome.Status == Scheduler.Submission.Submitted && outcome.Left == 0 && outcome.Right == 0, "eye submission refused");
            submitted = true;
            if (frame.Number < ScoredFrame)
            {
                Presentation presentation;
                TimedPresentation sample = default;
                if (explicitTiming)
                {
                    Require(UgevrScenePresentationTimed(out sample, TimedPresentation.Size) == 1,
                        "timed warmup presentation unavailable");
                    presentation = sample.Row;
                    int timingCode;
                    Require(UgevrSceneTimingReceipt(frame.Number, out timingCode) == 1 &&
                        timingCode == 0, "explicit timing/handoff receipt refused");
                    UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                        "UGEVR_D3D12_TIMING frame={0} explicitCode={1} applicationHandoff=1 preValid={2} preIndex={3} prePresents={4} preTime={5:R} postValid={6} postIndex={7} postPresents={8} postTime={9:R}",
                        frame.Number, timingCode, beforeWait.Timing, beforeWait.Index, beforeWait.Presents, beforeWait.SystemTime,
                        presentation.Timing, presentation.Index, presentation.Presents, presentation.SystemTime));
                }
                else Require(UgevrScenePresentation(out presentation) == 1, "warmup presentation unavailable");
                bool fresh = SampleTiming(presentation);
                if (explicitTiming) ReportBudget(sample, fresh);
                bool ready = presentation.Ready(readyHighWater);
                if (ready) readyHighWater = presentation.Index;
                consecutive = ready ? consecutive + 1 : 0;
                lastWarmupMs = warmupClock.ElapsedMilliseconds;
                UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                    "UGEVR_D3D12_SCENE warmup nonce={0} generation={1} frame={2} elapsedMs={3} timing={4} pid={5} " +
                    "focus={6} renderer={7} canRender={8} index={9} presents={10} grid={11:R} fade={12:R} ready={13}",
                    nonce, frame.Generation, frame.Number, lastWarmupMs, presentation.Timing, presentation.Pid,
                    presentation.Focus, presentation.Renderer, presentation.CanRender, presentation.Index,
                    presentation.Presents, presentation.Grid, presentation.Fade, ready ? 1 : 0));
            }
            else
            {
                if (compound)
                {
                    Require(UgevrSceneIdentity(out uint pid, out ulong created) == 1, "scored submit identity refused");
                    var original = System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                        "{{\"key\":{{\"generation\":{0},\"frame\":{1},\"revision\":{2}}},\"pid\":{3}," +
                        "\"processCreated\":{4},\"status\":\"Submitted\",\"left\":{5},\"right\":{6}}}\n",
                        frame.Generation, frame.Number, frame.Revision, pid, created, outcome.Left, outcome.Right));
                    if (frame.Number == ScoredFrame)
                    {
                        scoredCameraFrame = cameraFrame?.Invoke() ?? 0;
                        WriteAudit("submit.json", original);
                        scoredSubmitSha256 = Digest(original);
                    }
                    else
                    {
                        if (frame.Number == FinalSentinel && cameraFrame != null)
                        {
                            sentinelCameraFrame = cameraFrame();
                            sentinelSubmitSha256 = Digest(original);
                        }
                        WriteAudit(String.Format(CultureInfo.InvariantCulture, "sentinel-{0}.json", frame.Number - ScoredFrame), original);
                    }
                }
                scoredClock = Stopwatch.StartNew();
            }
        }

        if (frame.Number < ScoredFrame)
        {
            bool readyToScore = frame.Number >= MinimumWarmups && lastWarmupMs >= MinimumWarmupMs &&
                consecutive >= RequiredFreshRows &&
                (!compound || input.Released == 1 && frameTimes.Count >= 8);
            if (!readyToScore && frame.Number == ScoredFrame - 1)
            {
                Require(UgevrSceneClose() == 1, "Scene shutdown held");
                return "SCENE_SUBMIT_ONLY paced warmup did not reach presentation readiness";
            }
            if (!readyToScore && warmupClock.ElapsedMilliseconds < lastWarmupMs + WarmupSpacingMs) return null;

            var actual = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
            Require(actual.Device == binding.Device && actual.Queue == binding.Queue, "Scene device or queue changed");
            var next = frame;
            next.Number = readyToScore ? ScoredFrame : frame.Number + 1;
            if (readyToScore)
            {
                if (independent && !ObserverArmed(next)) return null;
                if (independent) priorPresent = readyHighWater;
                else
                {
                    int preparation = UgevrSceneArm(binding.Device, ref next, readyHighWater, out priorPresent);
                    if (preparation != 0) ReportPrepare();
                    if (preparation != 1)
                    {
                        Require(UgevrSceneClose() == 1, "Scene shutdown held");
                        return preparation == 0 ? "SCENE_SUBMIT_ONLY ready warmup baseline changed before arm" :
                            "SCENE_SUBMIT_ONLY matched mirror setup refused";
                    }
                }
            }

            Require(Scheduler.ParkWarmup(frame), "warmup custody transfer refused");
            textures = UnityD3D12FixtureTextures.Allocate(next.Generation);
            Require(textures != null, "typed Scene textures");
            frame = next;
            PacePair(readyToScore ? 0 : WarmupSpacingMs);
            submitted = false;
            Require(textures.Queue(frame, compositor, UgevrSceneCurrent, _ => false, _ => false), "paced geometry ticket refused");
            return null;
        }

        if (independent && (mirrorDone || frame.Number > ScoredFrame))
            return AdvanceSentinels();

        long elapsed = scoredClock.ElapsedMilliseconds;
        if (!handoff)
        {
            if (elapsed < 22) return null;
            Presentation timing;
            Require(UgevrScenePresentation(out timing) == 1, "scored presentation unavailable");
            if (!timing.Ready(priorPresent) && elapsed < 66) return null;
            if (explicitTiming)
            {
                Require(UgevrSceneTimingReceipt(frame.Number, out int code) == 1 && code == 0,
                    "scored explicit timing/handoff receipt refused");
                UnityEngine.Debug.Log("UGEVR_D3D12_TIMING frame=65 explicitCode=0 applicationHandoff=1");
            }
            else Require(UgevrScenePace() == 1, "scored wait-only handoff refused");
            UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "UGEVR_D3D12_SCENE handoff nonce={0} generation={1} frame=65 priorPresent={2} wait=0",
                nonce, frame.Generation, priorPresent));
            handoff = true;
        }
        if (independent)
        {
            Require(elapsed < 12000, "independent scored eye evidence deadline");
            if (!SignalObserverWhenPresented() || !SupervisorAck("observer-complete-65.txt")) return null;
            Require(UgevrSceneIdentity(out uint pid, out ulong created) == 1 &&
                    WriteQueueCopy(pid, created), "independent scored app-queue copy evidence refused");
            mirrorDone = true;
            WriteMetrics();
            return null;
        }

        MirrorReceipt receipt;
        int result = UgevrSceneObserve(out receipt);
        if (result == 0)
        {
            if (scoredClock.ElapsedMilliseconds < 250) return null;
            ReportCapture();
            Require(UgevrSceneClose() == 1, "Scene shutdown held");
            return "SCENE_SUBMIT_ONLY scored presentation deadline";
        }
        ReportCapture();
        Require(result != -2, "mirror copy custody held");
        if (result == 1)
        {
            Require(receipt.Width >= 6 && receipt.Width <= 2048 && receipt.Height >= 4 && receipt.Height <= 2048 &&
                receipt.Present > receipt.PriorPresent && receipt.Present == receipt.AfterCopies &&
                receipt.Present == receipt.AfterRead, "mirror bounds or bracket");
            var pixels = new byte[checked((int)(receipt.Width * receipt.Height * 4))];
            byte[] left = compound ? new byte[pixels.Length] : null;
            for (uint eye = 0; eye < 2; ++eye)
            {
                Require(UgevrSceneRead(eye, pixels, (uint)pixels.Length) == 1, "mirror eye read refused");
                if (compound)
                {
                    Require(HudVisible(pixels, receipt.Width, receipt.Height), "recenter HUD missing from compositor eye");
                    if (eye == 0) Buffer.BlockCopy(pixels, 0, left, 0, pixels.Length);
                }
                else Write(eye == 0 ? "left.rgba" : "right.rgba", pixels);
            }
            if (compound)
            {
                Write("left.rgba", left);
                Write("right.rgba", pixels);
                WriteAudit("capture.json", System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                    "{{\"key\":{{\"generation\":{0},\"frame\":{1},\"revision\":{2},\"present\":{3}}}," +
                    "\"pid\":{4},\"processCreated\":{5},\"width\":{6},\"height\":{7}," +
                    "\"eyes\":{{\"left\":\"{8}\",\"right\":\"{9}\"}},\"formats\":{{\"left\":{10},\"right\":{11}}}," +
                    "\"storage\":\"RGBA8\",\"afterCopies\":{12},\"afterRead\":{13}}}\n",
                    frame.Generation, frame.Number, frame.Revision, receipt.Present, receipt.Pid, receipt.ProcessCreated,
                    receipt.Width, receipt.Height, Digest(left), Digest(pixels), receipt.LeftFormat, receipt.RightFormat,
                    receipt.AfterCopies, receipt.AfterRead)));
            }
            Write("scene.json", System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                "{{\"generation\":{0},\"frame\":{1},\"revision\":{2},\"present\":{3},\"width\":{4},\"height\":{5}," +
                "\"leftFormat\":{6},\"rightFormat\":{7},\"pid\":{8},\"processCreated\":{9},\"priorPresent\":{10}," +
                "\"afterCopies\":{11},\"afterRead\":{12},\"openingQpc\":{13},\"closingQpc\":{14},\"qpcFrequency\":{15}," +
                "\"independentAssociation\":false,\"consumerRetired\":false}}\n",
                frame.Generation, frame.Number, frame.Revision, receipt.Present, receipt.Width, receipt.Height,
                receipt.LeftFormat, receipt.RightFormat, receipt.Pid, receipt.ProcessCreated, receipt.PriorPresent,
                receipt.AfterCopies, receipt.AfterRead, receipt.OpeningQpc, receipt.ClosingQpc, receipt.QpcFrequency)));
            if (compound) WriteQueueCopy(receipt.Pid, receipt.ProcessCreated);
        }
        Require(UgevrSceneClose() == 1, "Scene shutdown held");
        if (compound && result == 1) WriteMetrics();
        return result == 1 ? "SCENE_MIRROR_CAPTURED same-client only; consumer retirement unverified" :
            "SCENE_SUBMIT_ONLY mirror bracket or tags refused";
    }

    bool WriteQueueCopy(uint pid, ulong created)
    {
        if (!UgevrD3D12SceneQueueCopy(ref frame, out QueueCopy copy)) return false;
        WriteAudit("queue-copy.json", System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
            "{{\"generation\":{0},\"frame\":{1},\"revision\":{2},\"pid\":{3},\"processCreated\":{4}," +
            "\"adapterLuid\":\"{5:x16}\",\"leftTextureToken\":{6},\"rightTextureToken\":{7}," +
            "\"leftFence\":{8},\"rightFence\":{9},\"submitSha256\":\"{10}\"}}\n",
            frame.Generation, frame.Number, frame.Revision, pid, created, copy.AdapterLuid,
            copy.LeftTextureToken, copy.RightTextureToken, copy.LeftFence, copy.RightFence, scoredSubmitSha256)));
        return true;
    }

    bool ObserverArmed(Scheduler.Frame next)
    {
        if (!armWritten)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                "{0} {1} {2}\n", next.Generation, next.Number, next.Revision));
            WriteAudit($"observer-arm-{next.Number}.txt", bytes);
            armWritten = true;
        }
        return SupervisorAck($"observer-armed-{next.Number}.txt");
    }

    bool SupervisorAck(string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(output), name);
        if (!File.Exists(path)) return false;
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 && new FileInfo(path).Length == 3 &&
            File.ReadAllText(path) == "ok\n", "invalid supervisor acknowledgement");
        return true;
    }

    bool SignalObserverWhenPresented()
    {
        if (observerReadyWritten) return true;
        Require(UgevrScenePresentation(out Presentation presentation) == 1, "association presentation refused");
        if (!presentation.Ready(priorPresent)) return false;
        WriteAudit($"observer-ready-{frame.Number}.txt", System.Text.Encoding.ASCII.GetBytes("ok\n"));
        observerReadyWritten = true;
        return true;
    }

    string AdvanceSentinels()
    {
        Require(scoredClock.ElapsedMilliseconds < 12000, "association acknowledgement deadline");
        if (frame.Number == ScoredFrame && !SupervisorAck("observer-complete-65.txt")) return null;
        if (scoredClock.ElapsedMilliseconds < 33) return null;
        if (frame.Number == FinalSentinel)
        {
            if (!handoff)
            {
                Require(explicitTiming ? UgevrSceneTimingReceipt(frame.Number, out int code) == 1 && code == 0 :
                    UgevrScenePace() == 1, "sentinel handoff refused");
                handoff = true;
            }
            if (!SignalObserverWhenPresented() || !SupervisorAck("observer-closed.txt")) return null;
            if (cameraFrame != null)
            {
                Require(scoredCameraFrame > 0 && sentinelCameraFrame > scoredCameraFrame &&
                    cameraFrame() >= sentinelCameraFrame, "SRP camera evidence missing at scored or sentinel submit");
                Require(UgevrSceneIdentity(out uint pid, out ulong created) == 1, "SRP Scene identity refused");
                WriteAudit(pipeline == FixturePipeline.HDRP ? "hdrp-pipeline.json" : "urp-pipeline.json", System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                    "{{\"pipeline\":\"{7}\",\"asset\":\"{0}\",\"pid\":{1},\"processCreated\":{2}," +
                    "\"scoredCameraFrame\":{3},\"sentinelCameraFrame\":{4},\"scoredSubmitSha256\":\"{5}\"," +
                    "\"sentinelSubmitSha256\":\"{6}\"}}\n",
                    pipeline == FixturePipeline.HDRP ? FixtureEntry.HdrpAssetName : FixtureEntry.UrpAssetName,
                    pid, created, scoredCameraFrame, sentinelCameraFrame,
                    scoredSubmitSha256, sentinelSubmitSha256, pipeline)));
            }
            Require(UgevrSceneClose() == 1, "authenticated Scene shutdown held");
            WriteAudit("scene-closed.txt", System.Text.Encoding.ASCII.GetBytes("ok\n"));
            return "SCENE_ASSOCIATION_INPUTS_RECORDED";
        }
        var next = frame;
        ++next.Number;
        if (next.Number == FinalSentinel && !ObserverArmed(next)) return null;
        var actual = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
        Require(actual.Device == binding.Device && actual.Queue == binding.Queue, "sentinel binding changed");
        Require(UgevrScenePresentation(out Presentation before) == 1, "sentinel baseline refused");
        priorPresent = before.Index;
        Require(Scheduler.ParkWarmup(frame), "sentinel custody transfer refused");
        textures = UnityD3D12FixtureTextures.Allocate(next.Generation);
        Require(textures != null, "typed sentinel textures");
        frame = next;
        PacePair();
        submitted = handoff = observerReadyWritten = armWritten = false;
        Require(textures.Queue(frame, compositor, UgevrSceneCurrent, _ => false, _ => false), "sentinel ticket refused");
        return null;
    }

    internal bool CloseAfterFailure()
    {
        if (!openAttempted) return true;
        if (!independent && submitted && frame.Number == ScoredFrame) ReportCapture();
        var status = Scheduler.Read();
        return !status.Outstanding && !status.InFlight && UgevrSceneClose() == 1;
    }

    void Write(string name, byte[] bytes)
    {
        using (var stream = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes, 0, bytes.Length);
    }

    void WriteAudit(string name, byte[] bytes)
    {
        var target = Path.Combine(Path.GetDirectoryName(output), name);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Move(temporary, target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static string Digest(byte[] bytes)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
}
