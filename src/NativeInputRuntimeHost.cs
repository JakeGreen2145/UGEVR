using System;

namespace Ugevr
{
    public struct NativeInputRoutingConfig
    {
        public const string RoutingEnvironmentKey = "UGEVR_NATIVE_INPUT_ROUTING";

        public NativeInputRoutingProfile Profile;

        public bool Enabled
        {
            get { return Profile != NativeInputRoutingProfile.Disabled; }
        }

        public static NativeInputRoutingProfile ParseProfile(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return NativeInputRoutingProfile.Disabled;
            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "gamepad", StringComparison.OrdinalIgnoreCase))
                return NativeInputRoutingProfile.GamepadFirst;
            if (string.Equals(trimmed, "kbm", StringComparison.OrdinalIgnoreCase))
                return NativeInputRoutingProfile.KeyboardMouseOnly;
            if (string.Equals(trimmed, "hybrid", StringComparison.OrdinalIgnoreCase))
                return NativeInputRoutingProfile.HybridAll;
            return NativeInputRoutingProfile.Disabled;
        }

        public static NativeInputRoutingConfig Resolve(string configValue)
        {
            return Resolve(configValue, Environment.GetEnvironmentVariable(RoutingEnvironmentKey));
        }

        public static NativeInputRoutingConfig Resolve(string configValue, string envValue)
        {
            string effective = !string.IsNullOrEmpty(envValue) ? envValue : configValue;
            return new NativeInputRoutingConfig
            {
                Profile = ParseProfile(effective),
            };
        }
    }

    // Zero-allocation controller state sampler for NativeInputRuntimeHost.
    public interface INativeInputControllerSource
    {
        bool TrySampleControllers(ref NativeInputControllerPair pair);
    }

    // Opt-in, fail-closed runtime host that drives NativeInputCoordinatorBridge from
    // Injector's Update() loop with zero managed allocations on the hot path.
    public sealed class NativeInputRuntimeHost : IDisposable
    {
        private const float MaxFrameDeltaSeconds = 0.1f;

        private readonly NativeInputRoutingConfig config;
        private readonly NativeInputCoordinatorBridge bridge;
        private readonly INativeInputControllerSource source;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;

        private NativeInputControllerPair pairBuffer;
        private NativeInputControllerPair neutralPair;
        private NativeInputSixDofFlags lastSixDofFlags;
        private bool sixDofInitialized;
        private bool started;
        private bool active;
        private bool faulted;
        private bool shutdownLogged;
        private bool sentNeutralAfterPause;
        private ulong tickCount;

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            config = routingConfig;
            bridge = coordinatorBridge;
            source = controllerSource;
            logInfo = infoLogger;
            logWarning = warningLogger;
            pairBuffer = new NativeInputControllerPair();
            neutralPair = new NativeInputControllerPair();
            lastSixDofFlags = NativeInputSixDofFlags.None;
            sixDofInitialized = false;
            started = false;
            active = false;
            faulted = false;
            shutdownLogged = false;
            sentNeutralAfterPause = true;
            tickCount = 0UL;
        }

        public NativeInputRoutingProfile Profile { get { return config.Profile; } }
        public bool Enabled { get { return config.Enabled; } }
        public bool Active { get { return active && !faulted; } }
        public bool Faulted { get { return faulted; } }
        public ulong TickCount { get { return tickCount; } }

        public bool Start()
        {
            if (started || faulted) return Active;
            started = true;
            if (!config.Enabled) return false;
            if (bridge == null || !bridge.Available)
            {
                faulted = true;
                EmitWarning("NATIVE_INPUT_DISABLED reason=bridge_unavailable profile=" + config.Profile +
                    " status=" + (bridge != null ? bridge.LastStatus : -5));
                return false;
            }

            if (!bridge.SetRoutingProfile(config.Profile))
            {
                faulted = true;
                int status = bridge.LastStatus;
                bridge.Reset();
                EmitWarning("NATIVE_INPUT_DISABLED reason=set_profile_failed profile=" + config.Profile +
                    " status=" + status);
                return false;
            }

            active = true;
            sentNeutralAfterPause = true;
            sixDofInitialized = false;
            EmitInfo("NATIVE_INPUT_ENABLED profile=" + config.Profile + " available=True");
            return true;
        }

        // Hot path: must remain zero-allocation when active and healthy.
        public bool Tick(float deltaSeconds, bool vrActiveAndFocused, NativeInputSixDofFlags sixDofFlags)
        {
            if (!active || faulted) return false;

            float dt = SanitizeDeltaSeconds(deltaSeconds);

            if (!sixDofInitialized || sixDofFlags != lastSixDofFlags)
            {
                if (!bridge.SetSixDofOwnership(sixDofFlags))
                {
                    HandleNativeFault("set_sixdof_failed");
                    return false;
                }
                lastSixDofFlags = sixDofFlags;
                sixDofInitialized = true;
            }

            if (vrActiveAndFocused && source != null && source.TrySampleControllers(ref pairBuffer))
            {
                if (!bridge.UpdateVrControllers(ref pairBuffer, dt))
                {
                    HandleNativeFault("update_controllers_failed");
                    return false;
                }
                sentNeutralAfterPause = false;
            }
            else if (!sentNeutralAfterPause)
            {
                if (!bridge.UpdateVrControllers(ref neutralPair, dt))
                {
                    HandleNativeFault("neutral_release_failed");
                    return false;
                }
                sentNeutralAfterPause = true;
            }

            if (!bridge.BeginUnityFrame(dt))
            {
                HandleNativeFault("begin_unity_frame_failed");
                return false;
            }

            tickCount++;
            return true;
        }

        public void Shutdown(string reason)
        {
            if (!config.Enabled)
            {
                active = false;
                return;
            }
            if (!active && shutdownLogged) return;

            bool hadActiveSession = active;
            active = false;

            ulong pendingRaw = 0UL;
            int lastStatus = bridge != null ? bridge.LastStatus : -5;
            if (bridge != null)
            {
                if (bridge.Available)
                {
                    NativeInputDiagnostics diag;
                    if (bridge.TryReadDiagnostics(out diag))
                        pendingRaw = diag.PendingRawInputEvents;
                }
                bridge.Reset();
                lastStatus = bridge.LastStatus;
            }

            if ((hadActiveSession || faulted) && !shutdownLogged)
            {
                shutdownLogged = true;
                EmitInfo("NATIVE_INPUT_SHUTDOWN reason=" + (reason ?? "unspecified") +
                    " profile=" + config.Profile +
                    " ticks=" + tickCount +
                    " pendingRaw=" + pendingRaw +
                    " lastStatus=" + lastStatus);
            }
        }

        public void Dispose()
        {
            Shutdown("dispose");
        }

        private void HandleNativeFault(string reason)
        {
            faulted = true;
            Shutdown(reason);
        }

        private static float SanitizeDeltaSeconds(float dt)
        {
            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt < 0.0f) return 0.0f;
            if (dt > MaxFrameDeltaSeconds) return MaxFrameDeltaSeconds;
            return dt;
        }

        private void EmitInfo(string line)
        {
            if (logInfo != null) logInfo(line);
        }

        private void EmitWarning(string line)
        {
            if (logWarning != null) logWarning(line);
        }
    }
}
