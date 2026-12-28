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

    static void Viewports(Action<bool,string> assert)
    {
        assert(CameraViewport.Parse("") == null, "Empty viewport retains automatic discovery");
        foreach (var invalid in new[] {"1,0,0,1", "8,0,0,1,1", "-1,0,0,1,1", "0,NaN,0,1,1",
                                       "0,0,0,0,1", "0,0,0,1,-1", "0,0.51,0,0.5,1", "0,0,0.7,1,0.4"})
        {
            bool rejected = false;
            try { CameraViewport.Parse(invalid); } catch (FormatException) { rejected = true; }
            assert(rejected, "Reject invalid desktop viewport " + invalid);
        }
        var activity = new RenderActivity();
        using var lifetime = new CameraLifetime(activity);
        var selector = CameraViewport.Parse("1,0.5,0,0.5,1");
        var right = Live();
        right.targetDisplay = 1;
        var half = right.rect = new Rect(.5f, 0, .5f, 1);
        var left = Live();
        left.targetDisplay = 1;
        left.rect = new Rect(0, 0, .5f, 1);
        left.depth = 100;
        var other = Live();
        other.rect = half;
        var map = Live();
        map.targetDisplay = 1;
        map.rect = half;
        var mapTarget = map.targetTexture = new RenderTexture();
        var duplicate = Live();
        duplicate.rect = half;
        duplicate.targetDisplay = 1;
        try
        {
            Camera.DesktopCameras = new[] {other, left, map};
            assert(selector.Find() == null && selector.Failure.StartsWith("No eligible"),
                   "Never fall back to another player, display or offscreen minimap");
            Camera.DesktopCameras = new[] {left, other, map, right, left, other, map, left, other};
            var token = lifetime.Select(selector.Find());
            assert(lifetime.Current == right && selector.Failure == null && lifetime.Submitted(token, 0),
                   "Choose the selected player despite higher-depth peers and a growing camera list");
            using (new CameraState(right))
            {
                right.rect = new Rect(0,0,1,1);
                right.targetTexture = new RenderTexture();
                assert(lifetime.Valid(token), "Temporary full-eye rendering keeps the selected player");
            }
            selector.Revalidate(lifetime);
            assert(lifetime.Valid(token) && right.rect.Equals(half) && right.targetTexture == null &&
                   map.targetTexture == mapTarget && left.rect.x == 0 && other.targetDisplay == 0,
                   "Restoration preserves split-screen and unrelated cameras");
            Camera.DesktopCameras = new[] {duplicate, right};
            selector.Revalidate(lifetime);
            assert(!lifetime.Submitted(token, .1) && lifetime.TakeLoss() && !activity.Active &&
                   selector.Failure.StartsWith("Multiple"), "Ambiguity invalidates submission and input");
            Camera.DesktopCameras = new[] {right};
            var next = lifetime.Select(selector.Find());
            assert(next != token && lifetime.Submitted(next, .2), "Recover on a unique viewport with a fresh token");
            Camera.DesktopCameras = new[] {duplicate};
            selector.Revalidate(lifetime);
            assert(!lifetime.Valid(next), "A different camera in the same viewport cannot inherit the pair");
            next = lifetime.Select(selector.Find());
            duplicate.rect = new Rect(.500001f, 0, .499999f, 1);
            selector.Revalidate(lifetime);
            assert(!lifetime.Valid(next), "A changed viewport cannot submit an earlier pair");
        }
        finally { Camera.DesktopCameras = new Camera[0]; }
    }

    static void Viewmodel(Action<bool,string> assert)
    {
        var scene=Live();
        scene.name="Player";
        scene.cullingMask=1;
        scene.rect=new Rect(0,0,.5f,1);
        Camera Child()
        {
            var child=Live();
            child.name="Hands";
            child.rect=scene.rect;
            child.transform.parent=scene.transform;
            child.transform.localRotation=new Quaternion(0,0,0,1);
            child.cullingMask=2;
            child.clearFlags=CameraClearFlags.Depth;
            child.depth=1;
            return child;
        }
        var hands=Child();
        var map=Child();
        map.targetTexture=new RenderTexture();
        var selector=CameraViewport.Parse("0,0,0,0.5,1","Player,Hands");
        var listeners=Camera.onPreRender;
        var activity=new RenderActivity();
        using var lifetime=new CameraLifetime(activity);
        try
        {
            Camera.DesktopCameras=new[] {map,scene,hands,Child()};
            assert(selector.Find()==null, "Reject two matching viewmodel cameras");
            Camera.DesktopCameras=new[] {map,scene,hands};
            hands.cullingMask=3;
            assert(selector.Find()==null,"Reject duplicate geometry layers");
            hands.cullingMask=2;
            hands.clearFlags=CameraClearFlags.Color;
            assert(selector.Find()==null,"Never admit a viewmodel that erases the scene");
            hands.clearFlags=CameraClearFlags.Depth;
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline=new object();
            try { assert(selector.Find()==null && selector.Failure.Contains("Built-in"),
                         "Reject a quality-level pipeline override despite a null default asset"); }
            finally { UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline=null; }
            var token=lifetime.Select(selector.Find());
            assert(lifetime.Current==scene && selector.Viewmodel==hands,"Select the exact stack and skip offscreen cameras");

            var original=hands.rect;
            hands.cullingMatrix=new Matrix4x4 { Marker=45 };
            var targets=new[] {new RenderTexture(),new RenderTexture()};
            int draws=0;
            for(int i=0;i<2;i++)
            {
                var view=new Matrix4x4 { Marker=i==0?-.032f:.032f };
                var projection=new Matrix4x4();
                projection[0,2]=i==0?-.125f:.25f;
                projection[2,3]=-.02f;
                scene.targetTexture=targets[i];
                hands.RenderAction=() =>
                {
                    assert(hands.targetTexture==targets[i] && hands.clearFlags==CameraClearFlags.Depth &&
                           hands.rect.width==1 && hands.cullingMask==2 && hands.AutomaticCulling,
                           "Preserve scene color and draw only the viewmodel into the current eye");
                    assert(hands.worldToCameraMatrix[0]==view[0] && hands.projectionMatrix[0,2]==projection[0,2] &&
                           hands.projectionMatrix[2,3]==-.02f,"Apply tracked view, asymmetric projection and child clipping");
                    Camera.onPreRender(hands);
                    draws++;
                };
                ViewmodelPass.Render(scene,hands,targets[i],view,projection,4);
            }
            assert(draws==2 && hands.targetTexture==null && hands.rect.Equals(original) &&
                   hands.AutomaticView && hands.AutomaticProjection && hands.cullingMatrix[0]==45,
                   "Restore the split-screen viewmodel and custom culling after both eyes");
            foreach(string fault in new[] {"missing","duplicate","throw","clear","ui","pose"})
            {
                hands.RenderAction=() =>
                {
                    if(fault=="throw") throw new InvalidOperationException("game callback");
                    if(fault=="clear") hands.clearFlags=CameraClearFlags.Color;
                    if(fault=="pose") hands.transform.localPosition=new Vector3(1,0,0);
                    if(fault!="missing") Camera.onPreRender(hands);
                    if(fault=="duplicate") Camera.onPreRender(hands);
                };
                bool rejected=false;
                try { ViewmodelPass.Render(scene,hands,targets[1],new Matrix4x4(),new Matrix4x4(),fault=="ui"?2:4); }
                catch(InvalidOperationException) { rejected=true; }
                assert(rejected && Camera.onPreRender==listeners && hands.targetTexture==null &&
                       hands.clearFlags==CameraClearFlags.Depth && hands.rect.Equals(original) &&
                       hands.AutomaticView && hands.AutomaticProjection && hands.cullingMatrix[0]==45,
                       "Abort and restore after viewmodel fault " + fault);
            }
            assert(hands.transform.localPosition.x==1,"Preserve a game-owned child pose change when rejecting the pass");
            scene.targetTexture=null;
            Camera.DesktopCameras=new[] {scene,Child()};
            selector.Revalidate(lifetime);
            assert(!lifetime.Valid(token),"Replacing only the viewmodel invalidates the pending pair");
        }
        finally { Camera.DesktopCameras=new Camera[0]; }
    }

    public static void Run(Action<bool,string> assert)
    {
        Viewmodel(assert);
        Viewports(assert);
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

        var main = Live();
        main.name = "Main Camera";
        main.depth = -1;
        main.clearFlags = CameraClearFlags.Skybox;
        main.cullingMask = -1;
        var overlay = Live();
        overlay.depth = 51;
        overlay.cullingMask = -1;
        var candidates = new[] { overlay, main };
        assert(CameraLifetime.PreferredMain(main), "Keep a tagged scene camera preferred");
        foreach (var flags in new[] { CameraClearFlags.Depth, CameraClearFlags.Nothing })
        {
            overlay.clearFlags = flags;
            overlay.name = "UICamera";
            assert(CameraLifetime.Fallback(candidates) == main, "Room wins over UICamera depth 51");
            overlay.name = "Effects";
            assert(CameraLifetime.Fallback(new[] { main, overlay }) == main &&
                   !CameraLifetime.PreferredMain(overlay), "Overlay clear mode loses regardless of tag or order");
            assert(CameraLifetime.Fallback(candidates, 1) == overlay, "Keep menu-only perspective fallback");
        }
        overlay.clearFlags = CameraClearFlags.Color;
        foreach (var name in new[] { "UICamera", "ui CAMERA", "HudCamera", "OverlayCamera" })
        {
            overlay.name = name;
            assert(CameraLifetime.Fallback(candidates) == main && !CameraLifetime.PreferredMain(overlay),
                   "Color-clearing UI name loses: " + name);
        }
        overlay.name = "Player";
        overlay.cullingMask = 1 << 5;
        assert(CameraLifetime.Fallback(candidates) == main, "UI-only layer loses independently of name");
        main.clearFlags = CameraClearFlags.Depth;
        assert(CameraLifetime.Fallback(candidates) == main, "Depth-only world beats UI-only color");
        main.clearFlags = CameraClearFlags.Skybox;
        overlay.cullingMask |= 1;
        assert(CameraLifetime.Fallback(candidates) == overlay, "Higher-depth scene wins with mixed layers");
        overlay.depth = main.depth;
        assert(CameraLifetime.Fallback(candidates) == overlay, "Equal scene depth keeps first camera");

        var offscreenMain = Live();
        offscreenMain.name = "MainCamera";
        offscreenMain.depth = 0;
        offscreenMain.clearFlags = CameraClearFlags.Skybox;
        offscreenMain.cullingMask = 0x48808317;
        offscreenMain.targetTexture = new RenderTexture { width = 1280, height = 720, created = true };
        assert(!CameraLifetime.DesktopCandidate(offscreenMain) && CameraLifetime.OffscreenSceneMain(offscreenMain),
            "Scene-sized offscreen Camera.main qualifies without changing DesktopCandidate");
        offscreenMain.targetTexture = new RenderTexture { width = 128, height = 128, created = true };
        assert(!CameraLifetime.OffscreenSceneMain(offscreenMain), "Tiny offscreen RT does not qualify as scene main");
        offscreenMain.targetTexture = new RenderTexture { width = 1280, height = 720, created = false };
        assert(!CameraLifetime.OffscreenSceneMain(offscreenMain), "Uncreated offscreen RT does not qualify as scene main");
        offscreenMain.targetTexture = new RenderTexture { width = 1280, height = 720, created = true };
        offscreenMain.clearFlags = CameraClearFlags.Depth;
        assert(!CameraLifetime.OffscreenSceneMain(offscreenMain), "Depth-only offscreen camera does not qualify as scene main");
        offscreenMain.clearFlags = CameraClearFlags.Skybox;
        offscreenMain.name = "UICamera";
        assert(!CameraLifetime.OffscreenSceneMain(offscreenMain), "Offscreen UI camera does not qualify as scene main");

        offscreenMain.name = "MainCamera";
        var desktopScene = Live();
        desktopScene.name = "SceneCamera";
        desktopScene.clearFlags = CameraClearFlags.Skybox;
        desktopScene.cullingMask = -1;
        var mixed = new[] { desktopScene, overlay };
        assert(CameraLifetime.SelectAutomatic(offscreenMain, mixed, mixed.Length, true) == offscreenMain,
            "OpenVR route selects scene-sized offscreen Camera.main");
        assert(CameraLifetime.SelectAutomatic(offscreenMain, mixed, mixed.Length, false) == desktopScene,
            "OpenXR and V5 routes fall back to a desktop camera when Camera.main is offscreen");

        using (var cachedLifetime = new CameraLifetime(new RenderActivity()))
        {
            var steady = Live();
            steady.name = "Main Camera";
            steady.clearFlags = CameraClearFlags.Skybox;
            steady.cullingMask = -1;
            cachedLifetime.Select(steady);
            int nameQueries = steady.NameQueries;
            assert(cachedLifetime.MatchesSelectedMain(steady, true) && steady.NameQueries == nameQueries,
                "Steady-state main-camera check avoids recurring Unity name reads");
            steady.clearFlags = CameraClearFlags.Depth;
            assert(!cachedLifetime.MatchesSelectedMain(steady, true),
                "Cached name check still reacts to mutable clearFlags changes");
            steady.clearFlags = CameraClearFlags.Skybox;
            steady.cullingMask = 1 << 5;
            assert(!cachedLifetime.MatchesSelectedMain(steady, true),
                "Cached name check still reacts to mutable cullingMask changes");
            steady.cullingMask = -1;
            steady.targetTexture = new RenderTexture { width = 1280, height = 720, created = true };
            assert(cachedLifetime.MatchesSelectedMain(steady, true) && !cachedLifetime.MatchesSelectedMain(steady, false),
                "Cached main-camera check honors route offscreen target policy");
        }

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
        Series.Check(assert, "Continuous camera submission", 1, 17,
                     i => lifetime.Submitted(token, i * .125));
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
