using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    OverlayPanelPlacement overlayPlacement;
    float overlayOpacity=1;

    bool FixedPanel => overlaySettings.SupportsFixedPanel &&
        (quickHudPlacement ?? overlayPlacement)?.Fixed == true;
    bool UseOverlayDepthSlice => overlaySettings.DepthSlice && !FixedPanel;
    bool UseOverlayCopy => overlaySettings.CopyPanelOnly && !FixedPanel;

    OverlayCanvasScope CreateDisplayHud(Camera camera, PortalModeHost portal, OverlayCanvasScope.RectBuffer buffer)
    {
        return new OverlayCanvasScope(camera, unitsPerMeter, portal?.Distance ?? overlaySettings.OverlayPlaneMeters,
            overlaySettings.IncludeOverlayLayers, portal?.Width ?? overlaySettings.OverlayWidthMeters,
            false, null, false, NativeUiStateDiagnostics.DefaultRendererLimit, UiPanelClipping.None, null,
            buffer: buffer, screenCameraCanvases: portal != null && portalScreenCanvases,
            portalHeightMeters: portal?.Height ?? 0);
    }

    bool portalScreenCanvases;

    void BindOverlayPresentation()
    {
        if (overlaySettings.CaptureScreenCameraCanvases && (srpCamera != null || !ViewmodelPass.BuiltIn))
            throw new InvalidOperationException("Screen-camera HUD capture requires the Built-in renderer.");
        var follow=Config.Bind("UI","OverlayFollow",OverlayPanelFollow.Fixed,
            "Captured screen-space HUD placement in tracking space: HeadFollow or Fixed.").Value;
        overlayOpacity=Config.Bind("UI","OverlayOpacity",1f,
            "Captured screen-space HUD opacity multiplier (0–1). Nondefault values require compatible root CanvasGroups.").Value;
        if (!(overlayOpacity>=0 && overlayOpacity<=1))
            throw new ArgumentOutOfRangeException("OverlayOpacity","Use a finite value from 0 to 1.");
        if (overlayOpacity==1)
        {
            if (follow==OverlayPanelFollow.Fixed && overlaySettings.SupportsFixedPanel)
                overlayPlacement=new OverlayPanelPlacement(follow);
            return;
        }
        if (!overlaySettings.CaptureOverlayCanvases || srpCamera != null || !ViewmodelPass.BuiltIn ||
            overlaySettings.DepthSlice || overlaySettings.CopyPanelOnly || overlaySettings.PanelClipping!=UiPanelClipping.None)
            throw new InvalidOperationException("Opacity overrides need regular Built-in overlay capture without slicing, crop, or panel clipping.");
        overlayPlacement=new OverlayPanelPlacement(follow);
    }

    void SetOverlayPresentation(OverlayCanvasScope overlays,RigidPose gameAnchor,RigidPose head,long selection)
    {
        var placement = quickHudPlacement ?? overlayPlacement;
        if (overlays==null || !overlays.HasUi)
        {
            if (placement!=null) placement.Clear();
            return;
        }
        if (placement!=null && overlaySettings.SupportsFixedPanel) head=placement.Select(generation,selection,head);
        if (overlayOpacity!=1) overlays.UseOpacity(overlayOpacity);
        overlays.SetCommonHead(TrackingMath.ComposeEye(gameAnchor,head,
            new RigidPose(new Position(0,0,0),Orientation.Identity),origin,unitsPerMeter,retainGameTilt));
    }
}
