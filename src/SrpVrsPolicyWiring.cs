using System;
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
        public readonly SrpVrsPolicyBridgeDiagnostics Bridge;

        public SrpVrsPolicyWiringDiagnostics(
            string route,
            bool active,
            bool disposed,
            long totalTicks,
            long forwardedTicks,
            long failedTicks,
            long srpUnavailableTicks,
            SrpVrsPolicyBridgeDiagnostics bridge)
        {
            Route = route ?? "unknown";
            Active = active;
            Disposed = disposed;
            TotalTicks = totalTicks;
            ForwardedTicks = forwardedTicks;
            FailedTicks = failedTicks;
            SrpUnavailableTicks = srpUnavailableTicks;
            Bridge = bridge;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(288);
            sb.Append("SRP_DYNAMIC_VRS route=").Append(Route);
            sb.Append(" active=").Append(Active ? "true" : "false");
            sb.Append(" disposed=").Append(Disposed ? "true" : "false");
            sb.Append(" ticks=").Append(TotalTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" forwarded=").Append(ForwardedTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" failed=").Append(FailedTicks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" srpUnavailable=").Append(SrpUnavailableTicks.ToString(CultureInfo.InvariantCulture));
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
    // to D3D12FoveatedVrsRuntimeHost via SrpVrsFoveationPolicyBridge + D3D12VrsHostTierSink.
    // Default OFF (UGEVR_SRP_DYNAMIC_VRS=1): returns null with 0 B alloc when disabled.
    // Fails closed with explicit diagnostics if SRP coordinator, foveation policy, or D3D12 VRS is inactive.
    public sealed class SrpVrsPolicyWiring : IDisposable
    {
        public const string EnvEnableDynamicVrs = "UGEVR_SRP_DYNAMIC_VRS";

        readonly string route;
        readonly Action<string> logInfo;
        readonly Action<string> logWarning;

        SrpCoordinatorRuntimeHost srpHost;
        D3D12FoveatedVrsRuntimeHost vrsHost;
        SrpVrsFoveationPolicyBridge bridge;
        SrpVrsPolicyBridgeDiagnostics finalBridgeDiagnostics;

        bool disposed;
        bool loggedSrpUnavailable;
        bool loggedVrsUnavailable;
        long totalTicks;
        long forwardedTicks;
        long failedTicks;
        long srpUnavailableTicks;

        public string Route => route;
        public bool Disposed => disposed;
        public SrpVrsFoveationPolicyBridge Bridge => disposed ? null : bridge;

        public bool Active =>
            !disposed &&
            srpHost != null &&
            srpHost.Active &&
            srpHost.FoveationPolicyAdapter != null &&
            srpHost.FoveationPolicyAdapter.Enabled &&
            vrsHost != null &&
            vrsHost.Active &&
            !vrsHost.Draining &&
            !vrsHost.Stopped;

        public static bool IsEnvOptInEnabled(Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            string raw = env(EnvEnableDynamicVrs);
            if (string.IsNullOrEmpty(raw)) return false;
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
            Action<string> logWarning = null)
        {
            if (!optInEnabled)
                return null;

            string resolvedRoute = string.IsNullOrEmpty(route) ? "unknown" : route;

            if (srpHost == null || !srpHost.Active)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=srp_host_inactive");
                return null;
            }

            if (srpHost.FoveationPolicyAdapter == null || !srpHost.FoveationPolicyAdapter.Enabled)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=srp_foveation_policy_disabled");
                return null;
            }

            if (vrsHost == null || !vrsHost.Active || vrsHost.Draining || vrsHost.Stopped)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=vrs_host_inactive");
                return null;
            }

            var bridge = SrpVrsFoveationPolicyBridge.CreateForUnity(
                new SrpVrsPolicyBridgeConfig(true),
                vrsHost);
            if (bridge == null)
            {
                SafeLog(logWarning, "SRP_DYNAMIC_VRS_DISABLED route=" + resolvedRoute + " reason=bridge_unavailable");
                return null;
            }

            var wiring = new SrpVrsPolicyWiring(resolvedRoute, srpHost, vrsHost, bridge, logInfo, logWarning);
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
            D3D12FoveatedVrsRuntimeHost vrsHost,
            SrpVrsFoveationPolicyBridge bridge,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            this.route = route;
            this.srpHost = srpHost;
            this.vrsHost = vrsHost;
            this.bridge = bridge;
            this.logInfo = logInfo;
            this.logWarning = logWarning;
        }

        // Steady-state per-frame forwarding: 0 B heap allocations when state is unchanged.
        // Returns true if the current foveation policy tier is active on the VRS host.
        public bool Tick()
        {
            if (disposed)
                return false;

            ++totalTicks;

            var currentSrp = srpHost;
            if (currentSrp == null || !currentSrp.Active ||
                currentSrp.FoveationPolicyAdapter == null || !currentSrp.FoveationPolicyAdapter.Enabled)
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
            if ((currentVrs == null || !currentVrs.Active || currentVrs.Draining || currentVrs.Stopped) &&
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
