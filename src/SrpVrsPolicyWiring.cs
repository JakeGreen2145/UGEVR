using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    public readonly struct SrpVrsPolicyWiringDiagnostics
    {
        public readonly string Route;
        public readonly bool Active;
        public readonly bool Disposed;
        public readonly long TotalTicks;
        public readonly long ForwardedTicks;
        public readonly long FailedTicks;
        public readonly long SrpUnavailableTicks;
        public readonly long RecordedFrameSamples;
        public readonly SrpVrsPolicyBridgeDiagnostics Bridge;

        public SrpVrsPolicyWiringDiagnostics(
            string route,
            bool active,
            bool disposed,
            long totalTicks,
            long forwardedTicks,
            long failedTicks,
            long srpUnavailableTicks,
            long recordedFrameSamples,
            SrpVrsPolicyBridgeDiagnostics bridge)
        {
            Route = route ?? "unknown";
            Active = active;
            Disposed = disposed;
            TotalTicks = totalTicks;
            ForwardedTicks = forwardedTicks;
            FailedTicks = failedTicks;
            SrpUnavailableTicks = srpUnavailableTicks;
            RecordedFrameSamples = recordedFrameSamples;
            Bridge = bridge;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(320);
            sb.Append("SRP_DYNAMIC_VRS route=").Append(Route);
            sb.Append(" active=").Append(Active ? "true" : "false");
            sb.Append(" disposed=").Append(Disposed ? "true" : "false");
            sb.Append(" ticks=").Append(TotalTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" forwarded=").Append(ForwardedTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" failed=").Append(FailedTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" srpUnavailable=").Append(SrpUnavailableTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" samples=").Append(RecordedFrameSamples.ToString(CultureInfo.InvariantCulture));
            sb.Append(" applyMode=").Append(Bridge.ApplyMode);
            sb.Append(" hasApplied=").Append(Bridge.HasAppliedTier ? "true" : "false");
            sb.Append(" tier=").Append(Bridge.AppliedTier);
            sb.Append(" transitions=").Append(Bridge.AppliedTransitions.ToString(CultureInfo.InvariantCulture));
            sb.Append(" skipped=").Append(Bridge.SkippedUnchanged.ToString(CultureInfo.InvariantCulture));
            sb.Append(" applyFailures=").Append(Bridge.ApplyFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" sinkUnavailable=").Append(Bridge.SinkUnavailableCount.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc runtime wiring connecting SrpCoordinatorRuntimeHost.CurrentFoveationDecision
    // to either VRS backend via SrpVrsFoveationPolicyBridge.
    // Default OFF (UGEVR_SRP_DYNAMIC_VRS=1): returns null with 0 B alloc when disabled.
    // Fails closed with explicit diagnostics if SRP coordinator, foveation policy, or VRS is inactive.
    public sealed class SrpVrsPolicyWiring : IDisposable, IStereoWorkTiming
    {
        public const string EnvEnableDynamicVrs = "UGEVR_SRP_DYNAMIC_VRS";
        static readonly Func<long> DefaultTimestampProvider = Stopwatch.GetTimestamp;

        readonly string route;
        readonly Action<string> logInfo;
        readonly Action<string> logWarning;
        readonly Func<long> getTimestampTicks;
        readonly double ticksToMilliseconds;

        SrpCoordinatorRuntimeHost srpHost;
        ISrpVrsTierSink vrsHost;
        SrpVrsFoveationPolicyBridge bridge;
        SrpVrsPolicyBridgeDiagnostics finalBridgeDiagnostics;

        bool disposed;
        bool loggedSrpUnavailable;
        bool loggedVrsUnavailable;
        bool inStereoFrameWork;
        long workStartTimestampTicks;
        long totalTicks;
        long forwardedTicks;
        long failedTicks;
        long srpUnavailableTicks;
        long recordedFrameSamples;

        public string Route => route;
        public bool Disposed => disposed;
        public SrpVrsFoveationPolicyBridge Bridge => disposed ? null : bridge;

        public bool Active
        {
            get
            {
                if (disposed) return false;
                var currentSrp = srpHost;
                if (currentSrp == null || !currentSrp.Active) return false;
                var quality = currentSrp.QualityPresetController;
                if (quality == null || !quality.Enabled) return false;
                var adapter = currentSrp.FoveationPolicyAdapter;
                if (adapter == null || !adapter.Enabled) return false;
                var currentVrs = vrsHost;
                return currentVrs != null && currentVrs.IsAvailable;
            }
        }

        public static bool IsEnvOptInEnabled(Func<string, string> getEnv = null)
        {
            return IsEnabled(FoveatedRenderingPreset.Off, getEnv);
        }

        public static bool IsEnabled(FoveatedRenderingPreset preset, Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            string raw = env(EnvEnableDynamicVrs);
            if (string.IsNullOrEmpty(raw)) return (uint)preset >= 1 && (uint)preset <= 3;
            string trimmed = raw.Trim();
            return trimmed == "1" ||
                   string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase);
        }

        public static SrpVrsPolicyWiring TryCreate(
            bool optInEnabled,
            SrpCoordinatorRuntimeHost srpHost,
            D3D12FoveatedVrsRuntimeHost vrsHost,
            string route,
            Action<string> logInfo = null,
            Action<string> logWarning = null,
            Func<long> getTimestampTicks = null,
            long timestampFrequency = 0L)
        {
            if (!optInEnabled)
                return null;

            return TryCreateForSink(true, srpHost, vrsHost == null ? null : new D3D12VrsHostTierSink(vrsHost),
                route, logInfo, logWarning, getTimestampTicks, timestampFrequency);
        }

        public static SrpVrsPolicyWiring TryCreateForSink(
            bool optInEnabled,
            SrpCoordinatorRuntimeHost srpHost,
            ISrpVrsTierSink vrsHost,
            string route,
            Action<string> logInfo = null,
            Action<string> logWarning = null,
            Func<long> getTimestampTicks = null,
            long timestampFrequency = 0L)
        {
            if (!optInEnabled)
                return null;

            string resolvedRoute = string.IsNullOrEmpty(route) ? "unknown" : route;

            if (srpHost == null || !srpHost.Active)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=srp_host_inactive");
                return null;
            }

            if (srpHost.QualityPresetController == null || !srpHost.QualityPresetController.Enabled)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=srp_quality_preset_disabled");
                return null;
            }

            if (srpHost.FoveationPolicyAdapter == null || !srpHost.FoveationPolicyAdapter.Enabled)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=srp_foveation_policy_disabled");
                return null;
            }

            if (vrsHost == null || !vrsHost.IsAvailable)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=vrs_host_inactive");
                return null;
            }

            var bridge = SrpVrsFoveationPolicyBridge.CreateForSink(
                new SrpVrsPolicyBridgeConfig(true),
                vrsHost);
            if (bridge == null)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=bridge_unavailable");
                return null;
            }

            long resolvedFreq = timestampFrequency > 0L ? timestampFrequency : Stopwatch.Frequency;
            if (resolvedFreq <= 0L) resolvedFreq = 10000000L;
            var wiring = new SrpVrsPolicyWiring(
                resolvedRoute,
                srpHost,
                vrsHost,
                bridge,
                logInfo,
                logWarning,
                getTimestampTicks ?? DefaultTimestampProvider,
                1000.0 / resolvedFreq);
            var bridgeDiag = bridge.ReadDiagnostics();
            SafeLog(logInfo,
                "SRP_DYNAMIC_VRS_ENABLED route=" + resolvedRoute +
                " applyMode=" + bridgeDiag.ApplyMode +
                " initialTier=" + srpHost.LastFoveationTier);
            return wiring;
        }

        SrpVrsPolicyWiring(
            string route,
            SrpCoordinatorRuntimeHost srpHost,
            ISrpVrsTierSink vrsHost,
            SrpVrsFoveationPolicyBridge bridge,
            Action<string> logInfo,
            Action<string> logWarning,
            Func<long> getTimestampTicks,
            double ticksToMilliseconds)
        {
            this.route = route;
            this.srpHost = srpHost;
            this.vrsHost = vrsHost;
            this.bridge = bridge;
            this.logInfo = logInfo;
            this.logWarning = logWarning;
            this.getTimestampTicks = getTimestampTicks;
            this.ticksToMilliseconds = ticksToMilliseconds;
        }

        // Marks the start of active stereo render/submit work (after runtime pose/frame-wait
        // acquisition) so pacing/vsync idle time between frames is excluded from policy timing.
        public void BeginStereoFrameWork()
        {
            if (disposed)
                return;

            workStartTimestampTicks = getTimestampTicks();
            inStereoFrameWork = true;
        }

        // Cancels an in-progress stereo work bracket (e.g. skipped/pending/aborted frame)
        // without recording a sample.
        public void CancelStereoFrameWork()
        {
            inStereoFrameWork = false;
            workStartTimestampTicks = 0L;
        }

        // Completes an active stereo work bracket (zero-alloc) and feeds the measured active
        // render/submit duration (excluding pacing/vsync idle time) into
        // SrpCoordinatorRuntimeHost.TryRecordStereoFrameTimeMs().
        public bool CompleteStereoFrameWork()
        {
            if (disposed || !inStereoFrameWork)
                return false;

            long startTicks = workStartTimestampTicks;
            inStereoFrameWork = false;
            workStartTimestampTicks = 0L;

            long deltaTicks = getTimestampTicks() - startTicks;
            if (deltaTicks <= 0L)
                return false;

            var currentSrp = srpHost;
            if (currentSrp == null || !currentSrp.Active)
                return false;

            float workDurationMs = (float)(deltaTicks * ticksToMilliseconds);
            SrpStereoQualityRecommendation ignored;
            if (!currentSrp.TryRecordStereoFrameTimeMs(workDurationMs, out ignored))
                return false;

            ++recordedFrameSamples;
            return true;
        }

        // Steady-state per-frame forwarding: 0 B heap allocations when state is unchanged.
        // Returns true if the current foveation policy tier is active on the VRS host.
        public bool Tick()
        {
            if (disposed)
                return false;

            ++totalTicks;

            var currentSrp = srpHost;
            var adapter = currentSrp != null ? currentSrp.FoveationPolicyAdapter : null;
            if (currentSrp == null || !currentSrp.Active || adapter == null || !adapter.Enabled)
            {
                ++srpUnavailableTicks;
                ++failedTicks;
                if (!loggedSrpUnavailable)
                {
                    loggedSrpUnavailable = true;
                    SafeLog(logWarning, "SRP_DYNAMIC_VRS_SUSPENDED route=" + route + " reason=srp_host_inactive");
                }
                return false;
            }

            loggedSrpUnavailable = false;

            var decision = currentSrp.CurrentFoveationDecision;
            var currentBridge = bridge;
            if (currentBridge == null)
            {
                ++failedTicks;
                return false;
            }

            bool applied = currentBridge.ApplyDecision(ref decision);
            if (disposed)
                return false;
            if (applied)
            {
                loggedVrsUnavailable = false;
                ++forwardedTicks;
                return true;
            }

            ++failedTicks;
            var currentVrs = vrsHost;
            if ((currentVrs == null || !currentVrs.IsAvailable) &&
                !loggedVrsUnavailable)
            {
                loggedVrsUnavailable = true;
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_SUSPENDED route=" + route + " reason=vrs_host_inactive");
            }
            return false;
        }

        // Resets forwarding counters and applied-tier latch so the next Tick() re-applies cleanly.
        public void Reset()
        {
            if (disposed)
                return;

            if (bridge != null)
                bridge.Reset();

            totalTicks = 0;
            forwardedTicks = 0;
            failedTicks = 0;
            srpUnavailableTicks = 0;
            recordedFrameSamples = 0;
            inStereoFrameWork = false;
            workStartTimestampTicks = 0L;
            loggedSrpUnavailable = false;
            loggedVrsUnavailable = false;
        }

        public SrpVrsPolicyWiringDiagnostics ReadDiagnostics()
        {
            var bridgeDiag = !disposed && bridge != null
                ? bridge.ReadDiagnostics()
                : finalBridgeDiagnostics;

            return new SrpVrsPolicyWiringDiagnostics(
                route,
                Active,
                disposed,
                totalTicks,
                forwardedTicks,
                failedTicks,
                srpUnavailableTicks,
                recordedFrameSamples,
                bridgeDiag);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            var currentBridge = bridge;
            finalBridgeDiagnostics = currentBridge != null
                ? currentBridge.ReadDiagnostics()
                : default(SrpVrsPolicyBridgeDiagnostics);

            disposed = true;
            inStereoFrameWork = false;
            workStartTimestampTicks = 0L;
            srpHost = null;
            vrsHost = null;
            bridge = null;

            try
            {
                if (currentBridge != null)
                    currentBridge.Reset();
            }
            catch
            {
            }

            if (logInfo != null)
            {
                SafeLog(logInfo, ReadDiagnostics().FormatDiagnostic());
            }
        }

        static void SafeLog(Action<string> logger, string message)
        {
            if (logger == null || string.IsNullOrEmpty(message))
                return;
            try
            {
                logger(message);
            }
            catch
            {
            }
        }
    }
}
