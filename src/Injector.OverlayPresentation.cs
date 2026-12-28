using System;
using Ugevr;

public partial class Injector
{
    OverlayPanelPlacement overlayPlacement;
    float overlayOpacity=1;

    void BindOverlayPresentation()
    {
        if (overlaySettings.CaptureScreenCameraCanvases && (universal!=null || highDefinition!=null || !ViewmodelPass.BuiltIn))
            throw new InvalidOperationException("Screen-camera HUD capture requires the Built-in renderer.");
        var follow=Config.Bind("UI","OverlayFollow",OverlayPanelFollow.HeadFollow,
            "Captured screen-space HUD placement in tracking space: HeadFollow or Fixed.").Value;
        overlayOpacity=Config.Bind("UI","OverlayOpacity",1f,
            "Captured screen-space HUD opacity multiplier (0–1). Nondefault values require compatible root CanvasGroups.").Value;
        if (!(overlayOpacity>=0 && overlayOpacity<=1))
            throw new ArgumentOutOfRangeException("OverlayOpacity","Use a finite value from 0 to 1.");
        if (follow==OverlayPanelFollow.HeadFollow && overlayOpacity==1) return;
        if (!overlaySettings.CaptureOverlayCanvases || universal!=null || highDefinition!=null || !ViewmodelPass.BuiltIn ||
            overlaySettings.DepthSlice || overlaySettings.CopyPanelOnly || overlaySettings.PanelClipping!=UiPanelClipping.None)
            throw new InvalidOperationException("Overlay placement and opacity overrides need regular Built-in overlay capture without slicing, crop, or panel clipping.");
        overlayPlacement=new OverlayPanelPlacement(follow);
    }

    void SetOverlayPresentation(OverlayCanvasScope overlays,RigidPose gameAnchor,RigidPose head,long selection)
    {
        var placement = quickHudPlacement ?? overlayPlacement;
        if (overlays==null || overlays.SelectedCount==0)
        {
            if (placement!=null) placement.Clear();
            return;
        }
        if (placement!=null) head=placement.Select(generation,selection,head);
        if (overlayOpacity!=1) overlays.UseOpacity(overlayOpacity);
        overlays.SetCommonHead(TrackingMath.ComposeEye(gameAnchor,head,
            new RigidPose(new Position(0,0,0),Orientation.Identity),origin,unitsPerMeter,retainGameTilt));
    }
}
