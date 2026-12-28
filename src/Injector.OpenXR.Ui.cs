using System;
using BepInEx.Configuration;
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

        partial void BeginHud(OpenXRStereo pair)
        {
            if (UiOwner == null) return;
            hud = UiOwner.CreateOpenXrHud(eye);
            if (hud != null) UiOwner.PlaceOpenXrHud(hud, pair,
                MotionAnchor ?? Injector.CameraAnchor(selection.Current), origin, UiSelection);
        }

        partial void BeforeHudEye(int index)
        {
            if (hud == null || hud.SelectedCount == 0) return;
            hud.ApplyEye(index);
            hud.ValidateLayerExclusive("before OpenXR scene");
        }

        partial void DrawHudEye(int index, RenderTexture target)
        {
            if (hud != null && hud.SelectedCount != 0)
                UiOwner.RenderOpenXrHud(hud, eye, index, target);
        }

        partial void RestoreHud()
        {
            var scope = hud;
            hud = null;
            if (scope == null) return;
            try { scope.Dispose(); }
            finally { scope.RebuildRestoredGeometry(); }
            scope.ValidateInactiveCanvases("after OpenXR desktop restoration");
            if (scope.RestorationConflicts != 0)
                throw new InvalidOperationException("OpenXR HUD restoration failed. " + scope.RestorationError);
        }
    }
}

public partial class Injector
{
    ConfigEntry<float> xrScale;
    ConfigEntry<bool> xrTilt;
    OpenXrMotionRoute xrMenuRoute;
    ActionPair xrActions;
    bool xrActionsAvailable, xrActionsChanged, xrProfilePending, xrToggle;
    readonly RenderTexture[] xrPanelEyes = new RenderTexture[2];
    internal bool OpenXrMotionEnabled { get { return motion.Enabled; } }

    void StartOpenXrUi()
    {
        if (xrScale == null)
        {
            genericQuickSettings = Environment.GetEnvironmentVariable(GamePreset.QuickSettingsEnvironmentKey) == "1" ||
                Config.Bind("Input", "EnableQuickSettings", false, "Open Quick Settings with F10 or both OpenXR primary buttons.").Value;
            xrScale = Config.Bind("Tracking", "UnitsPerMeter", 1f, "Game world units per physical meter.");
            xrTilt = Config.Bind("Tracking", "RetainGamePitchAndRoll", true, "Keep game camera pitch and roll.");
            unitsPerMeter = xrScale.Value;
            retainGameTilt = xrTilt.Value;
            if (!(unitsPerMeter > 0 && unitsPerMeter <= float.MaxValue))
                throw new ArgumentException("OpenXR requires finite positive units per meter.");
            if (genericQuickSettings)
            {
                BindKeyboard();
                saveQuickTracking = SaveOpenXrTracking;
            }
            overlaySettings.OverlayPlaneMeters = Config.Bind("UI", "OverlayPlaneDistanceMeters", 2f, "HUD distance in meters.").Value;
            overlaySettings.OverlayWidthMeters = Config.Bind("UI", "OverlayPanelWidthMeters", 1.8f, "HUD width in meters.").Value;
            if (Config.Bind("UI", "CaptureScreenCameraCanvases", false, "Project screen camera and overlay roots in Built-in stereo.").Value)
            {
                overlaySettings.CaptureScreenCameraCanvases = overlaySettings.CaptureOverlayCanvases = overlaySettings.OverlayAfterImageEffects = true;
                overlaySettings.OverlayIsolationLayer = Config.Bind("UI", "OverlayIsolationLayer", -1, "Unused layer for the isolated HUD pass.").Value;
                overlaySettings.OverlaySceneScanLimit = Config.Bind("UI", "OverlaySceneScanLimit", OverlayLayerInventory.DefaultScanLimit,
                    "Object inspection bound for HUD isolation.").Value;
                overlaySettings.Validate((SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) != 0);
                BindOverlayPresentation();
            }
        }
        if (genericQuickSettings || motion.Enabled || overlaySettings.CaptureScreenCameraCanvases ||
            unitsPerMeter != 1 || !retainGameTilt) openXR.MotionOwner = this;
        openXR.OnCameraRelease(ResetOpenXrUi);
        // The native mailbox has one consumer. Share the exact predicted sample
        // with motion, and leave scripted paired-action sessions keyboard-only.
        if (genericQuickSettings && !pairedActions && !motion.Controls)
        {
            try { xrMenuRoute = new OpenXrMotionRoute(openXR.MotionToken, false); }
            catch (EntryPointNotFoundException)
            {
                Logger.LogWarning("OpenXR action exports unavailable. Quick Settings will use the keyboard.");
            }
        }
    }

    void SaveOpenXrTracking()
    {
        xrScale.Value = (float)unitsPerMeter;
        xrTilt.Value = retainGameTilt;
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
        if (!replacing && !pumpingXR && overlayCamera)
        {
            Destroy(overlayCamera.gameObject);
            overlayCamera = null;
        }
    }

    void ReadOpenXrKeyboard()
    {
        if (exitFromQuickSettings) { exitFromQuickSettings = false; StopOpenXR(); return; }
        if (!genericQuickSettings) return;
        if (!Application.isFocused) { ResetOpenXrUi(); return; }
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
        try { panelStereo.Draw(panel, pair.Head, optics, xrPanelEyes, panelPlacement); }
        finally { xrPanelEyes[0] = xrPanelEyes[1] = null; }
    }

    internal OverlayCanvasScope CreateOpenXrHud(Camera view)
    {
        if (!overlaySettings.CaptureScreenCameraCanvases) return null;
        return new OverlayCanvasScope(view, unitsPerMeter, overlaySettings.OverlayPlaneMeters, false,
            overlaySettings.OverlayWidthMeters, false, null, false, 0, UiPanelClipping.None, null, screenCameraCanvases: true);
    }

    internal void PlaceOpenXrHud(OverlayCanvasScope scope, OpenXRStereo pair, RigidPose anchor,
        TrackingOrigin calibration, long selection)
    {
        var placement = quickHudPlacement ?? overlayPlacement;
        if (scope.SelectedCount == 0) { placement?.Clear(); return; }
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
