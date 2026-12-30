using System;
using Ugevr;
using UnityEngine;

static class Program
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Unsupported(Action operation)
    {
        try { operation(); }
        catch (NotSupportedException) { return; }
        throw new Exception("Expected refusal without scene inventory");
    }

    static void Main()
    {
        Application.loadedLevel = 3;
        Application.loadedLevelName = "Level";
        var camera = new Camera();
        var activity = new RenderActivity();
        using var cameras = new CameraLifetime(activity);
        int releases = 0;
        cameras.Releasing += () => ++releases;
        long original = cameras.Select(camera);
        Require(original > 0 && cameras.Select(camera) == original && cameras.Submitted(original, 1),
            "Stable camera and level retain their selection");

        // Reload can occur inside Camera.Render with the same name, level
        // number and persistent camera. Defer release until revalidation.
        Scene prior = SceneManager.GetActiveScene();
        SceneManager.LevelLoaded();
        Require(releases == 0 && !prior.isLoaded, "Reload retires the level without mutating the borrowed camera");
        Require(!cameras.Submitted(original, 2) && releases == 1 && !activity.Active &&
            cameras.TakeLoss() && !cameras.TakeLoss(), "Reject both eyes and release once before the next submit");

        long next = cameras.Select(camera);
        Require(next > original && cameras.Valid(next), "A fresh pair can recover after reload");
        Application.loadedLevelName = "Other";
        Require(!cameras.Valid(next), "Poll the name even if the build index is unchanged");
        long named = cameras.Select(camera);
        ++Application.loadedLevel;
        Require(cameras.Select(camera) > named && !cameras.Valid(named), "A changed index invalidates direct reselection");
        var replacement = new Camera();
        long replaced = cameras.Select(replacement);
        Require(cameras.Current == replacement && replacement.GetInstanceID() == camera.GetInstanceID(),
            "An instance ID alone cannot establish camera ownership");
        replacement.gameObject.activeInHierarchy = false;
        Require(!cameras.Valid(replaced), "Disabled cameras cannot finish a pair");
        camera.stereoEnabled = true;
        Require(cameras.Select(camera) == 0, "Do not borrow a native stereo camera");

        Require(UnityPipelineAccess.GetPipeline == null && !OverlayStartup.CanCopyTextures,
            "Built-in player without GraphicsSettings or CopyTexture");
        Require(!OverlayStartup.AutomaticHudEligible(false, true), "Portal auto HUD needs scene ownership");
        var overlay = new OverlayStartup
        {
            FullViewCanvas = "", CaptureUncroppedUi = false, CaptureBeforeUi = false,
            CaptureScreenCameraCanvases = false
        };
        overlay.Validate(OverlayStartup.CanCopyTextures);
        overlay.CaptureOverlayCanvases = true;
        Unsupported(() => overlay.Validate(false));
        overlay.ApplyPreset(RenderPreset.Flush);
        Unsupported(() => overlay.Validate(false));
        Unsupported(() => _ = camera.gameObject.scene);
        Unsupported(() => _ = SceneManager.sceneCount);
        Unsupported(() => _ = SceneManager.GetActiveScene().GetRootGameObjects());
        Console.WriteLine("Unity 5.2 reload, camera ownership and feature admission checks passed.");
    }
}
