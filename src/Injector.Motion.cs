using System;
using Ugevr;
using Ugevr.Roomscale;
using UnityEngine;

public partial class Injector
{
    RuntimeAutoDetect.Motion motionModes;
    // Routes without a motion binding (including V5) stay dormant.
    MotionSettings motion = new RuntimeAutoDetect.Motion(new MotionSettings((key, fallback) => fallback)).Resolve(false);
    readonly MotionView motionView = new MotionView();
    Camera motionCamera;
#if UGEVR_UNITY52
    Scene motionScene;
#elif UGEVR_LEGACY_UNITY
    UnityEngine.SceneManagement.Scene motionScene;
#else
    int motionScene;
#endif
    long motionSelection;
    ulong motionGeneration;
    int motionFrame = -1, turnFrame = -1;
    double motionTime;
    Position motionCenter;
    Orientation motionRotation;
    double motionScale;
    bool blockWorld, motionFault;
#if !UGEVR_NO_PHYSICS
    bool rebaseMotion;
#endif
    bool hasMotionAim;
    RigidPose motionAim;
    RigidPose mountedPose;
    readonly AutoHeldObjectDiscovery heldObjects = new AutoHeldObjectDiscovery();
    Transform motionTarget;
    bool motionMenu;
    int reservedFrame = -1;

    void TransformOwnedAxes(bool reserved, ref double moveX, ref double moveY, ref double lookX)
    {
        if (reserved)
        {
            reservedFrame = Time.frameCount;
            SuspendMotion();
        }
        var input = nativeInputHost == null ? null : nativeInputHost.Motion;
        if (!MotionFocused || input == null || !input.Admitted || Time.frameCount - motionFrame > 1)
        {
            if (motion.Movement != "off") moveX = moveY = 0;
            if (motion.Turn != "off") lookX = 0;
            return;
        }
        input.TransformAxes(ref moveX, ref moveY, ref lookX);
    }

    PublicOwnedGamepad.Feedback feedback;
    PublicOwnedGamepad feedbackOwner;

    sealed class OwnedOutput : IOwnedFeedbackOutput
    {
        readonly Injector injector;
        readonly NativeInputRuntimeHost host;

        internal OwnedOutput(Injector injector, NativeInputRuntimeHost host)
        {
            this.injector = injector;
            this.host = host;
        }

        public bool Pulse(FeedbackHand hand, float intensity, int hz, int milliseconds)
        {
            bool right = hand == FeedbackHand.Right;
            var role = right ? Valve.VR.ETrackedControllerRole.RightHand : Valve.VR.ETrackedControllerRole.LeftHand;
            return injector.nativeInputHost == host && injector.openVrInputSource != null && injector.MotionFocused &&
                injector.system.GetTrackedDeviceIndexForControllerRole(role) == (right ? injector.openVrInputSource.RightIndex : injector.openVrInputSource.LeftIndex) &&
                host.Pulse(right, intensity, milliseconds * .001f, hz);
        }

        public bool Stop(FeedbackHand hand)
        {
            return host.HapticsRouter.StopHand(hand == FeedbackHand.Right);
        }
    }

    void CloseFeedback()
    {
        if (feedback != null) feedback.Dispose();
        feedback = null;
        feedbackOwner = null;
    }

    void TickOwnedFeedback()
    {
        var host = nativeInputHost;
        if (!motion.Haptics || openVrInputSource == null || host == null || !host.HapticsEnabled || !host.OwnedGamepadFeedback ||
            !host.Motion.Admitted) { CloseFeedback(); return; }
        uint motionLeft = openVrInputSource.LeftIndex, motionRight = openVrInputSource.RightIndex;
        var owner = gamepadBinding.Dual == null ? null : gamepadBinding.Dual.FeedbackOwner(motionLeft, motionRight);
        if (owner != feedbackOwner) CloseFeedback();
        if (owner == null) return;
        var context = new GamepadFeedbackContext {
            DeviceId = owner.FeedbackDeviceId, Session = generation,
            Source = ((ulong)motionLeft << 32) | motionRight,
            Enabled = host.Active, Focused = MotionFocused, InMenu = panelReader != null
        };
        if (feedback == null && context.DeviceId > 0)
        {
            feedbackOwner = owner;
            feedback = owner.ObserveFeedback(context, new OwnedOutput(this, host));
        }
        else if (feedback != null) feedback.Tick(context);
    }

    void BindMotionSettings()
    {
        motionModes = new RuntimeAutoDetect.Motion(new MotionSettings((key, fallback) =>
            session?.StartupValue(MotionSettings.Prefix + key) ??
            Config.Bind("Motion", key, fallback, "Restart required. See docs/motion-controls.md.").Value));
        motion = motionModes.Resolve(!motionModes.Automatic);
#if UGEVR_NO_PHYSICS
        if (motion.Roomscale || (motion.Movement != "off" && motion.MoveSpeed > 0))
            Logger.LogWarning("Roomscale and direct stick movement require UnityEngine.PhysicsModule.");
#endif
    }

    bool MotionFocused
    {
        get { return !motionFault && !motionMenu && reservedFrame != Time.frameCount && Application.isFocused && isActiveAndEnabled &&
            !quitting && panelReader == null && localMenus == 0 && !bindingRevoked &&
            (openXRRequested ? OwnsOpenXR() : active && runtimeReady && !draining &&
                !tracking.Recovering && !tracking.Paused && system != null && system.IsInputAvailable()); }
    }

    // Cooperative adapters call on the Unity thread at menu entry and exit.
    public void SetMotionMenuOpen(bool open)
    {
        motionMenu = open;
        if (open) SuspendMotion();
    }

    public bool TryReadMotionAim(out RigidPose world)
    {
        world = default(RigidPose);
        if (!hasMotionAim || !MotionFocused || Time.frameCount - motionFrame > 1 || InputClock() - motionTime > .1 || !motionCamera) return false;
        world = motionAim;
        return true;
    }

    partial void SuspendMotionFromPanel() { SuspendMotion(); }

    void SuspendMotion()
    {
        CloseFeedback();
        heldObjects.Release();
        motionTarget = null;
#if !UGEVR_NO_PHYSICS
        ClearWorldInteraction();
        rebaseMotion = true;
#endif
        hasMotionAim = blockWorld = false;
        if (HasActiveInput)
        {
            if (motion.Aim != "off") nativeInputHost.SetWeaponMountTarget(null);
            nativeInputHost.Tick(0, false, NativeInputSixDofFlags.None);
        }
    }

    void ReleaseMotion()
    {
        SuspendMotion();
#if !UGEVR_NO_PHYSICS
        ReleaseMotionMarkers();
#endif
        motionView.Recenter();
        motionCamera = null;
        motionTarget = null;
        motionFrame = -1;
        ReleaseMotor();
    }

    NativeInputLocomotionComfortConfig MotionComfort()
    {
        var mode = motion.Turn == "smooth" ? NativeInputTurnMode.Smooth : NativeInputTurnMode.Snap;
        var cfg = NativeInputControllerProfileWiring.ResolveComfortConfig(
            ref controllerProfileState, controllerProfileCatalog, mode);
        if (motion.Turn != "off")
        {
            cfg.SnapAngleDegrees = motion.SnapDegrees;
            cfg.SmoothTurnDegreesPerSecond = motion.SmoothDegreesPerSecond;
        }
        return cfg;
    }

    bool BeginMotion(Camera camera, long selection, ulong epoch, TrackingOrigin calibration, double scale)
    {
        if (motionFrame == Time.frameCount) return false;
        double now = InputClock();
        bool stale = now - motionTime > .1;
        motionTime = now;
        motionFrame = Time.frameCount;
        var center = calibration.Center;
        var rotation = calibration.Rotation;
#if UGEVR_UNITY52
        var scene = SceneManager.GetActiveScene();
#elif UGEVR_LEGACY_UNITY
        // The handle accessor is internal, but the Scene operators compare it.
        var scene = camera.gameObject.scene;
#else
        int scene = camera.gameObject.scene.handle;
#endif
        bool newOwner = motionCamera != camera || selection != motionSelection || epoch != motionGeneration || motionScene != scene;
        bool recentered = motionCenter.X != center.X || motionCenter.Z != center.Z;
        bool rotated = motionRotation.X != rotation.X || motionRotation.Y != rotation.Y ||
            motionRotation.Z != rotation.Z || motionRotation.W != rotation.W;
        if (stale || newOwner || recentered || rotated || scale != motionScale || motionCenter.Y != center.Y)
        {
            SuspendMotion();
            if (newOwner || recentered) ReleaseMotor();
            // Retain the controller's consumed metres through height, scale and
            // yaw-only changes. The SDK reprojects them on its next baseline.
            if (newOwner || recentered || rotated || scale != motionScale) motionView.Recenter();
#if !UGEVR_NO_PHYSICS
            if (scale != motionScale && contact != null)
            {
                contact.Dispose();
                contact = new HeadContact(room, motion.BlockingLayers, (float)(scale * .08), (float)(scale * .16));
            }
#endif
            motionCamera = camera;
            motionScene = scene;
            motionSelection = selection;
            motionGeneration = epoch;
            motionScale = scale;
            motionCenter = calibration.Center;
            motionRotation = calibration.Rotation;
            if (newOwner) motionTarget = null;
        }
        hasMotionAim = blockWorld = false;
        if (!MotionFocused)
        {
            SuspendMotion();
            return false;
        }
        if (nativeInputHost != null && nativeInputHost.Motion != null)
            nativeInputHost.Motion.TrackingToBody = motionView.Yaw * calibration.Rotation.Inverse();
        return true;
    }

    void PrepareOpenVrMotion(Camera camera, long selection, RigidPose head)
    {
        if (!motion.Enabled || motionFault) return;
        try
        {
            if (poses[0].eTrackingResult != Valve.VR.ETrackingResult.Running_OK)
            {
                SuspendMotion();
                return;
            }
            if (!BeginMotion(camera, selection, generation, origin, unitsPerMeter)) return;
            if (motion.Controls)
            {
                TickNativeInputHost();
                TickOwnedFeedback();
            }
            StepMotor(camera, head, origin, unitsPerMeter);
        }
        catch (Exception e) { RetireMotion(e); }
    }

    void RetireMotion(Exception error)
    {
        motionFault = true;
        ReleaseMotion();
        Logger.LogWarning("Motion disabled for this session. " + error.Message);
    }

    RigidPose ComposeMotion(Camera camera, RigidPose anchor, RigidPose head, TrackingOrigin calibration,
        double scale, bool tilt)
    {
        if (!motion.Enabled || motionFault || motionCamera != camera) return anchor;
        try
        {
            bool current = MotionFocused && motionFrame == Time.frameCount;
            var host = nativeInputHost;
            var input = host != null && host.Active ? host.Motion : null;
            float turn = current && turnFrame != motionFrame && input != null && input.Admitted && motion.Turn != "off"
                ? host.LastComfortOutput.YawDeltaDegrees : 0;
            if (current) turnFrame = motionFrame;
            var result = motionView.Turn(anchor, head, calibration, scale, tilt, turn);
            if (current && input != null && input.Admitted && motion.Aim != "off")
            {
                hasMotionAim = input.Aim(host.LastSixDofSnapshot, result, calibration, scale, tilt, out motionAim);
                bool automatic = hasMotionAim && host.WeaponMountEnabled &&
                    AutoHeldObjectDiscovery.Allowed(motion, WeaponMountTarget, editorBrowser != null || sessionAttachment?.Current != null);
                var candidate = heldObjects.Select(camera, automatic, (float)scale, motionTime);
                mountedPose = candidate ? heldObjects.Follow(motionAim, motionTime) : motionAim;
                if (motion.AimTarget == "adapter") motionTarget = candidate ? candidate : WeaponMountTarget;
                else if (hasMotionAim && motionTarget == null) motionTarget = camera.transform.Find(motion.AimTarget);
                if (hasMotionAim && motionTarget && motionTarget != camera.transform && motionTarget.IsChildOf(camera.transform))
                    host.ApplyWorldAim(motionTarget, mountedPose);
                else host.SetWeaponMountTarget(null);
            }
            else heldObjects.Release();
#if !UGEVR_NO_PHYSICS
            if (current && hasMotionAim && input != null && editorBrowser == null && worldPhysicsAvailable &&
                (motion.VisibleSurfaceSnapping || motion.HandBumpInteraction))
                UpdateWorldInteraction(camera, host, result, calibration, (float)scale, tilt);
            else ClearWorldInteraction();
            if (current && contact != null)
            {
                var center = TrackingMath.ComposeEye(result, head, MotionView.Center, calibration, scale, tilt);
                blockWorld = contact.Sample((uint)motionFrame, camera.gameObject.scene, Vector(center.Position)).Status
                    == HeadContactStatus.Contact;
            }
#endif
            return result;
        }
        catch (Exception e) { RetireMotion(e); return anchor; }
    }

    // OpenVR temporarily moves the source camera for each eye. Keep a child
    // weapon at one world pose through both borrows and camera restoration.
    void ReapplyMotionTarget(Camera camera)
    {
        if (!hasMotionAim || !motionTarget || !camera || nativeInputHost == null) return;
        try
        {
            if (motionTarget != camera.transform && motionTarget.IsChildOf(camera.transform) && MotionFocused)
                nativeInputHost.ApplyWorldAim(motionTarget, mountedPose);
        }
        catch (Exception error) { RetireMotion(error); }
    }

    internal void ProtectWorld(RenderTexture eye)
    {
        if (!blockWorld) return;
        var previous = RenderTexture.active;
        try { RenderTexture.active = eye; GL.Clear(false, true, Color.black); }
        finally { RenderTexture.active = previous; }
    }

#if !UGEVR_NO_PHYSICS
    CharacterController motor;
    CharacterControllerRoomscale room;
    HeadContact contact;
    Vector3 lastBody;
    Position lastHead;
    bool motorStepping, releaseAfterStep;

    void ReleaseMotor()
    {
        if (motorStepping) { releaseAfterStep = true; return; }
        if (room != null) room.Dispose();
        room = null;
        contact = null;
        motor = null;
    }

    void StepMotor(Camera camera, RigidPose head, TrackingOrigin calibration, double scale)
    {
        if (!motion.Roomscale && (motion.MoveSpeed == 0 || motion.Movement == "off")) return;
        // Never select an arbitrary controller from a scene or a sibling player.
        var owner = camera.GetComponentInParent<CharacterController>();
        if (!owner || !owner.enabled || !owner.gameObject.activeInHierarchy)
        {
            rebaseMotion = true;
            return;
        }
        if (owner != motor)
        {
            ReleaseMotor();
            motor = owner;
            motionView.Recenter();
            rebaseMotion = true;
            if (motion.Roomscale)
            {
                room = new CharacterControllerRoomscale(owner);
                if (motion.BlockingLayers != 0)
                    contact = new HeadContact(room, motion.BlockingLayers, (float)(scale * .08), (float)(scale * .16));
            }
        }
        var body = TrackingMath.Upright(Rotation(camera.transform.rotation));
        var delta = head.Position - lastHead;
        // Platform travel is never fed back as head movement. Baseline again
        // across large tracking discontinuities and game-driven relocations.
        bool jump = (owner.transform.position - lastBody).sqrMagnitude > scale * scale ||
            delta.X * delta.X + delta.Z * delta.Z > .25;
        var transition = rebaseMotion || jump ? Transition.Rebase : Transition.None;
        rebaseMotion = false;
        lastHead = head.Position;
        motorStepping = true;
        try
        {
            var input = nativeInputHost == null ? null : nativeInputHost.Motion;
            if (input != null && input.Admitted && motion.MoveSpeed > 0 && transition == Transition.None)
            {
                var move = body.Rotate(input.Move * (scale * motion.MoveSpeed * Math.Min(.1f, Time.unscaledDeltaTime)));
                if (move.X != 0 || move.Z != 0) owner.Move(Vector(move));
            }
            if (room != null && !releaseAfterStep && MotionFocused)
            {
                var result = room.Step((uint)motionFrame, head.Position,
                    body * motionView.Yaw * calibration.Rotation.Inverse(), scale, transition);
                motionView.Correct(body, result.ViewCorrection);
            }
            lastBody = owner.transform.position;
        }
        finally
        {
            motorStepping = false;
            if (releaseAfterStep) { releaseAfterStep = false; ReleaseMotor(); }
        }
    }
#else
    void ReleaseMotor() {}
    void StepMotor(Camera camera, RigidPose head, TrackingOrigin calibration, double scale) {}
#endif
}
