using System;

namespace Ugevr
{
    // One validated route for both the launch preset and manual BepInEx options.
    internal sealed class OverlayStartup
    {
        internal static bool AutomaticHudEligible(bool stereo, bool portal)
        {
#if UGEVR_UNITY52
            return false; // No scene inventory for canvas ownership.
#else
            return stereo || portal;
#endif
        }

        internal static bool CanCopyTextures =>
#if UGEVR_UNITY53
            false;
#else
            (UnityEngine.SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) != 0;
#endif
        internal bool CaptureOverlayCanvases, IncludeOverlayLayers, OverlayAfterImageEffects;
        internal bool CaptureScreenCameraCanvases;
        internal bool CopyPanelOnly, DepthSlice, MatchEyeFov, FlushDesktopLayoutBeforeBorrow;
        internal bool CaptureBeforeUi, CaptureUncroppedUi;
        internal double OverlayPlaneMeters, OverlayWidthMeters;
        internal UiPanelClipping PanelClipping;
        internal int OverlayIsolationLayer = -1;
        internal int OverlaySceneScanLimit = OverlayLayerInventory.DefaultScanLimit;
        internal string FullViewCanvas;

        // Fixed panels can leave the eye frustum. Use layer isolation in place
        // of parallel-eye slicing/cropping unless a feature needs that path.
        internal bool SupportsFixedPanel => CaptureOverlayCanvases &&
            PanelClipping == UiPanelClipping.None &&
            String.IsNullOrEmpty(FullViewCanvas) && !CaptureUncroppedUi;

        // A second URP Base camera can clear the world even with Depth set.
        // Draw the borrowed fixed canvas in the scene, as for portal eyes.
        internal bool NeedsOverlayCamera(bool universal, bool fixedPanel, bool stacked, int hiddenLayers) =>
            OverlayAfterImageEffects && !(universal && fixedPanel && SupportsFixedPanel && DepthSlice &&
                !stacked && (hiddenLayers == 0 || IncludeOverlayLayers) &&
                !CaptureBeforeUi && !CaptureScreenCameraCanvases);

        internal void ApplyPreset(string preset)
        {
            RenderPreset.Validate(preset);
            CaptureOverlayCanvases=true;
            OverlayAfterImageEffects=true;
            IncludeOverlayLayers=false;
            OverlayPlaneMeters=2;
            OverlayWidthMeters=3.6f;
            PanelClipping=UiPanelClipping.None;
            DepthSlice=true;
            MatchEyeFov=preset==RenderPreset.CopyEyeFov;
            CopyPanelOnly=preset==RenderPreset.Copy || MatchEyeFov;
            FlushDesktopLayoutBeforeBorrow=preset==RenderPreset.Flush;
            OverlayIsolationLayer=-1;
            OverlaySceneScanLimit=OverlayLayerInventory.DefaultScanLimit;
        }

        internal void Validate(bool canCopy)
        {
#if UGEVR_UNITY52
            // Layer isolation requires the complete loaded-object inventory,
            // including inactive objects and excluding prefabs.
            if (CaptureOverlayCanvases || CaptureScreenCameraCanvases)
                throw new NotSupportedException("Canvas capture requires Unity 5.3 scene ownership.");
#endif
            bool isolated = CaptureOverlayCanvases && OverlayAfterImageEffects;
            bool clipped = PanelClipping != UiPanelClipping.None;
            if (!String.IsNullOrEmpty(FullViewCanvas) && (!DepthSlice || CopyPanelOnly))
                throw new ArgumentException("FullViewCanvasName requires DepthSlice without CopyPanelOnly.");
            if (clipped && !isolated)
                throw new ArgumentException("UI.PanelClipping requires CaptureOverlayCanvases and OverlayAfterImageEffects.");
            if (CaptureScreenCameraCanvases && (!isolated || clipped || DepthSlice || CopyPanelOnly || !canCopy))
                throw new ArgumentException("UI.CaptureScreenCameraCanvases requires isolated UI with texture copy support, without depth slicing or experimental clipping.");
            if (CaptureUncroppedUi && !CopyPanelOnly)
                throw new ArgumentException("CaptureUncroppedUi requires CopyPanelOnly.");
            if (CaptureBeforeUi && (!isolated || !canCopy))
                throw new ArgumentException("CaptureBeforeUi requires isolated after-effects UI and basic texture copy support.");
            if (CopyPanelOnly && (!isolated || clipped || !canCopy))
                throw new ArgumentException("CopyPanelOnly requires isolated after-effects UI, PanelClipping=none and basic texture copy support.");
            if (DepthSlice && (!isolated || clipped))
                throw new ArgumentException("DepthSlice requires overlay capture, after-effects UI and PanelClipping=none.");
            if (OverlayIsolationLayer != -1 && (OverlayIsolationLayer < 8 || OverlayIsolationLayer > 31))
                throw new ArgumentOutOfRangeException("OverlayIsolationLayer", "Use -1 or 8 through 31.");
            OverlayLayerInventory.ValidateScanLimit(OverlaySceneScanLimit);
        }
    }
}
