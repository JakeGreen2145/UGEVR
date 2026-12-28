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

        internal NativeInputSessionOptions(Func<string, string> read, MotionSettings motion = null)
        {
            Haptics = motion?.Haptics == true || RuntimeSettings.OptIn(NativeInputHapticsRouter.OptInEnvironmentKey, read);
            Poses = motion?.Controls == true || RuntimeSettings.OptIn(NativeInputSixDofPoseProvider.OptInEnvironmentKey, read);
            Profiles = motion?.Controls == true || RuntimeSettings.OptIn(NativeInputControllerBindingsProfile.OptInEnvironmentKey, read);
            Comfort = (motion != null && motion.Turn != "off") || RuntimeSettings.OptIn(NativeInputLocomotionComfortController.OptInEnvironmentKey, read);
            Pointer = RuntimeSettings.OptIn(NativeInputPointerRayRouter.OptInEnvironmentKey, read);
            WeaponMount = (motion != null && motion.Aim != "off") || RuntimeSettings.OptIn(NativeInputWeaponMountController.OptInEnvironmentKey, read);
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
        private NativeInputSixDofFlags frameOwnership, lastSixDofFlags;
        private NativeInputSixDofSnapshot lastSixDofSnapshot;
        private NativeInputSixDofSnapshot lastCalibratedSixDofSnapshot;
        private NativeInputComfortOutput lastComfortOutput;
        private NativeInputPointerRayState lastPointerRayState;
        private bool hasLastSixDofSnapshot;
        private bool hasLastCalibratedSixDofSnapshot;
        private bool sixDofInitialized;
        private enum State { New, Active, Stopped, Faulted }
        private State state;
        private bool hapticsQuiesced;
        private bool sixDofQuiesced;
        private bool weaponMountQuiesced;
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
            logInfo = infoLogger;
            logWarning = warningLogger;
            activeProfile = routingConfig.Profile;
            sentNeutralAfterPause = true;
        }

        internal MotionInput Motion { get; set; }
        internal bool OwnedGamepadFeedback { get; set; }

        internal bool Pulse(bool right, float level, float seconds, float hz)
        {
            if (!Active || !HapticsEnabled || sentNeutralAfterPause ||
                (lastSixDofFlags & NativeInputSixDofFlags.UiPointerActive) != 0 ||
                (right ? pairBuffer.Right : pairBuffer.Left).Connected == 0) return false;
            try { return hapticsRouter.Pulse(right, level, seconds, hz); }
            catch (Exception ex) { QuiesceHaptics(ex); return false; }
        }

        private void QuiesceHaptics(Exception error)
        {
            hapticsQuiesced = true;
            TryStopHapticsSafely();
            EmitWarning("NATIVE_INPUT_HAPTICS_QUIESCED reason=sink_exception error=" + error.GetType().Name);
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
        public bool Active => state == State.Active;
        public bool Faulted => state == State.Faulted;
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
                NativeInputWeaponMountDiagnostics value = default;
                weaponMountController?.ReadDiagnostics(out value);
                return value;
            }
        }
        public NativeInputSeatedStandingHeightCalibrator HeightCalibrator { get { return heightCalibrator; } }
        public bool HeightCalibrationEnabled { get { return heightCalibrator != null && heightCalibrator.Enabled; } }
        private ref NativeInputSixDofSnapshot EffectivePoses =>
            ref (hasLastCalibratedSixDofSnapshot ? ref lastCalibratedSixDofSnapshot : ref lastSixDofSnapshot);
        public NativeInputSixDofSnapshot LastCalibratedSixDofSnapshot => EffectivePoses;
        public NativeInputRigCalibrationOffset HeightCalibrationOffset
        {
            get
            {
                NativeInputRigCalibrationOffset value = default;
                heightCalibrator?.ReadOffset(out value);
                return value;
            }
        }
        public NativeInputHeightCalibratorDiagnostics HeightCalibratorDiagnostics
        {
            get
            {
                NativeInputHeightCalibratorDiagnostics value = default;
                heightCalibrator?.ReadDiagnostics(out value);
                return value;
            }
        }
        public NativeInputLocomotionComfortController ComfortController { get { return comfortController; } }
        public bool ComfortEnabled { get { return comfortController != null && comfortController.Enabled; } }
        public NativeInputComfortOutput LastComfortOutput { get { return lastComfortOutput; } }
        public NativeInputComfortDiagnostics ComfortDiagnostics
        {
            get
            {
                NativeInputComfortDiagnostics value = default;
                comfortController?.ReadDiagnostics(out value);
                return value;
            }
        }
        public NativeInputPointerRayRouter PointerRayRouter { get { return pointerRayRouter; } }
        public bool PointerRayEnabled { get { return pointerRayRouter != null && pointerRayRouter.Enabled; } }
        public NativeInputPointerRayState LastPointerRayState { get { return lastPointerRayState; } }
        public NativeInputPointerDiagnostics PointerRayDiagnostics => pointerRayRouter?.ReadDiagnostics() ?? default;

        internal static bool Require(bool available, string feature, string route, string reason, Action<string> warn)
        {
            if (!available) warn?.Invoke("NATIVE_INPUT_" + feature + "_DISABLED route=" + (route ?? "unknown") + " reason=" + reason);
            return available;
        }

        internal static bool CanAttach(NativeInputRuntimeHost host, string feature, string route, Action<string> warn,
            bool needsPoses = true)
        {
            if (!Require(host?.Active == true, feature, route, "host_inactive", warn)) return false;
            return !needsPoses || Require(host.SixDofEnabled, feature, route,
                "missing_sixdof_provider prerequisite=UGEVR_NATIVE_INPUT_SIXDOF=1", warn);
        }

        // An active session can acquire each optional controller only once.
        private bool TryAttach<T>(ref T slot, T candidate, bool enabled) where T : class
        {
            if (!Active || !enabled || slot != null) return false;
            slot = candidate;
            return true;
        }

        public bool AttachHeightCalibrator(NativeInputSeatedStandingHeightCalibrator calibrator)
        {
            if (!TryAttach(ref heightCalibrator, calibrator, calibrator?.Enabled == true)) return false;
            if (hasLastSixDofSnapshot)
            {
                ApplyHeightCalibrationToSnapshot();
            }
            return true;
        }

        public bool TryRecenterPlayspace() => Recalibrate(true);
        public bool TryRecalibrateHeight() => Recalibrate(false);

        private bool Recalibrate(bool recenter)
        {
            if (!Active || !HeightCalibrationEnabled || !hasLastSixDofSnapshot) return false;
            bool changed = recenter
                ? heightCalibrator.RecenterYawAndPosition(ref lastSixDofSnapshot.Hmd)
                : heightCalibrator.RecalibrateHeight(ref lastSixDofSnapshot.Hmd);
            if (changed) ApplyHeightCalibrationToSnapshot();
            return changed;
        }

        public bool SetStandingMode(bool standing)
        {
            if (!Active || !HeightCalibrationEnabled) return false;
            var mode = standing ? NativeInputPlayspaceMode.Standing : NativeInputPlayspaceMode.Seated;
            if (!heightCalibrator.SetMode(mode)) return false;
            if (hasLastSixDofSnapshot) ApplyHeightCalibrationToSnapshot();
            return true;
        }

        public bool AttachComfortController(NativeInputLocomotionComfortController controller)
        {
            if (!TryAttach(ref comfortController, controller, controller?.Enabled == true)) return false;
            lastComfortOutput = default(NativeInputComfortOutput);
            return true;
        }

        public bool AttachPointerRayRouter(NativeInputPointerRayRouter router)
        {
            if (!TryAttach(ref pointerRayRouter, router, router?.Enabled == true)) return false;
            lastPointerRayState = default(NativeInputPointerRayState);
            return true;
        }

        public bool StepComfort(float moveX, float moveY, float turnX, float deltaSeconds)
        {
            if (!Active || !ComfortEnabled || comfortAwaitingCenter ||
                (lastSixDofFlags & NativeInputSixDofFlags.UiPointerActive) != 0)
            {
                return false;
            }
            return comfortController.Step(deltaSeconds, true, moveX, moveY, turnX, out lastComfortOutput);
        }

        public bool AttachWeaponMountController(NativeInputWeaponMountController controller)
        {
            if (!TryAttach(ref weaponMountController, controller, controller?.Enabled == true)) return false;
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
            if (!TryAttach(ref sixDofProvider, provider, provider?.Enabled == true)) return false;
            sixDofQuiesced = false;
            lastSixDofSnapshot = default(NativeInputSixDofSnapshot);
            return true;
        }
        public NativeInputSixDofSnapshot LastSixDofSnapshot { get { return lastSixDofSnapshot; } }
        public NativeInputSixDofDiagnostics SixDofDiagnostics
        {
            get
            {
                NativeInputSixDofDiagnostics value = default;
                sixDofProvider?.ReadDiagnostics(out value);
                return value;
            }
        }

        // Late-binds an opt-in haptics router after runtime init (e.g. after OpenVR.Init()
        // succeeds following Awake()). Never replaces an already-attached router.
        public bool AttachHapticsRouter(NativeInputHapticsRouter router)
        {
            if (!TryAttach(ref hapticsRouter, router, router?.Enabled == true)) return false;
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
            if (state != State.New) return Active;
            state = State.Stopped;
            if (!config.Enabled) return false;
            if (bridge == null || !bridge.Available)
            {
                state = State.Faulted;
                EmitWarning("NATIVE_INPUT_DISABLED reason=bridge_unavailable profile=" + config.Profile +
                    " status=" + (bridge != null ? bridge.LastStatus : -5));
                return false;
            }

            if (!bridge.SetRoutingProfile(config.Profile))
            {
                state = State.Faulted;
                int status = bridge.LastStatus;
                bridge.Reset();
                EmitWarning("NATIVE_INPUT_DISABLED reason=set_profile_failed profile=" + config.Profile +
                    " status=" + status);
                return false;
            }

            state = State.Active;
            sentNeutralAfterPause = true;
            sixDofInitialized = false;
            EmitInfo("NATIVE_INPUT_ENABLED profile=" + config.Profile + " available=True");
            return true;
        }

        // A profile switch between ticks must preserve the caller's menu/hand
        // ownership as well as the current controller preset.
        private NativeInputSixDofFlags EffectiveOwnership =>
            frameOwnership | (hapticsRouter?.EffectiveSixDofFlags ?? NativeInputSixDofFlags.None);

        public bool ApplyProfileSwitch(NativeInputRoutingProfile profile)
        {
            if (!Active) return false;
            bool disable = profile == NativeInputRoutingProfile.Disabled;
            if (!disable) Motion?.Suspend();
            var ownership = disable ? NativeInputSixDofFlags.None : EffectiveOwnership;
            if (!bridge.TrySetProfile(profile, ownership))
            {
                HandleNativeFault("profile_switch_failed");
                return false;
            }
            activeProfile = profile;
            lastSixDofFlags = ownership;
            sixDofInitialized = true;
            if (disable)
            {
                hapticsRouter?.ClearOwnership();
                Shutdown("profile_disabled");
            }
            return true;
        }

        private void ClearPoses()
        {
            lastSixDofSnapshot = default;
            lastCalibratedSixDofSnapshot = default;
            hasLastSixDofSnapshot = hasLastCalibratedSixDofSnapshot = false;
        }

        private void SamplePoses(bool focused)
        {
            if (sixDofProvider == null || !sixDofProvider.Enabled) return;
            if (!focused || sixDofQuiesced)
            {
                if (hasLastSixDofSnapshot) ClearPoses();
                return;
            }
            try
            {
                if (!sixDofProvider.Sample(out lastSixDofSnapshot) || !Active)
                {
                    ClearPoses();
                    return;
                }
                hasLastSixDofSnapshot = true;
                ApplyHeightCalibrationToSnapshot();
            }
            catch (Exception ex)
            {
                sixDofQuiesced = true;
                ClearPoses();
                EmitWarning("NATIVE_INPUT_SIXDOF_QUIESCED reason=source_exception error=" + ex.GetType().Name);
            }
        }

        private void DispatchFeedback(bool gameplay)
        {
            if (hapticsRouter == null || !hapticsRouter.Enabled) return;
            if (hapticsQuiesced) { TryStopHapticsSafely(); return; }
            try
            {
                if (!gameplay || sentNeutralAfterPause) hapticsRouter.Stop();
                else if (!OwnedGamepadFeedback)
                    hapticsRouter.PollAndDispatch(bridge, true, pairBuffer.Left.Connected != 0, pairBuffer.Right.Connected != 0);
            }
            catch (Exception ex) { QuiesceHaptics(ex); }
        }

        private bool SampleControllers(bool focused)
        {
            // A source can fill just one hand or fail after a partial write.
            var sample = new NativeInputControllerPair { TimestampNs = pairBuffer.TimestampNs };
            pairBuffer = default;
            try
            {
                if (!focused || source == null || !source.TrySampleControllers(ref sample) || !Active) return false;
                return pairBuffer.Publish(sample.TimestampNs, sample.Left, sample.Right);
            }
            catch (Exception error)
            {
                if (Active) HandleNativeFault("controller_source_exception error=" + error.GetType().Name);
                return false;
            }
        }

        // Hot path: must remain zero-allocation when active and healthy.
        public bool Tick(float deltaSeconds, bool vrActiveAndFocused, NativeInputSixDofFlags sixDofFlags)
        {
            if (!Active) return false;

            float dt = SanitizeDeltaSeconds(deltaSeconds);
            frameOwnership = sixDofFlags;
            var effectiveSixDof = EffectiveOwnership;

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

            // A controller source may stage poses using the same role check
            // and timestamp. Consume them only after the controller poll.
            bool sampled = SampleControllers(vrActiveAndFocused);
            if (!Active) return false;
            SamplePoses(vrActiveAndFocused);
            if (!Active) return false;
            bool gameplay = vrActiveAndFocused && (effectiveSixDof & NativeInputSixDofFlags.UiPointerActive) == 0;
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
            bool deliver = sampled && (Motion == null || gameplay);
            if (deliver || !sentNeutralAfterPause)
            {
                if (!deliver) routed = default;
                if (!bridge.UpdateVrControllers(ref routed, dt))
                {
                    HandleNativeFault(deliver ? "update_controllers_failed" : "neutral_release_failed");
                    return false;
                }
                sentNeutralAfterPause = !deliver;
            }

            if (!bridge.BeginUnityFrame(dt))
            {
                HandleNativeFault("begin_unity_frame_failed");
                return false;
            }

            DispatchFeedback(gameplay);

            if (weaponMountController != null && weaponMountController.Enabled)
            {
                if (!Active || !gameplay || sixDofQuiesced || weaponMountQuiesced || !hasLastSixDofSnapshot)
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
                        weaponMountController.Apply(weaponMountTarget, ref EffectivePoses);
                    }
                    catch (Exception ex)
                    {
                        weaponMountQuiesced = true;
                        EmitWarning("NATIVE_INPUT_WEAPON_MOUNT_QUIESCED reason=apply_exception error=" + ex.GetType().Name);
                        TryRestoreWeaponMountSafely(false);
                    }
                }
            }

            if (Active && ComfortEnabled)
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

            if (Active && PointerRayEnabled)
            {
                float triggerValue = pointerRayRouter.Config.Hand == NativeInputMountHand.Left
                    ? pairBuffer.Left.Trigger : pairBuffer.Right.Trigger;

                if (!vrActiveAndFocused || sixDofQuiesced || !hasLastSixDofSnapshot)
                {
                    var emptySnap = default(NativeInputSixDofSnapshot);
                    lastPointerRayState = pointerRayRouter.Step(ref emptySnap, triggerValue, dt, vrActiveAndFocused);
                }
                else lastPointerRayState = pointerRayRouter.Step(ref EffectivePoses, triggerValue, dt, true);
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

        public bool TryShutdown(string reason)
        {
            try { Shutdown(reason); }
            catch (Exception) { return false; }
            return !WeaponMountRestorePending;
        }

        internal static bool TryRelease(ref NativeInputRuntimeHost host,
            ref NativeInputPointerRayState terminal, string reason, Action<string> warn)
        {
            if (host == null) return true;
            bool done = host.TryShutdown(reason);
            if (host.PointerRayEnabled && (host.lastPointerRayState.JustReleased || !terminal.JustReleased))
                terminal = host.lastPointerRayState;
            if (done) host = null;
            else warn?.Invoke("NATIVE_INPUT_HAPTICS_STOP_RETRY_PENDING reason=" + (reason ?? "unspecified") +
                " weaponMountRestorePending=" + host.WeaponMountRestorePending);
            return done;
        }

        private void ApplyHeightCalibrationToSnapshot()
        {
            if (heightCalibrator == null || !heightCalibrator.Enabled || !hasLastSixDofSnapshot)
            {
                hasLastCalibratedSixDofSnapshot = false;
                return;
            }
            lastCalibratedSixDofSnapshot.TimestampNs = lastSixDofSnapshot.TimestampNs;
            // Each pose must be refreshed even when another pose was valid.
            bool hmd = Calibrate(ref lastSixDofSnapshot.Hmd, out lastCalibratedSixDofSnapshot.Hmd);
            bool left = Calibrate(ref lastSixDofSnapshot.LeftHand, out lastCalibratedSixDofSnapshot.LeftHand);
            bool right = Calibrate(ref lastSixDofSnapshot.RightHand, out lastCalibratedSixDofSnapshot.RightHand);
            lastCalibratedSixDofSnapshot.Valid = hmd || left || right;
            hasLastCalibratedSixDofSnapshot = true;
        }

        private bool Calibrate(ref NativeInputHandPose pose, out NativeInputHandPose calibrated)
        {
            if (pose.PoseValid) return heightCalibrator.ApplyToPose(ref pose, out calibrated);
            calibrated = default;
            return false;
        }

        private void ResetControllerState()
        {
            ClearPoses();
            pairBuffer = default;
            sentNeutralAfterPause = true;
            lastComfortOutput = default;
            heightCalibrator?.Reset();
            comfortController?.Reset();
            ResetPointerRayPreservingTerminalRelease();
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

        public void Shutdown(string reason) => Shutdown(reason, State.Stopped);

        private void Shutdown(string reason, State terminal)
        {
            // Only the current owner may reset the shared coordinator. A late
            // retry can run after a replacement has already claimed it.
            if (Active)
            {
                state = terminal;
                Motion?.Suspend();
                ResetControllerState();
                int status = bridge.LastStatus;
                NativeInputDiagnostics diagnostics;
                try { bridge.TryReadDiagnostics(out diagnostics); }
                finally { bridge.Reset(); }
                if (!Faulted || status == 0) status = bridge.LastStatus;
                EmitInfo("NATIVE_INPUT_SHUTDOWN reason=" + (reason ?? "unspecified") +
                    " profile=" + activeProfile + " ticks=" + tickCount +
                    " pendingRaw=" + diagnostics.PendingRawInputEvents + " lastStatus=" + status);
            }
            else if (state == State.New) state = State.Stopped;

            // Retry only device cleanup after native routing is disabled.
            TryRestoreWeaponMountSafely(true);
            hapticsRouter?.Stop();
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

        private void HandleNativeFault(string reason) => Shutdown(reason, State.Faulted);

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
