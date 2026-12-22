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
        private NativeInputHapticsRouter hapticsRouter;
        private NativeInputSixDofPoseProvider sixDofProvider;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;

        private NativeInputRoutingProfile activeProfile;
        private NativeInputControllerPair pairBuffer;
        private NativeInputControllerPair neutralPair;
        private NativeInputSixDofFlags lastSixDofFlags;
        private NativeInputSixDofSnapshot lastSixDofSnapshot;
        private bool hasLastSixDofSnapshot;
        private bool sixDofInitialized;
        private bool started;
        private bool active;
        private bool faulted;
        private bool hapticsQuiesced;
        private bool sixDofQuiesced;
        private bool shutdownLogged;
        private bool sentNeutralAfterPause;
        private ulong tickCount;

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            Action<string> infoLogger,
            Action<string> warningLogger)
            : this(routingConfig, coordinatorBridge, controllerSource, null, null, infoLogger, warningLogger)
        {
        }

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            NativeInputHapticsRouter optionalHapticsRouter,
            Action<string> infoLogger,
            Action<string> warningLogger)
            : this(routingConfig, coordinatorBridge, controllerSource, optionalHapticsRouter, null, infoLogger, warningLogger)
        {
        }

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            NativeInputHapticsRouter optionalHapticsRouter,
            NativeInputSixDofPoseProvider optionalSixDofProvider,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            config = routingConfig;
            bridge = coordinatorBridge;
            source = controllerSource;
            hapticsRouter = optionalHapticsRouter;
            sixDofProvider = optionalSixDofProvider;
            logInfo = infoLogger;
            logWarning = warningLogger;
            activeProfile = routingConfig.Profile;
            pairBuffer = new NativeInputControllerPair();
            neutralPair = new NativeInputControllerPair();
            lastSixDofFlags = NativeInputSixDofFlags.None;
            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
            sixDofInitialized = false;
            started = false;
            active = false;
            faulted = false;
            sixDofQuiesced = false;
            shutdownLogged = false;
            sentNeutralAfterPause = true;
            tickCount = 0UL;
        }

        public NativeInputRoutingProfile Profile { get { return activeProfile; } }
        public bool Enabled { get { return config.Enabled; } }
        public bool Active { get { return active && !faulted; } }
        public bool Faulted { get { return faulted; } }
        public ulong TickCount { get { return tickCount; } }
        public NativeInputHapticsRouter HapticsRouter { get { return hapticsRouter; } }
        public bool HapticsEnabled { get { return hapticsRouter != null && hapticsRouter.Enabled && !hapticsQuiesced; } }
        public bool HapticsQuiesced { get { return hapticsQuiesced; } }
        public NativeInputSixDofPoseProvider SixDofProvider { get { return sixDofProvider; } }
        public bool SixDofEnabled { get { return sixDofProvider != null && sixDofProvider.Enabled && !sixDofQuiesced; } }
        public bool SixDofQuiesced { get { return sixDofQuiesced; } }

        // Late-binds an opt-in 6DOF pose provider after runtime init (e.g. after OpenVR.Init()
        // succeeds following Awake()). Never replaces an already-attached provider.
        public bool AttachSixDofProvider(NativeInputSixDofPoseProvider provider)
        {
            if (provider == null || !provider.Enabled || !active || faulted || sixDofProvider != null)
            {
                return false;
            }
            sixDofProvider = provider;
            sixDofQuiesced = false;
            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
            return true;
        }
        public NativeInputSixDofSnapshot LastSixDofSnapshot { get { return lastSixDofSnapshot; } }
        public NativeInputSixDofDiagnostics SixDofDiagnostics
        {
            get
            {
                NativeInputSixDofDiagnostics diag = default(NativeInputSixDofDiagnostics);
                if (sixDofProvider != null)
                {
                    sixDofProvider.ReadDiagnostics(out diag);
                }
                return diag;
            }
        }

        // Late-binds an opt-in haptics router after runtime init (e.g. after OpenVR.Init()
        // succeeds following Awake()). Never replaces an already-attached router.
        public bool AttachHapticsRouter(NativeInputHapticsRouter router)
        {
            if (router == null || !router.Enabled || !active || faulted || hapticsRouter != null)
            {
                return false;
            }
            hapticsRouter = router;
            hapticsQuiesced = false;
            return true;
        }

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

        // Synchronized profile + 6DOF ownership switch on the live bridge.
        public bool ApplyProfileSwitch(NativeInputRoutingProfile profile)
        {
            if (!active || faulted || bridge == null || !bridge.Available) return false;
            if (profile == NativeInputRoutingProfile.Disabled)
            {
                active = false;
                activeProfile = NativeInputRoutingProfile.Disabled;
                if (hasLastSixDofSnapshot)
                {
                    lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                    hasLastSixDofSnapshot = false;
                }
            }

            if (hapticsRouter != null)
            {
                bool ok = hapticsRouter.ApplyProfileSwitch(bridge, profile);
                if (ok)
                {
                    activeProfile = profile;
                    lastSixDofFlags = hapticsRouter.EffectiveSixDofFlags;
                    sixDofInitialized = true;
                }
                return ok;
            }

            if (!bridge.SetRoutingProfile(profile)) return false;
            activeProfile = profile;
            return true;
        }

        // Hot path: must remain zero-allocation when active and healthy.
        public bool Tick(float deltaSeconds, bool vrActiveAndFocused, NativeInputSixDofFlags sixDofFlags)
        {
            if (!active || faulted) return false;

            float dt = SanitizeDeltaSeconds(deltaSeconds);
            NativeInputSixDofFlags effectiveSixDof = hapticsRouter != null
                ? (sixDofFlags | hapticsRouter.EffectiveSixDofFlags)
                : sixDofFlags;

            if (!sixDofInitialized || effectiveSixDof != lastSixDofFlags)
            {
                if (!bridge.SetSixDofOwnership(effectiveSixDof))
                {
                    HandleNativeFault("set_sixdof_failed");
                    return false;
                }
                lastSixDofFlags = effectiveSixDof;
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

            if (hapticsRouter != null && hapticsRouter.Enabled)
            {
                if (hapticsQuiesced)
                {
                    TryStopHapticsSafely();
                }
                else
                {
                    try
                    {
                        hapticsRouter.PollAndDispatch(bridge, vrActiveAndFocused && !sentNeutralAfterPause);
                    }
                    catch (Exception ex)
                    {
                        hapticsQuiesced = true;
                        EmitWarning("NATIVE_INPUT_HAPTICS_QUIESCED reason=sink_exception error=" + ex.GetType().Name);
                        TryStopHapticsSafely();
                    }
                }
            }

            if (sixDofProvider != null && sixDofProvider.Enabled)
            {
                if (!vrActiveAndFocused || sixDofQuiesced)
                {
                    if (hasLastSixDofSnapshot)
                    {
                        lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                        hasLastSixDofSnapshot = false;
                    }
                }
                else
                {
                    try
                    {
                        NativeInputSixDofSnapshot sampled;
                        if (sixDofProvider.Sample(out sampled) && active && !faulted)
                        {
                            lastSixDofSnapshot = sampled;
                            hasLastSixDofSnapshot = true;
                        }
                        else if (hasLastSixDofSnapshot)
                        {
                            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                            hasLastSixDofSnapshot = false;
                        }
                    }
                    catch (Exception ex)
                    {
                        sixDofQuiesced = true;
                        if (hasLastSixDofSnapshot)
                        {
                            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                            hasLastSixDofSnapshot = false;
                        }
                        EmitWarning("NATIVE_INPUT_SIXDOF_QUIESCED reason=source_exception error=" + ex.GetType().Name);
                    }
                }
            }

            tickCount++;
            return true;
        }

        private void TryStopHapticsSafely()
        {
            if (hapticsRouter == null) return;
            try
            {
                hapticsRouter.Stop();
            }
            catch (Exception)
            {
                // NativeInputHapticsRouter keeps sinkStopped == false until StopAll()
                // succeeds, so subsequent Tick() / Shutdown() / Dispose() calls retry.
            }
        }

        public void Shutdown(string reason)
        {
            if (hasLastSixDofSnapshot)
            {
                lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                hasLastSixDofSnapshot = false;
            }
            if (!config.Enabled)
            {
                active = false;
                if (hapticsRouter != null) hapticsRouter.Stop();
                return;
            }
            if (!active && shutdownLogged)
            {
                // Retry haptics Stop() even after native shutdown was already logged
                // in case a prior StopAll() threw transiently.
                if (hapticsRouter != null) hapticsRouter.Stop();
                return;
            }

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
                    " profile=" + activeProfile +
                    " ticks=" + tickCount +
                    " pendingRaw=" + pendingRaw +
                    " lastStatus=" + lastStatus);
            }

            // Stop haptics AFTER native bridge.Reset() so a throwing sink never
            // leaves native input routing enabled and remains retryable.
            if (hapticsRouter != null)
            {
                hapticsRouter.Stop();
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
