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
        public bool Exclusive, Down;
    }

    public delegate ControlledPanelPointer ReadControlledPanelPointer(ulong generation, ulong frame, RigidPose head);
}

public partial class Injector
{
    Thread panelThread;
    ReadControlledPanelPointer panelReader;
    ControlledPanelPointer? panelSample;
    readonly RecenterPanel panel = new RecenterPanel();
    RecenterPanelStereo panelStereo;
    ControlledPanelPlacement panelPlacement;
    ulong panelGeneration;
    long panelOrigin, panelSource;
    double panelTime;
    bool readingPanel, panelSuspended;

    void OnApplicationFocus(bool focused)
    {
        if (!focused && panelReader != null) ResetPanel();
    }

    bool PanelEnvironmentEligible()
    {
        return universal == null && highDefinition == null &&
            ViewmodelPass.BuiltIn && system.IsInputAvailable() &&
            compositor.GetTrackingSpace() == ETrackingUniverseOrigin.TrackingUniverseStanding;
    }

    bool PanelEligible() { return ShortcutEligible() && PanelEnvironmentEligible(); }
    bool PanelRegistrationEligible()
    {
        return panelSuspended ? ShortcutContextEligible() && PanelEnvironmentEligible() : PanelEligible();
    }

    public bool OpenControlledPanel(ReadControlledPanelPointer reader)
    {
        return OpenControlledPanel(reader, ControlledPanelPlacement.Fixed);
    }

    // One explicitly selected placement for the lifetime of this registration.
    public bool OpenControlledPanel(ReadControlledPanelPointer reader, ControlledPanelPlacement placement)
    {
        if (Thread.CurrentThread != panelThread || reader == null || panelReader != null ||
            readingPanel || reader.GetInvocationList().Length != 1 || !PanelEligible()) return false;
        if (placement != ControlledPanelPlacement.Fixed && placement != ControlledPanelPlacement.HeadFollow &&
            placement != ControlledPanelPlacement.Wrist) return false;
        if (!RecenterPanelStereo.Supported)
        {
            Logger.LogWarning("CONTROLLED_PANEL unavailable: Unlit/Texture missing or unsupported.");
            return false;
        }
        panelTime = InputClock();
        panelGeneration = generation;
        panelPlacement = placement;
        panelReader = reader;
        return true;
    }

    public void CloseControlledPanel(ReadControlledPanelPointer reader)
    {
        if (Thread.CurrentThread == panelThread && reader != null && reader == panelReader)
            ResetPanel();
    }

    void ResetPanel()
    {
        panelReader = null;
        panelSuspended = false;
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
        if (panelPlacement == ControlledPanelPlacement.Fixed || panelGeneration != generation ||
            !PanelFresh(InputClock()) || !PanelRegistrationEligible() || poseCommands.HasShortcut)
        {
            ResetPanel();
            return;
        }
        panelSuspended = true;
        HidePanel();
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
        // A recovered HMD pose must first earn a successful scene submission.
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
        if (!pointer.Exclusive || panelGeneration != generation || pointer.Generation != generation || pointer.Frame != frameId ||
            pointer.Source <= 0 || pointer.OriginEpoch <= 0 ||
            (panelSource != 0 && (pointer.Source != panelSource || pointer.OriginEpoch != panelOrigin)) ||
            !RecenterPanel.Valid(pointer.Aim) ||
            !PanelFresh(now) || !PanelEligible() || poseCommands.HasShortcut)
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
            !CameraLifetime.DesktopCandidate(cameras.Current) || !PanelEligible() ||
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
                panelPlacement == ControlledPanelPlacement.Wrist ? .12 : 1, out anchor))
            {
                SuspendPanelTracking();
                return;
            }
        }
        if (panelSuspended && pointer.Down) return;
        panelTime = InputClock();
        if (!panel.Visible)
        {
            if (!panel.OpenAt((long)generation, pointer.Source, (long)frameId, anchor, panelSuspended)) ResetPanel();
            else panelSuspended = false;
            return;
        }
        panel.Move(anchor);
        var action = panel.Sample((long)generation, pointer.Source, (long)frameId,
            true, pointer.Aim, pointer.Down, panelTime, poseCommands);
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
        if (!PanelFresh(InputClock()) || !PanelEligible()) { ResetPanel(); return; }
        if (panelStereo == null) panelStereo = new RecenterPanelStereo();
        panelStereo.Draw(panel, head, optics, eyes);
    }
}
