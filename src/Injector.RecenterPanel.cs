using System;
using System.Threading;
using Ugevr;
using Valve.VR;

namespace Ugevr
{
    // Only a dedicated, host-owned channel. No bindings or gameplay events.
    public struct ControlledPanelPointer
    {
        public ulong Generation, Frame;
        public long Source, OriginEpoch;
        public RigidPose Aim;
        public RigidPose? Wrist;
        public bool Exclusive, Down, ContextDown;
        public ControlledPanelNavigation Navigation;
        internal bool NavigationHeld { get; set; }
    }

    public delegate ControlledPanelPointer ReadControlledPanelPointer(ulong generation, ulong frame, RigidPose head);

    // A separate caller-owned game ray. The panel never forwards its own ray
    // or either button level. The caller must use only the returned aim.
    public sealed class ControlledPanelAimHandoff : IDisposable
    {
        readonly Thread owner = Thread.CurrentThread;
        readonly Func<bool> canRoute;
        readonly Action detach;
        ulong lastSequence;
        bool armed, disposed;

        internal ControlledPanelAimHandoff(Func<bool> canRoute, Action detach)
        {
            this.canRoute = canRoute;
            this.detach = detach;
        }

        public bool TryRoute(ulong sequence, RigidPose gameplayAim, bool ownsInput, bool focused,
            bool tracked, bool primaryDown, bool contextDown, out RigidPose delivered)
        {
            RequireOwner();
            if (disposed) throw new ObjectDisposedException(nameof(ControlledPanelAimHandoff));
            delivered = default(RigidPose);
            bool fresh = sequence > lastSequence;
            if (fresh) lastSequence = sequence;
            if (!fresh || !ownsInput || !focused || !tracked || !RecenterPanel.Valid(gameplayAim) || !canRoute())
            {
                Cancel();
                return false;
            }
            if (!armed && (primaryDown || contextDown)) return false;
            armed = true;
            delivered = gameplayAim;
            return true;
        }

        void RequireOwner()
        {
            if (Thread.CurrentThread != owner) throw new InvalidOperationException("Use the owning Unity thread.");
        }

        public void Cancel()
        {
            RequireOwner();
            Disarm();
        }

        internal void Disarm() { armed = false; }

        public void Dispose()
        {
            RequireOwner();
            if (disposed) return;
            disposed = true;
            Disarm();
            detach();
        }
    }

    [Flags]
    public enum ControlledPanelMenuButtons { None = 0, Keyboard = 1, StickClick = 2 }

    // The host routes only the returned levels to its cooperative gameplay
    // sink. Reserved controls never go to that sink during this binding.
    public sealed class ControlledPanelMenu : IDisposable
    {
        readonly Thread thread = Thread.CurrentThread;
        readonly ControlledPanelMenuButtons reserved;
        readonly Func<bool> eligible;
        readonly Action toggle, close, detach;
        ulong lastSequence;
        bool armed, disposed;

        internal ControlledPanelMenu(ControlledPanelMenuButtons reserved, Func<bool> eligible,
            Action toggle, Action close, Action detach)
        {
            this.reserved = reserved;
            this.eligible = eligible;
            this.toggle = toggle;
            this.close = close;
            this.detach = detach;
        }

        public ControlledPanelMenuButtons Sample(ulong sequence, ControlledPanelMenuButtons down,
            bool ownsInput, bool focused, bool tracked)
        {
            RequireThread();
            if (disposed) throw new ObjectDisposedException(nameof(ControlledPanelMenu));
            bool fresh = sequence > lastSequence;
            if (fresh) lastSequence = sequence;
            if (!fresh || !ownsInput || !focused || !tracked || !eligible()) Cancel();
            else if ((down & reserved) == 0) armed = true;
            else if (armed)
            {
                armed = false;
                toggle();
            }
            return down & ~reserved;
        }

        internal void Disarm() { armed = false; }

        void RequireThread()
        {
            if (Thread.CurrentThread != thread) throw new InvalidOperationException("Use the owning Unity thread.");
        }

        public void Cancel()
        {
            RequireThread();
            Disarm();
            if (!disposed) close();
        }

        public void Dispose()
        {
            RequireThread();
            if (disposed) return;
            disposed = true;
            Disarm();
            try { close(); }
            finally { detach(); }
        }
    }
}

public partial class Injector
{
    // Production menu consent does not authorize the public extension API.
    Thread panelThread;
    Thread ProductionPanelThread { get; set; }
    Action ReleaseProductionPanelInput { get; set; }
    ReadControlledPanelPointer panelReader;
    ControlledPanelMenu panelMenu;
    ControlledPanelAimHandoff panelAimHandoff;
    ControlledPanelPointer? panelSample;
    readonly RecenterPanel panel = new RecenterPanel();
    RecenterPanelStereo panelStereo;
    string[] panelAuthoringLines;
    ControlledPanelPlacement panelPlacement;
    ulong panelGeneration, panelRecoveryFrame, panelAimBlockedFrame;
    long panelOrigin, panelSource, panelEditRevision;
    double panelTime, panelDistanceMeters, panelScale;
    bool readingPanel, panelSuspended, panelRecoverySubmitted, panelEditingPlacement, menuPanelOpen;
    bool panelNavigation, panelWristGaze;

    partial void SuspendMotionFromPanel();

    void OnApplicationFocus(bool focused)
    {
#if UGEVR_UNITY55
        PlayerWindowFocus.Report(focused);
#endif
        if (focused) return;
        SuspendMotionFromPanel();
        ReleaseProductionPanelInput?.Invoke();
        panelMenu?.Disarm();
        panelAimHandoff?.Disarm();
        if (panelReader != null) ResetPanel();
    }

    bool PanelEnvironmentEligible()
    {
        return srpCamera == null &&
            ViewmodelPass.BuiltIn && system.IsInputAvailable() &&
            compositor.GetTrackingSpace() == ETrackingUniverseOrigin.TrackingUniverseStanding;
    }

    bool PanelEligible() { return ShortcutEligible() && PanelEnvironmentEligible(); }
    bool PanelEditCurrent() { return !panelEditingPlacement || session.AcknowledgedRevision == panelEditRevision; }
    bool PanelRegistrationEligible()
    {
        if (!PanelEditCurrent()) return false;
        return panelSuspended ? ShortcutContextEligible() && PanelEnvironmentEligible() : PanelEligible();
    }

    public bool OpenControlledPanel(ReadControlledPanelPointer reader)
    {
        return OpenControlledPanel(reader, session == null ? ControlledPanelPlacement.Fixed : session.AppliedPanelPlacement);
    }

    public ControlledPanelAimHandoff BindControlledPanelAimHandoff()
    {
        if (Thread.CurrentThread != panelThread || panelAimHandoff != null || readingPanel || !PanelEligible())
            return null;
        ulong bindingGeneration = generation;
        panelAimHandoff = new ControlledPanelAimHandoff(
            () => generation == bindingGeneration && !readingPanel && panelReader == null &&
                frameId != panelAimBlockedFrame && PanelEligible(),
            () => panelAimHandoff = null);
        return panelAimHandoff;
    }

    public ControlledPanelMenu BindControlledPanelMenu(ReadControlledPanelPointer reader, ControlledPanelMenuButtons reserved,
        bool settings = false)
    {
        return BindControlledPanelMenu(reader, reserved, settings, false);
    }

    public ControlledPanelMenu BindControlledPanelMenu(ReadControlledPanelPointer reader, ControlledPanelMenuButtons reserved,
        bool settings, bool navigation)
    {
        return BindControlledPanelMenu(reader, reserved, settings, navigation, liveProfiles: false);
    }

    ControlledPanelMenu BindControlledPanelMenu(ReadControlledPanelPointer reader, ControlledPanelMenuButtons reserved,
        bool settings, bool navigation, bool liveProfiles)
    {
        const ControlledPanelMenuButtons known = ControlledPanelMenuButtons.Keyboard | ControlledPanelMenuButtons.StickClick;
        if (Thread.CurrentThread != (liveProfiles ? ProductionPanelThread : panelThread) || reader == null || panelReader != null || readingPanel ||
            panelMenu != null || (settings && session == null) || (navigation && !settings) ||
            (liveProfiles && (!settings || session.QuickProfiles == null)) ||
            reserved == ControlledPanelMenuButtons.None || (reserved & ~known) != 0 ||
            reader.GetInvocationList().Length != 1 || !PanelEligible() || !RecenterPanelStereo.Supported)
            return null;
        ulong menuGeneration = generation;
        panelMenu = new ControlledPanelMenu(reserved,
            () => generation == menuGeneration && !readingPanel && PanelEligible(),
            () =>
            {
                if (menuPanelOpen) ResetPanel();
                else if (liveProfiles)
                {
                    menuPanelOpen = OpenPanel(reader, session.AppliedPanelPlacement, 1, 1, ProductionPanelThread);
                    if (menuPanelOpen) panelNavigation = navigation;
                }
                else menuPanelOpen = settings ? OpenControlledPanelSettings(reader, navigation) : OpenControlledPanel(reader);
            },
            () => { if (menuPanelOpen) ResetPanel(); },
            () => panelMenu = null);
        return panelMenu;
    }

    public bool OpenControlledPanelSettings(ReadControlledPanelPointer reader)
    {
        return OpenControlledPanelSettings(reader, false);
    }

    public bool OpenControlledPanelSettings(ReadControlledPanelPointer reader, bool navigation)
    {
        if (session == null || !OpenControlledPanel(reader, session.AppliedPanelPlacement)) return false;
        panelEditRevision = session.AcknowledgedRevision;
        panelEditingPlacement = true;
        panelNavigation = navigation;
        return true;
    }

    // One explicitly selected placement for the lifetime of this registration.
    public bool OpenControlledPanel(ReadControlledPanelPointer reader, ControlledPanelPlacement placement)
    {
        return OpenControlledPanel(reader, placement, placement == ControlledPanelPlacement.Wrist ? .12 : 1, 1);
    }

    // Watch only a trusted host's wrist pose. The raw tracking head supplies
    // the gaze ray; nothing is read from a controller or eye-tracking device.
    public bool ArmControlledWristPanel(ReadControlledPanelPointer reader)
    {
        if (!OpenControlledPanel(reader,ControlledPanelPlacement.Wrist)) return false;
        panelWristGaze=true;
        return true;
    }

    // Geometry belongs to this registration and never changes the game HUD.
    public bool OpenControlledPanel(ReadControlledPanelPointer reader, ControlledPanelPlacement placement,
        double distanceMeters, double scale)
    {
        return OpenPanel(reader, placement, distanceMeters, scale, panelThread);
    }

    bool OpenPanel(ReadControlledPanelPointer reader, ControlledPanelPlacement placement,
        double distanceMeters, double scale, Thread owner)
    {
        if (Thread.CurrentThread != owner || reader == null || panelReader != null ||
            readingPanel || reader.GetInvocationList().Length != 1 || !PanelEligible()) return false;
        if (placement != ControlledPanelPlacement.Fixed && placement != ControlledPanelPlacement.HeadFollow &&
            placement != ControlledPanelPlacement.Wrist) return false;
        if (!(distanceMeters >= .05 && distanceMeters <= 5) || !RecenterPanel.ValidScale(scale)) return false;
        if (!RecenterPanelStereo.Supported)
        {
            Logger.LogWarning("CONTROLLED_PANEL unavailable: Unlit/Texture missing or unsupported.");
            return false;
        }
        panelTime = InputClock();
        panelGeneration = generation;
        panelPlacement = placement;
        panelDistanceMeters = distanceMeters;
        panelScale = scale;
        panelReader = reader;
        SuspendMotionFromPanel();
        panelAimHandoff?.Disarm();
        return true;
    }

    public void CloseControlledPanel(ReadControlledPanelPointer reader)
    {
        if (Thread.CurrentThread == panelThread && reader != null && reader == panelReader)
            ResetPanel();
    }

    void ResetPanel()
    {
        CloseAgentChat();
        panelMenu?.Disarm();
        panelAimHandoff?.Disarm();
        panelAimBlockedFrame = frameId;
        menuPanelOpen = false;
        genericPanelOpen = false;
        panelReader = null;
        panelAuthoringLines = null;
        panelEditingPlacement = false;
        panelNavigation = false;
        panelWristGaze = false;
        panelSuspended = false;
        panelRecoveryFrame = 0;
        panelRecoverySubmitted = false;
        panelSource = panelOrigin = 0;
        HidePanel();
    }

    void HidePanel()
    {
        panelSample = null;
        panel.Close();
        var stereo = panelStereo;
        panelStereo = null;
        if (stereo != null) stereo.Dispose();
    }

    void SuspendPanelTracking()
    {
        if (panelReader == null) return;
        if (menuPanelOpen || panelEditingPlacement || panelWristGaze ||
            panelPlacement == ControlledPanelPlacement.Fixed || panelGeneration != generation ||
            !PanelFresh(InputClock()) || !PanelRegistrationEligible() || poseCommands.HasShortcut)
        {
            ResetPanel();
            return;
        }
        panelSuspended = true;
        panelRecoveryFrame = 0;
        panelRecoverySubmitted = false;
        HidePanel();
    }

    // Called only after native acknowledgement and desktop camera validation.
    void AcknowledgePanelSubmit()
    {
        if (panelSuspended && panelGeneration == generation && panelRecoveryFrame != 0 &&
            panelRecoveryFrame == frameId)
            panelRecoverySubmitted = true;
    }

    bool PanelFresh(double now)
    {
        return now >= panelTime && now - panelTime <= .25;
    }

    void SamplePanel(RigidPose head, ETrackingResult trackingResult)
    {
        var read = panelReader;
        if (read == null) return;
        if (panelGeneration != generation || !PanelRegistrationEligible() || poseCommands.HasShortcut || !PanelFresh(InputClock()))
        {
            ResetPanel();
            return;
        }
        if (trackingResult != ETrackingResult.Running_OK || !RecenterPanel.Valid(head))
        {
            SuspendPanelTracking();
            return;
        }
        // An Active render interval may include submissions from degraded HMD
        // frames. Only an acknowledged, valid post-loss frame rearms this gate.
        if (panelSuspended && !panelRecoverySubmitted)
        {
            panelRecoveryFrame = frameId;
            return;
        }
        if (!PanelEligible()) return;

        ControlledPanelPointer pointer;
        readingPanel = true;
        try { pointer = read(generation, frameId, head); }
        catch (Exception error)
        {
            ResetPanel();
            Logger.LogWarning("CONTROLLED_PANEL reader failed: " + error.GetType().Name);
            return;
        }
        finally { readingPanel = false; }

        // A host callback may have closed the panel or disabled the component.
        if (panelReader == null) return;
        double now = InputClock();
        bool validInput = panelNavigation
            ? !pointer.Down && !pointer.ContextDown && pointer.Navigation >= ControlledPanelNavigation.None &&
                pointer.Navigation <= ControlledPanelNavigation.Back
            : RecenterPanel.Valid(pointer.Aim);
        if (!pointer.Exclusive || panelGeneration != generation || pointer.Generation != generation || pointer.Frame != frameId ||
            pointer.Source <= 0 || pointer.OriginEpoch <= 0 ||
            (panelSource != 0 && (pointer.Source != panelSource || pointer.OriginEpoch != panelOrigin)) ||
            !validInput ||
            !PanelFresh(now) || !PanelEligible() || !PanelEditCurrent() || poseCommands.HasShortcut)
        {
            ResetPanel();
            return;
        }
        panelSample = pointer;
    }

    // Desktop layout callbacks can invalidate a still-live camera. Only consume
    // this frame's pointer after fresh desktop/viewport selection, before borrow.
    void CommitPanelSample(long selection, RigidPose head)
    {
        var pointer = panelSample.Value;
        panelSample = null;
        if (panelGeneration != generation || pointer.Frame != frameId || selection != pendingCamera || !cameras.Valid(selection) ||
            !CameraLifetime.DesktopCandidate(cameras.Current) || !PanelEligible() || !PanelEditCurrent() ||
            poseCommands.HasShortcut || !PanelFresh(InputClock()))
        {
            ResetPanel();
            return;
        }
        panelSource = pointer.Source;
        panelOrigin = pointer.OriginEpoch;
        RigidPose anchor = panel.Anchor;
        if (!panel.Visible || panelPlacement != ControlledPanelPlacement.Fixed)
        {
            var placementPose = panelPlacement == ControlledPanelPlacement.Wrist ? pointer.Wrist : head;
            if (!placementPose.HasValue || !RecenterPanel.TryPlace(placementPose.Value,
                panelDistanceMeters, out anchor))
            {
                SuspendPanelTracking();
                return;
            }
        }
        bool pointerHeld=pointer.Down || pointer.ContextDown;
        if (panelSuspended && pointerHeld) return;
        if (panelWristGaze)
        {
            if (!RecenterPanel.TryRayPixel(anchor,RecenterPanel.PixelsPerMeter/panelScale,head,out _,out _))
            {
                if (panel.Visible) ResetPanel();
                else panelTime=InputClock();
                return;
            }
            if (!panel.Visible && pointerHeld)
            {
                panelTime=InputClock();
                return;
            }
        }
        panelTime = InputClock();
        if (!panel.Visible)
        {
            if (!panel.OpenAt((long)generation, pointer.Source, (long)frameId, anchor,
                panelSuspended, panelEditingPlacement, panelScale)) ResetPanel();
            else
            {
                panelSuspended = false;
                if (panelAuthoringLines != null) panel.OpenDetails(panelAuthoringLines);
                if (panelNavigation && panelEditingPlacement) panel.StartPlacementNavigation(panelPlacement);
                else if (genericPanelOpen) { if (!agentChatActive) RefreshQuickSettings(); }
                else if (panelNavigation) panel.StartProfileNavigation();
            }
            return;
        }
        panel.Move(anchor);
        if (agentChatActive)
        {
            SampleOpenVrAgentChat(anchor);
            return;
        }
        if (genericPanelOpen && !panel.EditingProfile)
        {
            ApplyQuickSettings(pointer, head);
            return;
        }
        var quickProfiles = session.QuickProfiles;
        panel.ProfileAvailable = !panel.ShowingDetails && quickProfiles != null && !panelEditingPlacement && !panelWristGaze;
        if (panel.ProfileAvailable && panel.EditingProfile)
        {
            bool wasPending = quickProfiles.Pending;
            quickProfiles.Poll();
            // This sample was taken before the player could see the new values.
            if (panelNavigation && wasPending && !quickProfiles.Pending)
                panel.RequireNeutralNavigation();
            panel.ProfileStatus = quickProfiles.Status;
            panel.ProfileRequestPending = quickProfiles.Pending;
            panel.RestartRows = quickProfiles.RestartRows;
            panel.ProfileValues = quickProfiles.Values;
            panel.ProfileScale = quickProfiles.ScaleValues;
            panel.ProfileSlot = quickProfiles.SlotValues;
            panel.CanScaleDown = quickProfiles.CanScaleDown;
            panel.CanScaleUp = quickProfiles.CanScaleUp;
            panel.CanApplyProfile = quickProfiles.CanApply;
            panel.CanSaveTilt = quickProfiles.CanSave;
            panel.CanToggleTilt = quickProfiles.CanToggle;
        }
        var action = panelNavigation && !panelEditingPlacement
            ? panel.NavigateProfile((long)generation, pointer.Source, (long)frameId, pointer.Navigation,
                pointer.NavigationHeld, panelTime, poseCommands)
            : panelNavigation ? panel.Navigate((long)generation, pointer.Source, (long)frameId, pointer.Navigation, panelTime)
            : panel.Sample((long)generation, pointer.Source, (long)frameId,
                true, pointer.Aim, pointer.Down, pointer.ContextDown, panelTime, poseCommands);
        if (panel.ProfileAvailable)
        {
            if (action == PanelAction.Profiles || action == PanelAction.ShowLive) quickProfiles.Send("review");
            else if (action == PanelAction.ShowRestart || action == PanelAction.ReviewProfile && panel.EditingRestart)
            {
                quickProfiles.Send("restart");
                panel.RestartRows = quickProfiles.RestartRows;
                panel.ProfileStatus = quickProfiles.Status;
            }
            else if (action == PanelAction.ReviewProfile) quickProfiles.Send("review");
            else if (action == PanelAction.ApplyProfile) quickProfiles.Send("apply");
            else if (action == PanelAction.SaveProfile) quickProfiles.Send("save");
            else if (action == PanelAction.ToggleTilt) quickProfiles.Send("toggle");
            else if (action == PanelAction.ScaleDown) quickProfiles.Send("scale-down");
            else if (action == PanelAction.ScaleUp) quickProfiles.Send("scale-up");
            else if (action == PanelAction.NextSlot) quickProfiles.Send("slot-next");
        }
        if (panelEditingPlacement)
        {
            if (action == PanelAction.Apply)
            {
                session.ApplyPanelPlacement(panelPlacement);
                Publish(true);
            }
            if (action == PanelAction.PreviewFixed || action == PanelAction.PreviewFollow)
            {
                var placement = action == PanelAction.PreviewFixed ? ControlledPanelPlacement.Fixed : ControlledPanelPlacement.HeadFollow;
                if (placement != panelPlacement && RecenterPanel.TryPlace(head, panelDistanceMeters, out anchor))
                {
                    panelPlacement = placement;
                    panel.Move(anchor);
                }
            }
        }
        if (!panel.Visible)
        {
            ResetPanel();
            if (action == PanelAction.Recenter) ApplyPoseShortcut(head, true);
            Logger.LogInfo("CONTROLLED_PANEL action=" + action + " frame=" + frameId);
        }
    }

    void ApplyPoseShortcut(RigidPose head, bool fromPanel = false)
    {
        bool fromKeyboard;
        if (poseCommands.HasShortcut && poseCommands.ApplyShortcut(InputClock(),ShortcutEligible(),head,out fromKeyboard,session))
        {
            if (!fromKeyboard)
            {
                // Only the gameplay profile can enable these status fields.
                if (session.CameraShortcutCount.HasValue)
                {
                    session.CameraShortcutCount++;
                    Logger.LogInfo("CAMERA_SHORTCUT count="+session.CameraShortcutCount+" recenter=position_and_yaw");
                }
                if (fromPanel) Logger.LogInfo("CONTROLLED_PANEL applied=position_and_yaw frame="+frameId);
                Publish(true);
            }
        }
    }

    void DrawPanel(StereoOptics optics, RigidPose head)
    {
        if (!panel.Visible) return;
        if (!PanelFresh(InputClock()) || !PanelEligible() || !PanelEditCurrent()) { ResetPanel(); return; }
        if (panelStereo == null) panelStereo = new RecenterPanelStereo();
        panelStereo.Draw(panel, head, optics, eyes, panelPlacement, agentChatActive ? agentChat : null);
    }
}
