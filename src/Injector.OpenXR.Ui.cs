using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    internal sealed partial class OpenXRBuiltInEyes
    {
        internal Injector UiOwner { get; set; }
        internal long UiSelection { get; set; }
        OverlayCanvasScope hud;
        OverlayCanvasScope.RectBuffer hudLease;
        bool hudAutomaticRefused;

        partial void BeginHud(OpenXRStereo pair)
        {
            hudAutomaticRefused = false;
            if (UiOwner == null) return;
            hudLease = UiOwner.BeginScreenUiSnapshot();
            if (hudLease == null) return;
            try
            {
                hud = UiOwner.CreateOpenXrHud(eye, selection.Current, hudLease);
                if (hud != null) UiOwner.PlaceOpenXrHud(hud, pair,
                    MotionAnchor ?? Injector.CameraAnchor(selection.Current), origin, UiSelection);
            }
            catch (InvalidOperationException error) when (!(error is ScreenUiChangedException) &&
                UiOwner.TryRefuseAutomaticOpenXrHud(error))
            {
                hudAutomaticRefused = true;
                throw new ScreenUiChangedException();
            }
        }

        partial void BeforeHudEye(int index)
        {
            if (hud == null || !hud.HasUi) return;
            try
            {
                hud.ApplyMaskTo(eye);
                hud.ApplyEye(index);
                hud.ValidateLayerExclusive("before OpenXR scene");
            }
            catch (InvalidOperationException error) when (!(error is ScreenUiChangedException) &&
                UiOwner != null && UiOwner.TryRefuseAutomaticOpenXrHud(error))
            {
                hudAutomaticRefused = true;
                throw new ScreenUiChangedException();
            }
        }

        partial void DrawHudEye(int index, RenderTexture target)
        {
            if (hud == null || !hud.HasUi) return;
            try
            {
                UiOwner.RenderOpenXrHud(hud, eye, index, target);
            }
            catch (InvalidOperationException error) when (!(error is ScreenUiChangedException) &&
                UiOwner != null && UiOwner.TryRefuseAutomaticOpenXrHud(error))
            {
                hudAutomaticRefused = true;
                throw new ScreenUiChangedException();
            }
        }

        partial void RestoreHud(ref bool rejected)
        {
            var scope = hud;
            hud = null;
            bool refused = hudAutomaticRefused;
            hudAutomaticRefused = false;
            try
            {
                if (scope == null) return;
                try { scope.Dispose(); }
                finally { scope.RebuildRestoredGeometry(); }
                try
                {
                    scope.ValidateInactiveCanvases("after OpenXR desktop restoration");
                }
                catch (InvalidOperationException error)
                {
                    if (refused || (UiOwner != null && UiOwner.TryRefuseAutomaticOpenXrHud(error)))
                    {
                        rejected = true;
                        return;
                    }
                    throw;
                }
                if (scope.RestorationConflicts != 0)
                {
                    var error = new InvalidOperationException("OpenXR HUD restoration failed. " + scope.RestorationError);
                    if (refused || (UiOwner != null && UiOwner.TryRefuseAutomaticOpenXrHud(error)))
                    {
                        rejected = true;
                        return;
                    }
                    throw error;
                }
            }
            finally
            {
                hudLease?.Dispose();
                hudLease = null;
            }
        }
    }
}

public partial class Injector
{
    OpenXrMotionRoute xrMenuRoute;
    ActionPair xrActions;
    bool xrActionsAvailable, xrActionsChanged, xrProfilePending, xrToggle;
    readonly RenderTexture[] xrPanelEyes = new RenderTexture[2];
    internal bool OpenXrMotionEnabled { get { return motion.Enabled; } }

    void StartOpenXrUi()
    {
        if (trackingScale == null)
        {
            genericQuickSettings = QuickSettingsEnabled();
            BindTracking();
            if (genericQuickSettings || !string.IsNullOrEmpty(resolved.Directory))
            {
                BindKeyboard();
                saveQuickTracking = SaveOpenXrTracking;
            }
            BindStereoHud();
            if (overlaySettings.CaptureScreenCameraCanvases)
            {
                overlaySettings.CaptureOverlayCanvases = overlaySettings.OverlayAfterImageEffects = true;
                overlaySettings.Validate((SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) != 0);
                BindOverlayPresentation();
            }
        }
        if (genericQuickSettings || !string.IsNullOrEmpty(resolved.Directory) || motion.Enabled || overlaySettings.CaptureScreenCameraCanvases ||
            unitsPerMeter != 1 || !retainGameTilt) openXR.MotionOwner = this;
        openXR.OnCameraRelease(ResetOpenXrUi);
        // The native mailbox has one consumer. Share the exact predicted sample
        // with motion, and leave scripted paired-action sessions keyboard-only.
        if ((genericQuickSettings || !string.IsNullOrEmpty(resolved.Directory)) && !pairedActions && !motion.Controls)
        {
            try { xrMenuRoute = new OpenXrMotionRoute(openXR.MotionToken, motionModes.Resolve(true).Haptics); }
            catch (Exception error) when (error is EntryPointNotFoundException || error is InvalidOperationException)
            {
                if (!motionModes.Automatic) Logger.LogWarning("OpenXR action exports unavailable. Quick Settings will use the keyboard.");
            }
        }
    }

    void SaveOpenXrTracking()
    {
        trackingScale.Value = (float)unitsPerMeter;
        trackingTilt.Value = retainGameTilt;
        Config.Save();
        Logger.LogInfo("OpenXR Quick Settings saved tracking scale and tilt.");
    }

    void ResetOpenXrUi()
    {
        if (genericPanelOpen) ResetPanel();
        recenterQuickTracking = null;
        quickNavigationArmed = quickChordArmed = xrToggle = false;
        quickKeyboard = quickController = ControlledPanelNavigation.None;
        (quickHudPlacement ?? overlayPlacement)?.Clear();
    }

    void CloseOpenXrUi(bool replacing)
    {
        ResetOpenXrUi();
        xrMenuRoute = null;
        xrProfilePending = false;
        if (!replacing && overlayCamera)
        {
            Destroy(overlayCamera.gameObject);
            overlayCamera = null;
        }
    }

    void ReadOpenXrKeyboard()
    {
        if (exitFromQuickSettings) { exitFromQuickSettings = false; StopOpenXR(); return; }
        if (!Application.isFocused) { ResetOpenXrUi(); return; }
        if (ReadAgentChatKeyboard() || !genericQuickSettings) return;
        if (KeyPressed(KeyCode.F10, "f10")) xrToggle = true;
        if (genericPanelOpen) ReadQuickKeyboard();
    }

    internal void PrepareOpenXrUi(OpenXRStereo pair, TrackingOrigin calibration, bool focused,
        ref double scale, ref bool tilt)
    {
        var route = liveXr ?? xrMenuRoute;
        xrActionsAvailable = focused && route != null &&
            route.Read(pair, motion.TwoHanded, out xrActions, out xrActionsChanged);
        // A menu can consume the first sample of a new controller profile
        // while motion is suspended. Apply that change when motion resumes.
        if (xrActionsAvailable && xrActionsChanged && liveXr != null) xrProfilePending = true;
        if (!focused || !Application.isFocused || localMenus != 0 || motionMenu)
            ResetOpenXrUi();
        else if (agentChat != null && agentChat.Open)
            SampleOpenXrChat(pair);
        else if (genericQuickSettings)
            SampleOpenXrPanel(pair, calibration);
        scale = unitsPerMeter;
        tilt = retainGameTilt;
    }

    void SampleOpenXrPanel(OpenXRStereo pair, TrackingOrigin calibration)
    {
        bool toggle = xrToggle;
        xrToggle = quickControllerHeld = false;
        quickController = ControlledPanelNavigation.None;
        if (xrActionsAvailable)
        {
            if (xrActionsChanged) quickChordArmed = quickNavigationArmed = false;
            var right = xrActions.Right;
            toggle |= ReadQuickController(xrActions.Left.Primary != 0, right.Primary != 0, right.X, right.Y, right.Trigger);
        }
        else quickChordArmed = false;
        if (genericPanelOpen && (!PanelFresh(InputClock()) || panelGeneration != pair.Id.Generation))
        {
            ResetOpenXrUi();
            return;
        }
        if (toggle)
        {
            if (genericPanelOpen) { ResetPanel(); return; }
            RigidPose anchor;
            if (!RecenterPanelStereo.Supported || !RecenterPanel.TryPlace(pair.Head, 1, out anchor) ||
                !panel.OpenAt((long)pair.Id.Generation, 1, (long)pair.Id.Number, anchor, false, false, 1)) return;
            panelGeneration = pair.Id.Generation;
            panelTime = InputClock();
            panelPlacement = ControlledPanelPlacement.Fixed;
            panelReader = ReadQuickSettingsPointer;
            genericPanelOpen = true;
            quickNavigationArmed = false;
            quickKeyboard = ControlledPanelNavigation.None;
            recenterQuickTracking = head => {
                calibration.Recenter("true", head);
                portalMode?.Recenter();
                (quickHudPlacement ?? overlayPlacement)?.Clear();
                ResetPanel();
            };
            SuspendMotion();
            RefreshQuickSettings();
            return;
        }
        if (!genericPanelOpen) return;
        panelTime = InputClock();
        ApplyQuickSettings(ReadQuickSettingsPointer(pair.Id.Generation, pair.Id.Number, pair.Head), pair.Head);
    }

    internal void DrawOpenXrPanel(OpenXRStereo pair, RenderTexture left, RenderTexture right)
    {
        if (!genericPanelOpen || !panel.Visible || !Application.isFocused) return;
        if (panelStereo == null) panelStereo = new RecenterPanelStereo();
        var optics = new StereoOptics(new StereoOptics.Eye(pair.Left.EyeToHead, pair.Left.Frustum(1, 2)),
            new StereoOptics.Eye(pair.Right.EyeToHead, pair.Right.Frustum(1, 2)));
        xrPanelEyes[0] = left;
        xrPanelEyes[1] = right;
        try { panelStereo.Draw(panel, pair.Head, optics, xrPanelEyes, panelPlacement, agentChatActive ? agentChat : null); }
        finally { xrPanelEyes[0] = xrPanelEyes[1] = null; }
    }

    void SampleOpenXrChat(OpenXRStereo pair)
    {
        if (!RecenterPanel.TryPlace(pair.Head, AgentChatOverlay.Distance, out var anchor)) { ResetOpenXrUi(); return; }
        if (!agentChatActive)
        {
            if (genericPanelOpen) ResetPanel();
            if (!RecenterPanelStereo.Supported ||
                !panel.OpenAt((long)pair.Id.Generation, 1, (long)pair.Id.Number, anchor)) return;
            panelGeneration = pair.Id.Generation;
            panelReader = ReadQuickSettingsPointer;
            genericPanelOpen = true;
            ActivateAgentChat(pair.Head);
            SuspendMotion();
        }
        else if (panelGeneration != pair.Id.Generation || !PanelFresh(InputClock())) { ResetOpenXrUi(); return; }
        panelTime = InputClock();
        panel.Move(anchor);
        if (!xrActionsAvailable || xrActionsChanged) { agentChat.Disarm(); return; }
        var right = xrActions.Right;
        var aim = right.Aim;
        // LOCAL poses are right-handed. Reflect Z into the stereo panel's +Z basis.
        var pose = new RigidPose {
            Position = new Position(aim.X, aim.Y, -aim.Z),
            Rotation = new Orientation(-aim.Qx, -aim.Qy, aim.Qz, aim.Qw)
        };
        agentChat.Controller(anchor, pose, right.X, right.Y, right.Trigger);
        if (!agentChat.Open) ResetPanel();
    }

    internal OverlayCanvasScope.RectBuffer BeginScreenUiSnapshot()
    {
        return overlaySettings.CaptureScreenCameraCanvases ? overlayRects.Begin() : null;
    }

    internal bool TryRefuseAutomaticOpenXrHud(Exception error)
    {
        if (!automaticHud) return false;
        RefuseAutomaticHud(error);
        return true;
    }

    internal OverlayCanvasScope CreateOpenXrHud(Camera view, Camera desktop, OverlayCanvasScope.RectBuffer buffer)
    {
        return new OverlayCanvasScope(view, unitsPerMeter, overlaySettings.OverlayPlaneMeters, false,
            overlaySettings.OverlayWidthMeters, false, null, false, 0, UiPanelClipping.None, null, buffer: buffer,
            screenCameraCanvases: true, desktopCamera: desktop);
    }

    internal void PlaceOpenXrHud(OverlayCanvasScope scope, OpenXRStereo pair, RigidPose anchor,
        TrackingOrigin calibration, long selection)
    {
        var placement = quickHudPlacement ?? overlayPlacement;
        if (!scope.HasUi) { placement?.Clear(); return; }
        if (!overlayCamera)
        {
            var owner = new GameObject("UGEVR OpenXR HUD") { hideFlags = HideFlags.HideAndDontSave };
            overlayCamera = owner.AddComponent<Camera>();
            overlayCamera.enabled = false;
        }
        var head = placement == null ? pair.Head : placement.Select(pair.Id.Generation, selection, pair.Head);
        scope.SetCommonHead(TrackingMath.ComposeEye(anchor, head, new RigidPose(new Position(), Orientation.Identity),
            calibration, unitsPerMeter, retainGameTilt));
        if (overlayOpacity != 1) scope.UseOpacity(overlayOpacity);
        scope.UseAfterEffectsCamera(overlayCamera, overlaySettings.OverlayIsolationLayer, overlaySettings.OverlaySceneScanLimit);
        scope.PrepareForPair();
    }

    internal void RenderOpenXrHud(OverlayCanvasScope scope, Camera view, int index, RenderTexture target)
    {
        scope.ValidateInactiveCanvases("after OpenXR scene");
        scope.ValidateLayerExclusive("after OpenXR scene");
        OverlayCameraPass.Prepare(view, overlayCamera, scope.UiMask, true);
        RenderPanelRegion(scope, index, false, false, target);
        scope.ValidateLayerExclusive("after OpenXR HUD");
        scope.ValidateInactiveCanvases("after OpenXR HUD");
        scope.RecordAfterRender(index);
    }
}
