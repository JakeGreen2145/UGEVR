using System;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class CameraLifetimeChecks
{
    static Scene Loaded(int handle) => new Scene { handle = handle, Valid = true, isLoaded = true };

    static Camera Live(int handle = 1)
    {
        var camera = new Camera { enabled = true };
        camera.gameObject.scene = Loaded(handle);
        return camera;
    }

    public static void Run(Action<bool,string> assert)
    {
        int active = SceneManager.ActiveObservers, unloaded = SceneManager.UnloadObservers;
        var activity = new RenderActivity();
        using var lifetime = new CameraLifetime(activity);
        assert(SceneManager.ActiveObservers == active + 1 && SceneManager.UnloadObservers == unloaded + 1,
               "Camera lifetime observes both scene events");
        assert(lifetime.Select(null) == 0 && !lifetime.Valid(0) && !lifetime.Submitted(0, 0),
               "Empty selection cannot submit");

        void Invalidate(string reason, Action<Camera> mutate)
        {
            var camera = Live();
            long original = lifetime.Select(camera);
            assert(original > 0 && lifetime.Submitted(original, 0), reason + " starts with an admitted camera");
            mutate(camera);
            assert(ReferenceEquals(lifetime.Current, null) && !activity.Active,
                   reason + " invalidates the current reference and input");
            assert(!lifetime.Valid(original) && !lifetime.Submitted(original, .125) && !activity.Active,
                   reason + " rejects stale submission");
        }

        Invalidate("Disabled camera", c => c.enabled = false);
        Invalidate("Inactive hierarchy", c => c.gameObject.activeInHierarchy = false);
        Invalidate("Destroyed component", c => UnityEngine.Object.Destroy(c));
        Invalidate("Destroyed game object", c => UnityEngine.Object.Destroy(c.gameObject));
        Invalidate("Missing game object", c => c.gameObject = null);
        Invalidate("Changed instance ID", c => c.InstanceIdOverride = c.GetInstanceID() + 1);
        Invalidate("Invalid scene", c => c.gameObject.scene = new Scene { handle = 1, isLoaded = true });
        Invalidate("Unloaded scene", c => c.gameObject.scene = new Scene { handle = 1, Valid = true });
        Invalidate("Object moved between loaded scenes", c => c.gameObject.scene = Loaded(2));

        var destroyed = Live();
        UnityEngine.Object.Destroy(destroyed);
        assert(!ReferenceEquals(destroyed, null) && destroyed == null && lifetime.Select(destroyed) == 0,
               "Unity fake-null camera cannot be selected");
        var disabled = Live();
        disabled.enabled = false;
        assert(lifetime.Select(disabled) == 0, "Disabled camera cannot be selected");
        var unloadedCamera = Live();
        unloadedCamera.gameObject.scene = new Scene { Valid = true, isLoaded = false };
        var ui = Live();
        ui.orthographic = true;
        var offscreen = Live();
        offscreen.targetTexture = new RenderTexture();
        var background = Live();
        background.depth = -10;
        var foreground = Live();
        foreground.depth = -1;
        assert(CameraLifetime.Fallback(new[] { null, destroyed, disabled, ui, offscreen, unloadedCamera }) == null,
            "Discovery rejects missing and ineligible cameras");
        assert(CameraLifetime.Fallback(new[] { background, unloadedCamera, foreground, destroyed, ui }) == foreground,
            "An unloaded high-depth camera cannot mask a live desktop camera");

        var first = Live();
        int id = first.GetInstanceID();
        long token = lifetime.Select(first);
        assert(token > 0 && lifetime.Select(first) == token && ReferenceEquals(lifetime.Current, first),
               "Reselecting the same camera preserves its token");
        first.targetTexture = new RenderTexture();
        first.orthographic = true;
        assert(lifetime.Valid(token) && lifetime.Submitted(token, 0),
               "Temporary projection and render-target borrowing preserve ownership");
        first.targetTexture = null;
        first.orthographic = false;
        for (int i = 1; i <= 16; i++)
            assert(lifetime.Submitted(token, i * .125), "Continuous camera submission");
        assert(activity.CameraReady(id, 2), "Two seconds of stereo submissions settle the camera");
        assert(!lifetime.Valid(token + 1) && !lifetime.Submitted(token + 1, 4) && activity.CameraReady(id, 2),
               "Unknown token cannot interrupt or extend a settled camera");
        var replacement = Live();
        replacement.InstanceIdOverride = id;
        long next = lifetime.Select(replacement);
        assert(next > 0 && next != token && !lifetime.Valid(token) && !lifetime.Submitted(token, 2.125),
               "Different camera with reused instance ID rejects prior token");
        assert(activity.Active && activity.AllowsInput(true, 2.125) && !activity.CameraReady(id, 2.125),
               "Live camera switch preserves existing input but clears new admission");
        assert(lifetime.Submitted(next, 2.125) && !activity.CameraReady(id, 2.125),
               "Replacement cannot inherit a settled input interval");
        SceneManager.Unload(Loaded(2));
        assert(lifetime.Valid(next) && activity.Active, "Unrelated scene unload preserves the camera");
        SceneManager.Unload(Loaded(1));
        assert(!lifetime.Valid(next) && !activity.Active && !lifetime.Submitted(next, 2.25),
               "Selected scene unload invalidates before the object disappears");

        long doomed = lifetime.Select(replacement);
        assert(lifetime.Submitted(doomed, 2.5), "Camera active before destruction");
        UnityEngine.Object.Destroy(replacement);
        assert(!lifetime.Submitted(doomed, 2.625) && !activity.Active && !lifetime.Valid(doomed),
               "Submit detects destruction without a prior current-camera lookup");

        var persistent = Live(99);
        long persistentToken = lifetime.Select(persistent);
        assert(lifetime.Submitted(persistentToken, 3), "Persistent camera starts rendering");
        SceneManager.ChangeActive(Loaded(1), Loaded(2));
        assert(!lifetime.Valid(persistentToken) && !activity.Active && ReferenceEquals(lifetime.Current, null),
               "Active scene transition invalidates even a persistent camera");
        long resumed = lifetime.Select(persistent);
        assert(resumed != persistentToken && lifetime.Submitted(resumed, 4), "Reselection gets a fresh token");
        assert(lifetime.TakeLoss() && !lifetime.TakeLoss(), "Replacement preserves one deferred release");
        persistent.enabled = false;
        assert(lifetime.TakeLoss() && !lifetime.TakeLoss() && !activity.Active,
               "Update detects loss even without another camera query");
        persistent.enabled = true;
        resumed = lifetime.Select(persistent);
        assert(lifetime.Submitted(resumed, 4), "Readmit after enabled replacement");
        activity.SkipPanelPair();
        assert(activity.AllowsInput(true, 4.125), "Skipped pair keeps input during the retry window");
        lifetime.Clear();
        assert(!activity.AllowsInput(true, 4.125) && !lifetime.Submitted(resumed, 4.125),
               "Clear cancels retry input and pending submissions");

        long last = lifetime.Select(persistent);
        assert(last != resumed && lifetime.Submitted(last, 5), "Clear permits a new selection");
        lifetime.Dispose();
        lifetime.Dispose();
        assert(SceneManager.ActiveObservers == active && SceneManager.UnloadObservers == unloaded,
               "Dispose unsubscribes both handlers exactly once");
        assert(!activity.Active && !lifetime.Valid(last) && !lifetime.Submitted(last, 5.125) &&
               lifetime.Select(persistent) == 0 && ReferenceEquals(lifetime.Current, null),
               "Disposed lifetime is terminal");
    }
}
