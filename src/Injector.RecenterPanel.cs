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
    long panelOrigin;
    double panelTime;
    bool readingPanel;

    void OnApplicationFocus(bool focused)
    {
        if (!focused && panelReader != null) ResetPanel();
    }

    bool PanelEligible()
    {
        return universal == null && highDefinition == null && ShortcutEligible() &&
            ViewmodelPass.BuiltIn && system.IsInputAvailable() &&
            compositor.GetTrackingSpace() == ETrackingUniverseOrigin.TrackingUniverseStanding;
    }

    // Registration is a single explicit open request. Loss or dismissal retires it.
    public bool OpenControlledPanel(ReadControlledPanelPointer reader)
    {
        if (Thread.CurrentThread != panelThread || reader == null || panelReader != null ||
            readingPanel || reader.GetInvocationList().Length != 1 || !PanelEligible()) return false;
        if (!RecenterPanelStereo.Supported)
        {
            Logger.LogWarning("CONTROLLED_PANEL unavailable: Unlit/Texture missing or unsupported.");
            return false;
        }
        panelTime = InputClock();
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
        panelSample = null;
        panel.Close();
        var stereo = panelStereo;
        panelStereo = null;
        if (stereo != null) stereo.Dispose();
    }

    bool PanelFresh(double now)
    {
        return now >= panelTime && now - panelTime <= .25;
    }

    void SamplePanel(RigidPose head, ETrackingResult trackingResult)
    {
        var read = panelReader;
        if (read == null) return;
        if (trackingResult != ETrackingResult.Running_OK || !PanelEligible() || poseCommands.HasShortcut)
        {
            ResetPanel();
            return;
        }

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
        if (!pointer.Exclusive || pointer.Generation != generation || pointer.Frame != frameId ||
            pointer.OriginEpoch <= 0 || !RecenterPanel.Valid(pointer.Aim) ||
            !PanelFresh(now) || !PanelEligible() || poseCommands.HasShortcut)
        {
            ResetPanel();
            return;
        }
        panelTime = now;
        panelSample = pointer;
    }

    // Desktop layout callbacks can invalidate a still-live camera. Only consume
    // this frame's pointer after fresh desktop/viewport selection, before borrow.
    void CommitPanelSample(long selection, RigidPose head)
    {
        var pointer = panelSample.Value;
        panelSample = null;
        if (selection != pendingCamera || !cameras.Valid(selection) ||
            !CameraLifetime.DesktopCandidate(cameras.Current) || !PanelEligible() ||
            poseCommands.HasShortcut || !PanelFresh(InputClock()))
        {
            ResetPanel();
            return;
        }
        if (!panel.Visible)
        {
            panelOrigin = pointer.OriginEpoch;
            if (!panel.Open((long)generation, pointer.Source, (long)frameId, head)) ResetPanel();
            return;
        }
        var action = panel.Sample((long)generation, pointer.Source, (long)frameId,
            panelOrigin == pointer.OriginEpoch, pointer.Aim, pointer.Down, panelTime, poseCommands);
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
