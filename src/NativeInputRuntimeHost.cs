using System;
using UnityEngine;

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
            return Resolve(configValue, RuntimeSettings.Read(RoutingEnvironmentKey));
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

    // Resolve once per host start. A runtime may supply its device after the
    // input bridge starts, so late attachments must honor the same opt-ins.
    internal readonly struct NativeInputSessionOptions
    {
        internal readonly bool Haptics, Poses, Profiles, Comfort, Pointer, WeaponMount, Height;

        internal NativeInputSessionOptions(Func<string, string> read)
        {
            Haptics = RuntimeSettings.OptIn(NativeInputHapticsRouter.OptInEnvironmentKey, read);
            Poses = RuntimeSettings.OptIn(NativeInputSixDofPoseProvider.OptInEnvironmentKey, read);
            Profiles = RuntimeSettings.OptIn(NativeInputControllerBindingsProfile.OptInEnvironmentKey, read);
            Comfort = RuntimeSettings.OptIn(NativeInputLocomotionComfortController.OptInEnvironmentKey, read);
            Pointer = RuntimeSettings.OptIn(NativeInputPointerRayRouter.OptInEnvironmentKey, read);
            WeaponMount = RuntimeSettings.OptIn(NativeInputWeaponMountController.OptInEnvironmentKey, read);
            Height = RuntimeSettings.OptIn(NativeInputSeatedStandingHeightCalibrator.OptInEnvironmentKey, read);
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
        private NativeInputWeaponMountController weaponMountController;
        private NativeInputSeatedStandingHeightCalibrator heightCalibrator;
        private NativeInputLocomotionComfortController comfortController;
        private NativeInputPointerRayRouter pointerRayRouter;
        private Transform weaponMountTarget;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;

        private NativeInputRoutingProfile activeProfile;
        private NativeInputControllerPair pairBuffer;
        private NativeInputControllerPair neutralPair;
        private NativeInputSixDofFlags lastSixDofFlags;
        private NativeInputSixDofSnapshot lastSixDofSnapshot;
        private NativeInputSixDofSnapshot lastCalibratedSixDofSnapshot;
        private NativeInputComfortOutput lastComfortOutput;
        private NativeInputPointerRayState lastPointerRayState;
        private bool hasLastSixDofSnapshot;
        private bool hasLastCalibratedSixDofSnapshot;
        private bool sixDofInitialized;
        private bool started;
        private bool active;
        private bool faulted;
        private bool hapticsQuiesced;
        private bool sixDofQuiesced;
        private bool weaponMountQuiesced;
        private bool shutdownLogged;
        private bool sentNeutralAfterPause;
        private bool comfortAwaitingCenter;
        private ulong tickCount;

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            Action<string> infoLogger,
            Action<string> warningLogger)
            : this(routingConfig, coordinatorBridge, controllerSource, null, null, null, infoLogger, warningLogger)
        {
        }

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            NativeInputHapticsRouter optionalHapticsRouter,
            Action<string> infoLogger,
            Action<string> warningLogger)
            : this(routingConfig, coordinatorBridge, controllerSource, optionalHapticsRouter, null, null, infoLogger, warningLogger)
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
            : this(routingConfig, coordinatorBridge, controllerSource, optionalHapticsRouter, optionalSixDofProvider, null, infoLogger, warningLogger)
        {
        }

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            NativeInputHapticsRouter optionalHapticsRouter,
            NativeInputSixDofPoseProvider optionalSixDofProvider,
            NativeInputWeaponMountController optionalWeaponMountController,
            Action<string> infoLogger,
            Action<string> warningLogger)
            : this(routingConfig, coordinatorBridge, controllerSource, optionalHapticsRouter, optionalSixDofProvider, optionalWeaponMountController, null, infoLogger, warningLogger)
        {
        }

        public NativeInputRuntimeHost(
            NativeInputRoutingConfig routingConfig,
            NativeInputCoordinatorBridge coordinatorBridge,
            INativeInputControllerSource controllerSource,
            NativeInputHapticsRouter optionalHapticsRouter,
            NativeInputSixDofPoseProvider optionalSixDofProvider,
            NativeInputWeaponMountController optionalWeaponMountController,
            NativeInputSeatedStandingHeightCalibrator optionalHeightCalibrator,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            config = routingConfig;
            bridge = coordinatorBridge;
            source = controllerSource;
            hapticsRouter = optionalHapticsRouter;
            sixDofProvider = optionalSixDofProvider;
            weaponMountController = optionalWeaponMountController;
            heightCalibrator = optionalHeightCalibrator;
            weaponMountTarget = null;
            logInfo = infoLogger;
            logWarning = warningLogger;
            activeProfile = routingConfig.Profile;
            pairBuffer = new NativeInputControllerPair();
            neutralPair = new NativeInputControllerPair();
            lastSixDofFlags = NativeInputSixDofFlags.None;
            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
            lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
            hasLastSixDofSnapshot = false;
            hasLastCalibratedSixDofSnapshot = false;
            sixDofInitialized = false;
            started = false;
            active = false;
            faulted = false;
            sixDofQuiesced = false;
            weaponMountQuiesced = false;
            shutdownLogged = false;
            sentNeutralAfterPause = true;
            tickCount = 0UL;
        }

        internal MotionInput Motion { get; set; }
        internal bool OwnedGamepadFeedback { get; set; }

        internal bool Pulse(bool right, float level, float seconds, float hz)
        {
            if (!Active || !HapticsEnabled || sentNeutralAfterPause ||
                (lastSixDofFlags & NativeInputSixDofFlags.UiPointerActive) != 0 ||
                (right ? pairBuffer.Right : pairBuffer.Left).Connected == 0) return false;
            try { return hapticsRouter.Pulse(right, level, seconds, hz); }
            catch (Exception)
            {
                hapticsQuiesced = true;
                TryStopHapticsSafely();
                return false;
            }
        }

        internal bool ApplyWorldAim(Transform target, RigidPose world)
        {
            if (!Active || Motion == null || !Motion.Admitted || !WeaponMountEnabled ||
                !SetWeaponMountTarget(target) || target == null) return false;
            var hand = MotionInput.Hand(world);
            return weaponMountController.ApplyHandPose(target, ref hand);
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
        public NativeInputWeaponMountController WeaponMountController { get { return weaponMountController; } }
        public bool WeaponMountEnabled { get { return weaponMountController != null && weaponMountController.Enabled && !weaponMountQuiesced; } }
        public bool WeaponMountQuiesced { get { return weaponMountQuiesced; } }
        public bool WeaponMountRestorePending { get { return weaponMountController != null && weaponMountController.IsMutated; } }
        public NativeInputWeaponMountDiagnostics WeaponMountDiagnostics
        {
            get
            {
                NativeInputWeaponMountDiagnostics diag = default(NativeInputWeaponMountDiagnostics);
                if (weaponMountController != null)
                {
                    weaponMountController.ReadDiagnostics(out diag);
                }
                return diag;
            }
        }
        public NativeInputSeatedStandingHeightCalibrator HeightCalibrator { get { return heightCalibrator; } }
        public bool HeightCalibrationEnabled { get { return heightCalibrator != null && heightCalibrator.Enabled; } }
        public NativeInputSixDofSnapshot LastCalibratedSixDofSnapshot
        {
            get { return hasLastCalibratedSixDofSnapshot ? lastCalibratedSixDofSnapshot : lastSixDofSnapshot; }
        }
        public NativeInputRigCalibrationOffset HeightCalibrationOffset
        {
            get
            {
                NativeInputRigCalibrationOffset offset = default(NativeInputRigCalibrationOffset);
                if (heightCalibrator != null)
                {
                    heightCalibrator.ReadOffset(out offset);
                }
                return offset;
            }
        }
        public NativeInputHeightCalibratorDiagnostics HeightCalibratorDiagnostics
        {
            get
            {
                NativeInputHeightCalibratorDiagnostics diag = default(NativeInputHeightCalibratorDiagnostics);
                if (heightCalibrator != null)
                {
                    heightCalibrator.ReadDiagnostics(out diag);
                }
                return diag;
            }
        }
        public NativeInputLocomotionComfortController ComfortController { get { return comfortController; } }
        public bool ComfortEnabled { get { return comfortController != null && comfortController.Enabled; } }
        public NativeInputComfortOutput LastComfortOutput { get { return lastComfortOutput; } }
        public NativeInputComfortDiagnostics ComfortDiagnostics
        {
            get
            {
                NativeInputComfortDiagnostics diag = default(NativeInputComfortDiagnostics);
                if (comfortController != null)
                {
                    comfortController.ReadDiagnostics(out diag);
                }
                return diag;
            }
        }
        public NativeInputPointerRayRouter PointerRayRouter { get { return pointerRayRouter; } }
        public bool PointerRayEnabled { get { return pointerRayRouter != null && pointerRayRouter.Enabled; } }
        public NativeInputPointerRayState LastPointerRayState { get { return lastPointerRayState; } }
        public NativeInputPointerDiagnostics PointerRayDiagnostics
        {
            get
            {
                return pointerRayRouter != null
                    ? pointerRayRouter.ReadDiagnostics()
                    : default(NativeInputPointerDiagnostics);
            }
        }

        public bool AttachHeightCalibrator(NativeInputSeatedStandingHeightCalibrator calibrator)
        {
            if (calibrator == null || !calibrator.Enabled || !active || faulted || heightCalibrator != null)
            {
                return false;
            }
            heightCalibrator = calibrator;
            if (hasLastSixDofSnapshot)
            {
                ApplyHeightCalibrationToSnapshot();
            }
            return true;
        }

        public bool TryRecenterPlayspace()
        {
            if (!active || faulted || heightCalibrator == null || !heightCalibrator.Enabled || !hasLastSixDofSnapshot)
            {
                return false;
            }
            if (!heightCalibrator.RecenterYawAndPosition(ref lastSixDofSnapshot.Hmd))
            {
                return false;
            }
            ApplyHeightCalibrationToSnapshot();
            return true;
        }

        public bool TryRecalibrateHeight()
        {
            if (!active || faulted || heightCalibrator == null || !heightCalibrator.Enabled || !hasLastSixDofSnapshot)
            {
                return false;
            }
            if (!heightCalibrator.RecalibrateHeight(ref lastSixDofSnapshot.Hmd))
            {
                return false;
            }
            ApplyHeightCalibrationToSnapshot();
            return true;
        }

        public bool SetStandingMode(bool standing)
        {
            if (!active || faulted || heightCalibrator == null || !heightCalibrator.Enabled)
            {
                return false;
            }
            if (!heightCalibrator.SetMode(standing ? NativeInputPlayspaceMode.Standing : NativeInputPlayspaceMode.Seated))
            {
                return false;
            }
            if (hasLastSixDofSnapshot)
            {
                ApplyHeightCalibrationToSnapshot();
            }
            return true;
        }

        public bool AttachComfortController(NativeInputLocomotionComfortController controller)
        {
            if (controller == null || !controller.Enabled || !active || faulted || comfortController != null)
            {
                return false;
            }
            comfortController = controller;
            lastComfortOutput = default(NativeInputComfortOutput);
            return true;
        }

        public bool AttachPointerRayRouter(NativeInputPointerRayRouter router)
        {
            if (router == null || !router.Enabled || !active || faulted || pointerRayRouter != null)
            {
                return false;
            }
            pointerRayRouter = router;
            lastPointerRayState = default(NativeInputPointerRayState);
            return true;
        }

        public bool StepComfort(float moveX, float moveY, float turnX, float deltaSeconds)
        {
            if (!active || faulted || comfortController == null || !comfortController.Enabled || comfortAwaitingCenter ||
                (lastSixDofFlags & NativeInputSixDofFlags.UiPointerActive) != 0)
            {
                return false;
            }
            return comfortController.Step(deltaSeconds, true, moveX, moveY, turnX, out lastComfortOutput);
        }

        public bool AttachWeaponMountController(NativeInputWeaponMountController controller)
        {
            if (controller == null || !controller.Enabled || !active || faulted || weaponMountController != null)
            {
                return false;
            }
            weaponMountController = controller;
            weaponMountQuiesced = false;
            return true;
        }

        public bool SetWeaponMountTarget(Transform target)
        {
            if (weaponMountController != null && !ReferenceEquals(weaponMountTarget, target) && weaponMountController.IsMutated)
            {
                if (!TryRestoreWeaponMountSafely(true))
                {
                    return false;
                }
            }
            weaponMountTarget = target;
            return true;
        }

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

        internal static NativeInputRuntimeHost TryStart(NativeInputRoutingConfig routing,
            INativeInputControllerSource source, INativeInputAbiTransport transport,
            Action<string> logInfo, Action<string> logWarning,
            NativeInputHapticsRouter haptics = null, NativeInputSixDofPoseProvider poses = null)
        {
            if (!routing.Enabled || source == null) return null;
            var bridge = new NativeInputCoordinatorBridge(true, transport);
            var host = new NativeInputRuntimeHost(routing, bridge, source, haptics, poses, logInfo, logWarning);
            return host.Start() ? host : null;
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
            if (Motion != null) Motion.Suspend();
            if (profile == NativeInputRoutingProfile.Disabled)
            {
                active = false;
                activeProfile = NativeInputRoutingProfile.Disabled;
                if (hasLastSixDofSnapshot)
                {
                    lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                    hasLastSixDofSnapshot = false;
                }
                if (hasLastCalibratedSixDofSnapshot)
                {
                    lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                    hasLastCalibratedSixDofSnapshot = false;
                }
                lastComfortOutput = default(NativeInputComfortOutput);
                if (comfortController != null) comfortController.Reset();
                ResetPointerRayPreservingTerminalRelease();
                TryRestoreWeaponMountSafely(true);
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

            if (sixDofProvider != null && sixDofProvider.Enabled)
            {
                if (!vrActiveAndFocused || sixDofQuiesced)
                {
                    if (hasLastSixDofSnapshot)
                    {
                        lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                        hasLastSixDofSnapshot = false;
                    }
                    if (hasLastCalibratedSixDofSnapshot)
                    {
                        lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                        hasLastCalibratedSixDofSnapshot = false;
                    }
                }
                else
                {
                    try
                    {
                        bool sampledOk = sixDofProvider.Sample(out lastSixDofSnapshot);
                        if (sampledOk && active && !faulted)
                        {
                            hasLastSixDofSnapshot = true;
                            if (heightCalibrator != null && heightCalibrator.Enabled)
                            {
                                ApplyHeightCalibrationToSnapshot();
                            }
                            else if (hasLastCalibratedSixDofSnapshot)
                            {
                                lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                                hasLastCalibratedSixDofSnapshot = false;
                            }
                        }
                        else
                        {
                            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                            hasLastSixDofSnapshot = false;
                            if (hasLastCalibratedSixDofSnapshot)
                            {
                                lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                                hasLastCalibratedSixDofSnapshot = false;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        sixDofQuiesced = true;
                        lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                        hasLastSixDofSnapshot = false;
                        if (hasLastCalibratedSixDofSnapshot)
                        {
                            lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                            hasLastCalibratedSixDofSnapshot = false;
                        }
                        EmitWarning("NATIVE_INPUT_SIXDOF_QUIESCED reason=source_exception error=" + ex.GetType().Name);
                    }
                }
            }

            if (!active || faulted) return false;
            bool gameplay = vrActiveAndFocused && (effectiveSixDof & NativeInputSixDofFlags.UiPointerActive) == 0;
            bool sampled = vrActiveAndFocused && source != null && source.TrySampleControllers(ref pairBuffer);
            var routed = pairBuffer;
            if (Motion != null)
            {
                if (!sampled || !gameplay)
                {
                    Motion.Suspend();
                    gameplay = false;
                }
                else gameplay = Motion.Route(ref routed, lastSixDofSnapshot);
            }
            if (sampled && (Motion == null || gameplay))
            {
                if (!bridge.UpdateVrControllers(ref routed, dt))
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
                        if (!gameplay || sentNeutralAfterPause) hapticsRouter.Stop();
                        else if (!OwnedGamepadFeedback)
                            hapticsRouter.PollAndDispatch(bridge, true,
                                pairBuffer.Left.Connected != 0, pairBuffer.Right.Connected != 0);
                    }
                    catch (Exception ex)
                    {
                        hapticsQuiesced = true;
                        EmitWarning("NATIVE_INPUT_HAPTICS_QUIESCED reason=sink_exception error=" + ex.GetType().Name);
                        TryStopHapticsSafely();
                    }
                }
            }

            if (weaponMountController != null && weaponMountController.Enabled)
            {
                if (!active || faulted || !gameplay || sixDofQuiesced || weaponMountQuiesced || !hasLastSixDofSnapshot)
                {
                    if (weaponMountController.IsMutated)
                    {
                        TryRestoreWeaponMountSafely(false);
                    }
                }
                else if ((Motion == null || Motion.Settings.Aim == "off") && !ReferenceEquals(weaponMountTarget, null))
                {
                    try
                    {
                        if (hasLastCalibratedSixDofSnapshot)
                        {
                            weaponMountController.Apply(weaponMountTarget, ref lastCalibratedSixDofSnapshot);
                        }
                        else
                        {
                            weaponMountController.Apply(weaponMountTarget, ref lastSixDofSnapshot);
                        }
                    }
                    catch (Exception ex)
                    {
                        weaponMountQuiesced = true;
                        EmitWarning("NATIVE_INPUT_WEAPON_MOUNT_QUIESCED reason=apply_exception error=" + ex.GetType().Name);
                        TryRestoreWeaponMountSafely(false);
                    }
                }
            }

            if (active && !faulted && comfortController != null && comfortController.Enabled)
            {
                // Keep the pointer live, but never interpret its menu input as a
                // comfort turn. A missing hand cannot count as a centered stick.
                if (!vrActiveAndFocused || sentNeutralAfterPause ||
                    (effectiveSixDof & NativeInputSixDofFlags.UiPointerActive) != 0)
                {
                    comfortAwaitingCenter = true;
                    comfortController.Step(dt, false, 0.0f, 0.0f, 0.0f, out lastComfortOutput);
                }
                else
                {
                    float turn = pairBuffer.Right.ThumbstickX;
                    if (pairBuffer.Right.Connected == 0)
                    {
                        comfortAwaitingCenter = true;
                        turn = 0.0f;
                    }
                    else if (comfortAwaitingCenter)
                    {
                        if (comfortController.TurnCentered(turn)) comfortAwaitingCenter = false;
                        turn = 0.0f;
                    }
                    comfortController.Step(
                        dt,
                        true,
                        pairBuffer.Left.ThumbstickX,
                        pairBuffer.Left.ThumbstickY,
                        turn,
                        out lastComfortOutput);
                }
            }

            if (active && !faulted && pointerRayRouter != null && pointerRayRouter.Enabled)
            {
                float triggerValue = 0.0f;
                if (sampled)
                {
                    triggerValue = pointerRayRouter.Config.Hand == NativeInputMountHand.Left
                        ? pairBuffer.Left.Trigger
                        : pairBuffer.Right.Trigger;
                }

                if (!vrActiveAndFocused || sixDofQuiesced || !hasLastSixDofSnapshot)
                {
                    var emptySnap = default(NativeInputSixDofSnapshot);
                    lastPointerRayState = pointerRayRouter.Step(ref emptySnap, triggerValue, dt, vrActiveAndFocused);
                }
                else if (hasLastCalibratedSixDofSnapshot)
                {
                    lastPointerRayState = pointerRayRouter.Step(ref lastCalibratedSixDofSnapshot, triggerValue, dt, true);
                }
                else
                {
                    lastPointerRayState = pointerRayRouter.Step(ref lastSixDofSnapshot, triggerValue, dt, true);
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

        private bool TryRestoreWeaponMountSafely(bool clearTarget)
        {
            if (weaponMountController == null)
            {
                if (clearTarget) weaponMountTarget = null;
                return true;
            }
            bool restored;
            try
            {
                restored = weaponMountController.Restore();
            }
            catch (Exception)
            {
                restored = false;
            }
            if (!weaponMountController.IsMutated)
            {
                if (clearTarget) weaponMountTarget = null;
                return true;
            }
            return restored;
        }

        // Retryable shutdown returning true only when native bridge reset, haptics stop,
        // and any mutated weapon-mount baseline restoration have all succeeded (or target destroyed).
        public bool TryShutdown(string reason)
        {
            bool hapticsOk = true;
            try
            {
                Shutdown(reason);
            }
            catch (Exception)
            {
                hapticsOk = false;
            }
            return hapticsOk && !WeaponMountRestorePending;
        }

        private void ApplyHeightCalibrationToSnapshot()
        {
            if (heightCalibrator == null || !heightCalibrator.Enabled || !hasLastSixDofSnapshot)
            {
                hasLastCalibratedSixDofSnapshot = false;
                return;
            }
            lastCalibratedSixDofSnapshot.TimestampNs = lastSixDofSnapshot.TimestampNs;
            bool hmdOk;
            if (lastSixDofSnapshot.Hmd.PoseValid)
            {
                hmdOk = heightCalibrator.ApplyToPose(ref lastSixDofSnapshot.Hmd, out lastCalibratedSixDofSnapshot.Hmd);
            }
            else
            {
                hmdOk = false;
                lastCalibratedSixDofSnapshot.Hmd = default(NativeInputHandPose);
            }

            bool leftOk;
            if (lastSixDofSnapshot.LeftHand.PoseValid)
            {
                leftOk = heightCalibrator.ApplyToPose(ref lastSixDofSnapshot.LeftHand, out lastCalibratedSixDofSnapshot.LeftHand);
            }
            else
            {
                leftOk = false;
                lastCalibratedSixDofSnapshot.LeftHand = default(NativeInputHandPose);
            }

            bool rightOk;
            if (lastSixDofSnapshot.RightHand.PoseValid)
            {
                rightOk = heightCalibrator.ApplyToPose(ref lastSixDofSnapshot.RightHand, out lastCalibratedSixDofSnapshot.RightHand);
            }
            else
            {
                rightOk = false;
                lastCalibratedSixDofSnapshot.RightHand = default(NativeInputHandPose);
            }

            lastCalibratedSixDofSnapshot.Valid = hmdOk || leftOk || rightOk;
            hasLastCalibratedSixDofSnapshot = true;
        }

        private void ResetPointerRayPreservingTerminalRelease()
        {
            bool hadPendingRelease = lastPointerRayState.JustReleased;
            NativeInputMountHand priorHand = lastPointerRayState.Hand;
            NativeInputPointerRayState resetState = pointerRayRouter != null
                ? pointerRayRouter.Reset()
                : default(NativeInputPointerRayState);
            if (!resetState.JustReleased && hadPendingRelease)
            {
                resetState.Hand = priorHand;
                resetState.JustReleased = true;
            }
            lastPointerRayState = resetState;
        }

        public void Shutdown(string reason)
        {
            if (Motion != null) Motion.Suspend();
            if (hasLastSixDofSnapshot)
            {
                lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
                hasLastSixDofSnapshot = false;
            }
            if (hasLastCalibratedSixDofSnapshot)
            {
                lastCalibratedSixDofSnapshot = default(NativeInputSixDofSnapshot);
                hasLastCalibratedSixDofSnapshot = false;
            }
            lastComfortOutput = default(NativeInputComfortOutput);
            if (!config.Enabled)
            {
                active = false;
                if (heightCalibrator != null) heightCalibrator.Reset();
                if (comfortController != null) comfortController.Reset();
                ResetPointerRayPreservingTerminalRelease();
                TryRestoreWeaponMountSafely(true);
                if (hapticsRouter != null) hapticsRouter.Stop();
                return;
            }
            if (!active && shutdownLogged)
            {
                // Retry weapon-mount restore and haptics Stop() even after native shutdown
                // was already logged in case a prior restore/stop failed transiently.
                TryRestoreWeaponMountSafely(true);
                if (hapticsRouter != null) hapticsRouter.Stop();
                return;
            }

            bool hadActiveSession = active;
            active = false;
            if (heightCalibrator != null) heightCalibrator.Reset();
            if (comfortController != null) comfortController.Reset();
            ResetPointerRayPreservingTerminalRelease();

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

            // Restore weapon mount and stop haptics AFTER native bridge.Reset() so a
            // transient restore/stop failure never leaves native input routing enabled.
            TryRestoreWeaponMountSafely(true);
            if (hapticsRouter != null)
            {
                hapticsRouter.Stop();
            }
        }

        public void Dispose()
        {
            Shutdown("dispose");
            if (weaponMountController != null)
            {
                weaponMountController.Dispose();
                if (!weaponMountController.IsMutated)
                {
                    weaponMountTarget = null;
                }
            }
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
