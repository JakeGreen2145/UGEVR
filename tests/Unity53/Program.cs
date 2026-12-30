using System;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

static class Program
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Refuse<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static void Main()
    {
        var activity = new RenderActivity();
        var camera = new Camera();
        using var cameras = new CameraLifetime(activity);
        SceneManager.active = new Scene(1);
        long first = cameras.Select(camera);
        Require(first != 0 && cameras.Submitted(first, 1) && activity.Active, "Accepted stereo pair");
        Require(cameras.Select(camera) == first, "Stable camera keeps its selection");

        // A DontDestroyOnLoad camera can retain its own scene and instance ID.
        SceneManager.active = new Scene(2);
        Require(!cameras.Submitted(first, 2) && !activity.Active && cameras.TakeLoss(),
            "Reject stale acknowledgement across an active scene change");
        long second = cameras.Select(camera);
        SceneManager.active = new Scene(3);
        long third = cameras.Select(camera);
        Require(second != third && !cameras.Valid(second) && cameras.TakeLoss(),
            "Direct reselection must not hide an intervening active scene switch");
        camera.gameObject.scene = default;
        Require(!cameras.Valid(third) && cameras.TakeLoss(), "Camera scene unloaded");
        camera.gameObject.scene = new Scene(4);
        camera.stereoEnabled = true;
        Require(cameras.Select(camera) == 0, "Do not borrow a native stereo camera");
        Refuse<NotSupportedException>(() => Unity53.RequireMono(camera));
        camera.stereoEnabled = false;
        Unity53.RequireMono(camera);

        var target = new RenderTexture();
        Require(Unity53.Flat(target) && !Unity53.Flat(new RenderTexture { isCubemap = true }) &&
            !Unity53.Flat(new RenderTexture { isVolume = true }) &&
            !Unity53.Flat(new RenderTexture { volumeDepth = 2 }), "Only flat eye targets are valid");
        Unity53.ValidateOpenVr(false, 0);
        Refuse<NotSupportedException>(() => Unity53.ValidateOpenVr(false, 1));
        Refuse<NotSupportedException>(() => Unity53.ValidateOpenVr(true, 0));
        Refuse<NotSupportedException>(() => camera.cullingMatrix = default);
        Refuse<NotSupportedException>(() => camera.ResetCullingMatrix());
        Refuse<NotSupportedException>(() => Graphics.CopyTexture(target, new RenderTexture()));

        var overlay = new OverlayStartup
        {
            FullViewCanvas = "", CaptureUncroppedUi = false, CaptureBeforeUi = false,
            CaptureScreenCameraCanvases = false
        };
        overlay.ApplyPreset(RenderPreset.Flush);
        overlay.Validate(OverlayStartup.CanCopyTextures);
        overlay.ApplyPreset(RenderPreset.Copy);
        Refuse<ArgumentException>(() => overlay.Validate(OverlayStartup.CanCopyTextures));
        overlay.DepthSlice = overlay.CopyPanelOnly = false;
        overlay.CaptureScreenCameraCanvases = true;
        Refuse<ArgumentException>(() => overlay.Validate(OverlayStartup.CanCopyTextures));
        Console.WriteLine("Unity 5.3 scene continuity, camera, target and feature admission checks passed.");
    }
}
