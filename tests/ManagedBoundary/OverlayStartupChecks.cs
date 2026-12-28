using System;
using Ugevr;

internal static class OverlayStartupChecks
{
    static bool Valid(OverlayStartup options, bool canCopy)
    {
        try { options.Validate(canCopy); return true; }
        catch (ArgumentException) { return false; }
    }

    internal static void Run(Action<bool, string> check)
    {
        for (int bits = 0; bits < 256; bits++)
        {
            bool capture = (bits & 1) != 0, effects = (bits & 2) != 0, clip = (bits & 4) != 0;
            bool copy = (bits & 8) != 0, depth = (bits & 16) != 0, canCopy = (bits & 32) != 0;
            bool before = (bits & 64) != 0, uncropped = (bits & 128) != 0;
            var options = new OverlayStartup {
                CaptureOverlayCanvases = capture, OverlayAfterImageEffects = effects,
                PanelClipping = clip ? UiPanelClipping.CanonicalUguiDefaultRootV1 : UiPanelClipping.None,
                CopyPanelOnly = copy, DepthSlice = depth, CaptureBeforeUi = before, CaptureUncroppedUi = uncropped
            };
            bool valid = (!(clip || copy || depth || before) || (capture && effects)) &&
                (!(copy || before) || canCopy) && !(clip && (copy || depth)) && (!uncropped || copy);
            check(Valid(options, canCopy) == valid, "manual overlay options " + bits);
        }

        foreach (string preset in new[] { RenderPreset.Copy, RenderPreset.CopyEyeFov, RenderPreset.Flush })
        {
            var options = new OverlayStartup();
            options.ApplyPreset(preset);
            bool flush = preset == RenderPreset.Flush;
            check(Valid(options, true) && Valid(options, false) == flush && options.DepthSlice &&
                options.CopyPanelOnly == !flush && options.FlushDesktopLayoutBeforeBorrow == flush &&
                options.MatchEyeFov == (preset == RenderPreset.CopyEyeFov), "overlay preset " + preset);
            options.FullViewCanvas = "Fade";
            check(Valid(options, true) == flush, "fullscreen overlay " + preset);
        }

        var manual = new OverlayStartup { FullViewCanvas = "Fade" };
        check(!Valid(manual, true), "fullscreen overlay requires depth slice");
        manual.FullViewCanvas = "";
        foreach (int layer in new[] { -2, -1, 0, 7, 8, 31, 32 })
        {
            manual.OverlayIsolationLayer = layer;
            check(Valid(manual, true) == (layer == -1 || layer == 8 || layer == 31), "isolation layer " + layer);
        }
    }
}
