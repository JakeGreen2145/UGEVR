using System;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    static class Screen { public const int width=1920,height=1080; }
    static class Graphics
    {
        public static RenderTexture Source,Destination;
        public static Action<RenderTexture,RenderTexture,Vector2,Vector2> OnBlit;
        public static Action<RenderTexture,RenderTexture> OnCopy;
        public static Action<RenderTexture,RenderTexture,int,int,int,int> OnCopyRegion;
        public static void CopyTexture(RenderTexture source,RenderTexture destination) { OnCopy?.Invoke(source,destination); }
        public static void CopyTexture(RenderTexture source,int element,int mip,int x,int y,int width,int height,
            RenderTexture destination,int targetElement,int targetMip,int targetX,int targetY)
        {
            if (element!=0 || mip!=0 || targetElement!=0 || targetMip!=0 || x!=targetX || y!=targetY)
                throw new InvalidOperationException("Unexpected panel copy route.");
            OnCopyRegion?.Invoke(source,destination,x,y,width,height);
        }
        public static void Blit(RenderTexture source,RenderTexture destination,Vector2 scale,Vector2 offset)
        {
            OnBlit?.Invoke(source,destination,scale,offset);
            Source=source;
            Destination=destination;
        }
    }
}

internal static class DesktopRenderSuppressionChecks
{
    internal static void PortalStack(Action<bool,string> check)
    {
        var previous = GraphicsSettings.currentRenderPipeline;
        try
        {
            var asset = GraphicsSettings.currentRenderPipeline = new UniversalRenderPipelineAsset();
            var scene = Live();
            scene.transform.rotation = new Quaternion(0, 0, 0, 1);
            var child = Live();
            child.nearClipPlane = .05f;
            child.farClipPlane = 5;
            child.depth = 1;
            child.clearFlags = CameraClearFlags.Depth;
            child.cullingMask = 32;
            child.transform.parent = scene.transform;
            child.transform.localRotation = new Quaternion(0, 0, 0, 1);
            var data = new UrpData();
            data.cameraStack.Add(child);
            scene.AttachedComponents = new Component[] { data };
            child.AttachedComponents = new Component[] { new UrpData { renderType = CameraRole.Overlay } };
            using var urp = new UniversalCameraPass(typeof(UrpData).AssemblyQualifiedName,
                asset.GetType().FullName, typeof(PipelineEvents));
            var target = new RenderTexture();
            var portal = new PortalModeHost(2, 1, 2, false);
            var head = new RigidPose(default, Orientation.Identity);
            portal.Track(head, 1);
            int draws = 0;
            scene.RenderAction = () =>
            {
                check(child.targetTexture == target && scene.targetTexture == target &&
                    Math.Abs(child.projectionMatrix[0, 2] - scene.projectionMatrix[0, 2]) < 1e-6 &&
                    child.projectionMatrix[2, 3] != scene.projectionMatrix[2, 3],
                    "Portal URP overlay uses the off-axis parent view and its own clips");
                PipelineEvents.Draw(scene);
                PipelineEvents.Draw(child);
                ++draws;
            };
            for (int i = 0; i < 2; ++i)
            {
                var offset = new RigidPose(new Position(i == 0 ? -.03 : .03, 0, 0), Orientation.Identity);
                check(portal.TryEye(head, offset, .1, 100, out var eye), "Portal stack eye exists");
                portal.RenderEye(scene, target, eye, 1, CameraCurrentScope.Disabled, i, urp, asset, child);
                check(scene.targetTexture == null && child.targetTexture == null && child.AutomaticView,
                    "Portal URP restores both cameras between eyes");
            }
            check(draws == 2, "Portal URP draws each eye once");
        }
        finally { GraphicsSettings.currentRenderPipeline = previous; }
    }

    static Camera Live()
    {
        var camera=new Camera {enabled=true,cullingMask=27,clearFlags=CameraClearFlags.Skybox};
        camera.gameObject.scene=new Scene {handle=12,Valid=true,isLoaded=true};
        return camera;
    }

    static void Configuration(Action<bool,string> check)
    {
        bool? configured=null;
        bool Read(string section,string key,bool fallback,string description)
        {
            check(section=="Rendering" && key=="SuppressRedundantDesktopRender" && fallback,
                "all routes bind the same default-on rendering setting");
            return configured ?? fallback;
        }
        var source=Live();
        source.cullingMask=0;
        var desktop=DesktopRenderSuppression.Bind(Read);
        desktop.AfterPair(source,1,1);
        desktop.BeforeDesktop(source,false);
        check(!source.enabled,"default suppression skips even a camera with zero scene layers");
        desktop.Restore();
        configured=false;
        check(DesktopRenderSuppression.Bind(Read)==null && source.enabled && source.cullingMask==0,
            "explicit plugin false installs no suppression");
        check(DesktopRenderSuppression.Bind(Read,true)!=null,"explicit profile true overrides plugin false");
        configured=true;
        check(DesktopRenderSuppression.Bind(Read,false)==null,"profile false overrides plugin true");
        string spectator=Environment.GetEnvironmentVariable(SpectatorSettings.EnvironmentKey);
        string key=SpectatorSettings.SuppressionEnvironmentKey;
        string previous=Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(SpectatorSettings.EnvironmentKey,"off");
            Environment.SetEnvironmentVariable(key,null);
            var session=new InjectorSession(Guid.NewGuid().ToString(),System.IO.Path.GetTempPath(),123);
            check(session.ApplyStartupDesktopSuppression()==false && session.SpectatorMode=="off" && session.DesktopSuppressionOverride==null,
                "legacy spectator-off profile keeps normal desktop draws without inventing a saved override");
            Environment.SetEnvironmentVariable(key,"true");
            check(session.ApplyStartupDesktopSuppression()==true,"explicit override takes precedence over spectator-off fallback");
            Environment.SetEnvironmentVariable(key,"false");
            check(new InjectorSession(null,null,123).ApplyStartupDesktopSuppression()==null,
                "standalone injector ignores inherited profile opt-out");
        }
        finally
        {
            Environment.SetEnvironmentVariable(key,previous);
            Environment.SetEnvironmentVariable(SpectatorSettings.EnvironmentKey,spectator);
        }
    }

    static void V5Checks(Action<bool,string> check)
    {
        int sync=2, cap=45;
        var pacing=new RuntimePacing(0,()=>cap,v=>cap=v,()=>sync,v=>sync=v);
        var desktop=new DesktopRenderSuppression();
        var source=Live();
        void Tick(bool retired,bool submitting,Camera selected)
        {
            desktop.BeforeUpdate();
            check(source.enabled && source.cullingMask==27 && source.clearFlags==CameraClearFlags.Skybox,
                "V5 restores desktop before the hidden camera copies it");
            pacing.Observe();
            V5Presentation.AfterTick(pacing,desktop,retired,submitting,source,1,1);
            check(source.enabled,"V5 leaves the source enabled through LateUpdate");
            desktop.BeforeDesktop(selected,false);
        }
        Tick(false,true,source);
        check(cap==45 && sync==2 && source.enabled && source.cullingMask==27,"V5 waits for a completed pair");
        Tick(true,true,source);
        check(cap==-1 && sync==0 && !source.enabled && source.cullingMask==27 && source.clearFlags==CameraClearFlags.Skybox,
            "V5 releases desktop pacing and suppresses one scene pass");
        Tick(false,true,source);
        check(cap==-1 && sync==0 && source.enabled && source.cullingMask==27,"V5 pending fence cannot repeat a desktop skip");
        Tick(true,false,source);
        check(cap==45 && sync==2 && source.enabled && source.cullingMask==27,"V5 reset or no-view tick suspends overrides");
        Tick(true,true,Live());
        check(source.enabled && source.cullingMask==27 && !desktop.Pending,"V5 camera change cancels suppression");
        cap=72;
        Tick(true,true,source);
        check(cap==72 && sync==2,"V5 yields to a foreign frame cap");
        desktop.Restore();
        pacing.Disable();
        check(source.enabled && source.cullingMask==27 && source.clearFlags==CameraClearFlags.Skybox && cap==72 && sync==2,
            "V5 stop restores the desktop and preserves a foreign cap");
    }

    enum CameraRole { Base, Overlay }

    sealed class UrpData : Component
    {
        public bool m_RenderShadows = true;
        public object motionHistory = new object();
        public CameraRole renderType { get; set; }
        public bool renderPostProcessing => false;
        public bool clearDepth => true;
        public System.Collections.Generic.List<Camera> cameraStack { get; } = new();
    }

    sealed class HdData : Component
    {
        public enum Mode { None, TemporalAntialiasing, Other }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender => false;
        public bool hasPersistentHistory = false, allowDynamicResolution = false, fullscreenPassthrough = false;
        public int taaSharpenStrength = 1, stopNaNs = 2, SMAAQuality = 3, flipYMode = 4, invertFaceCulling = 5, probeLayerMask = 6;
        public void CopyTo(HdData destination) { }
    }

    static class PipelineEvents
    {
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering, endCameraRendering;
        public static void Draw(Camera camera)
        {
            beginCameraRendering?.Invoke(default, camera);
            endCameraRendering?.Invoke(default, camera);
        }
    }

    sealed class UniversalRenderPipelineAsset { }

    static void Set(object pass,string field,object value)
    {
        pass.GetType().GetField(field,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(pass,value);
    }

    static void Srp(Action<bool,string> check)
    {
        var previous=GraphicsSettings.currentRenderPipeline;
        try
        {
            var pipeline=GraphicsSettings.currentRenderPipeline=new UniversalRenderPipelineAsset();
            var scene=Live();
            var overlay=Live();
            overlay.depth=1;
            overlay.clearFlags=CameraClearFlags.Depth;
            overlay.cullingMask=32;
            overlay.transform.parent=scene.transform;
            overlay.transform.localRotation=new Quaternion(0,0,0,1);
            var data = new UrpData();
            var stack = data.cameraStack;
            stack.Add(overlay);
            scene.AttachedComponents = new Component[] { data };
            overlay.AttachedComponents = new Component[] { new UrpData { renderType = CameraRole.Overlay } };
            var urp = new UniversalCameraPass(typeof(UrpData).AssemblyQualifiedName,
                pipeline.GetType().FullName, typeof(PipelineEvents));
            var config = new SrpCoordinatorConfig(true, false, false, false, enableOverlayStackStereo: true);
            var bindings = new SrpBindingTargets { GraphicsSettingsType = typeof(GraphicsSettings), CameraType = typeof(Camera) };
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(config, bindings,
                cameraStackClassifier: urp.Stack))
            {
                var target = new RenderTexture();
                var projection = new Matrix4x4 { Marker = 81 };
                var desktop = overlay.rect;
                overlay.projectionMatrix = new Matrix4x4 { Marker = 63 };
                overlay.cullingMatrix = new Matrix4x4 { Marker = 42 };
                scene.rect = new Rect(0, 0, 1, 1);
                var executor = default(StereoFrameExecutor);
                bool cancel = false;
                scene.RenderAction = () =>
                {
                    if (overlay.targetTexture != target || !overlay.AutomaticCulling || overlay.projectionMatrix.Marker != 81 ||
                        overlay.worldToCameraMatrix.Marker != scene.worldToCameraMatrix.Marker || !host.HasActiveOverlayStackStereo)
                        throw new Exception("URP drew an unprepared child");
                    PipelineEvents.Draw(scene);
                    if (cancel)
                    {
                        executor.Dispose();
                        if (!Restored()) throw new Exception("Eye teardown left an overlay borrowed");
                    }
                    PipelineEvents.Draw(overlay);
                };
                void Render(int frame)
                {
                    Time.frameCount = frame;
                    executor = new StereoFrameExecutor(host, scene, default, default, default, default);
                    scene.targetTexture = target;
                    try { urp.RenderEye(scene, null, pipeline, 0, executor, default, default, overlay, projection); }
                    finally { executor.Dispose(); scene.targetTexture = null; }
                }
                bool Restored() => !host.HasActiveOverlayStackStereo && overlay.targetTexture == null &&
                    overlay.AutomaticView && overlay.projectionMatrix.Marker == 63 && overlay.cullingMatrix.Marker == 42 &&
                    UnityValue.Same(overlay.rect, desktop);
                for (int frame = 1; frame <= 10; ++frame) Render(frame);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int frame = 11; frame <= 1010; ++frame) Render(frame);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                check(allocated == 0 && host.OverlayStereoScopesApplied == 1010 && Restored(),
                    "URP aligned child borrows once per eye, restores desktop state and allocated " + allocated + " bytes");
                cancel = true;
                bool rejected = false;
                try { Render(1011); } catch (InvalidOperationException) { rejected = true; }
                check(rejected && Restored(), "Revoking the URP eye inside a callback restores the child and rejects the draw");
                scene.RenderAction = () => { PipelineEvents.Draw(scene); PipelineEvents.Draw(overlay); };
                scene.targetTexture = target;
                urp.RenderStack(scene, null, pipeline, overlay, projection);
                check(Restored(), "URP stack works without the opt-in coordinator");
                overlay.ProjectionSetter = matrix =>
                {
                    if (matrix.Marker == 81) scene.worldToCameraMatrix = new Matrix4x4 { Marker = 91 };
                };
                rejected = false;
                try { urp.RenderStack(scene, null, pipeline, overlay, projection); }
                catch (InvalidOperationException) { rejected = true; }
                check(rejected && Restored(), "Reject a base view changed while applying the child projection");
                overlay.ProjectionSetter = null;
                scene.ResetWorldToCameraMatrix();
                scene.targetTexture = null;
                scene.RenderAction = null;
                overlay.ResetProjectionMatrix();
                overlay.ResetCullingMatrix();
            }
            var scope=new DesktopRenderSuppression();
            void Borrow(ISrpDesktopPass pass,Camera child=null,ulong session=1)
            {
                scope.AfterPair(scene,1,session,pass,pipeline,child);
                scope.BeforeDesktop(scene,false);
            }
            Borrow(urp,overlay);
            check(!scene.enabled && overlay.cullingMask==32 && overlay.enabled &&
                overlay.clearFlags==CameraClearFlags.Depth && overlay.targetTexture==null &&
                stack.Count==1 && stack[0]==overlay,"URP suppresses base draws without borrowing a shared overlay");
            scope.BeforeUpdate();
            scope.BeforeDesktop(scene,false);
            check(scene.enabled && scene.cullingMask==27 && scene.clearFlags==CameraClearFlags.Skybox &&
                overlay.cullingMask==32 && overlay.clearFlags==CameraClearFlags.Depth && stack[0]==overlay,
                "URP restores only the base after missed end of frame and cannot replay a borrow");
            stack.Clear();
            var privateViews = new[] { Live(), Live() };
            var privateData = new[] { new UrpData(), new UrpData() };
            var motionTargets = new[] { new RenderTexture(), new RenderTexture() };
            for (int i = 0; i < 2; ++i)
            {
                privateViews[i].enabled = false;
                privateViews[i].AttachedComponents = new Component[] { privateData[i] };
            }
            void MotionPair(SrpCameraPass pass)
            {
                for (int i = 0; i < 2; ++i)
                {
                    scene.targetTexture = motionTargets[i];
                    var view = privateViews[i];
                    view.CopyFrom(scene);
                    var actual = pass.RenderEye(scene, null, pipeline, i, default, default, scene.projectionMatrix,
                        predicted: view, requestMotion: true);
                    if (actual == scene || actual.enabled || (pass == urp && actual != view) ||
                        (actual.depthTextureMode & DepthTextureMode.MotionVectors) == 0 ||
                        !UnityValue.ExactFiniteMatrixEqual(actual.nonJitteredProjectionMatrix, scene.projectionMatrix))
                        throw new Exception("Motion requested on wrong camera");
                }
                scene.targetTexture = null;
            }
            void MeasureMotion(SrpCameraPass pass)
            {
                Camera.PipelineRender = PipelineEvents.Draw;
                try
                {
                    for (int i = 0; i < 20; ++i) MotionPair(pass);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 1000; ++i) MotionPair(pass);
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    check(bytes == 0, pass.Pipeline + " motion camera pairs allocated " + bytes + " bytes");
                }
                finally { Camera.PipelineRender = null; }
            }
            data.m_RenderShadows = false;
            MeasureMotion(urp);
            check(!privateData[0].m_RenderShadows && !privateData[1].m_RenderShadows &&
                privateData[0].motionHistory != privateData[1].motionHistory &&
                privateData[0].motionHistory != data.motionHistory && scene.depthTextureMode == DepthTextureMode.None,
                "URP copies settings while preserving separate eye histories and desktop flags");
            Borrow(urp,overlay);
            check(scene.enabled && scene.cullingMask==27 && !scope.Pending,"URP rejects changed stack");
            Borrow(urp);
            check(!scene.enabled,"URP base without stack");
            scope.Restore();
            GraphicsSettings.currentRenderPipeline=new object();
            Borrow(urp);
            check(scene.enabled && scene.cullingMask==27,"asset replacement cancels pending SRP borrow");
            GraphicsSettings.currentRenderPipeline=pipeline;
            scope.AfterPair(scene,1,1);
            scope.BeforeDesktop(scene,false);
            check(scene.enabled && scene.cullingMask==27,"unknown SRP never falls through to Built-in");
            var hd = new HighDefinitionCameraPass(typeof(HdData).AssemblyQualifiedName,
                pipeline.GetType().FullName, typeof(PipelineEvents));
            var hdData = new HdData();
            scene.AttachedComponents = new Component[] { hdData };
            var eyes = (Camera[])typeof(HighDefinitionCameraPass).GetField("eyes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(hd);
            MeasureMotion(hd);
            check(eyes[0] && eyes[1] && eyes[0] != eyes[1] && eyes[0] != scene && eyes[1] != scene,
                "HDRP motion uses both private history cameras");
            hd.Dispose();
            var left = new RenderTexture();
            var right = new RenderTexture();
            var predicted = Live();
            void Draw(int i)
            {
                scene.targetTexture = i == 0 ? left : right;
                predicted.CopyFrom(scene);
                try { hd.RenderEye(scene, null, pipeline, i, default, default, scene.projectionMatrix, predicted: predicted); }
                finally { scene.targetTexture = null; }
            }
            Camera.PipelineRender = PipelineEvents.Draw;
            try
            {
                hdData.antialiasing = HdData.Mode.Other;
                bool rejected = false;
                try { Draw(0); } catch (InvalidOperationException) { rejected = true; }
                check(rejected && eyes[0] == null, "HDRP rejects unsupported anti-aliasing before borrowing a camera");
                hdData.antialiasing = HdData.Mode.None;
                Draw(0);
                Draw(1);
                check(eyes[0] != eyes[1] && !eyes[0].targetTexture && !eyes[1].targetTexture,
                    "HDRP rendered separate private eyes and released both targets");
                Camera.PipelineRender = camera => { predicted.targetTexture = null; PipelineEvents.Draw(camera); };
                rejected = false;
                try { Draw(0); } catch (InvalidOperationException) { rejected = true; }
                check(rejected && eyes[0] == null && eyes[1] == null, "Prediction changed during HDRP draw retires both histories");
                Camera.PipelineRender = PipelineEvents.Draw;
                Draw(0);
                Draw(1);
            }
            finally { Camera.PipelineRender = null; }
            Borrow(hd);
            check(!scene.enabled && !eyes[0].enabled && !eyes[1].enabled &&
                eyes[0].cullingMask==27 && eyes[1].cullingMask==27,"HDRP borrows only desktop owner");
            eyes[0].cullingMask=41;
            eyes[1].clearFlags=CameraClearFlags.Depth;
            scope.BeforeUpdate();
            check(scene.enabled && scene.cullingMask==27 && scene.clearFlags==CameraClearFlags.Skybox &&
                eyes[0].cullingMask==41 && eyes[1].clearFlags==CameraClearFlags.Depth &&
                !eyes[0].enabled && !eyes[1].enabled,"HDRP restore never writes either private history camera");
            Borrow(hd);
            scene.enabled=true;
            scope.Restore();
            Borrow(hd);
            check(scene.enabled,"HDRP foreign re-enable yields for this selection");
            eyes[1].enabled=true;
            Borrow(hd,null,2);
            check(scene.enabled,"HDRP rejects lost private eye ownership");
            eyes[1].enabled=false;
            Borrow(hd,null,2);
            scene.EnabledSetter=()=>throw new InvalidOperationException("SRP enable fault");
            bool fault=false;
            try { scope.Restore(); }
            catch(InvalidOperationException ex) when(ex.Message=="SRP enable fault") { fault=true; }
            scene.EnabledSetter=null;
            scope.Restore();
            check(fault && scene.enabled && scene.clearFlags==CameraClearFlags.Skybox && eyes[1].cullingMask==27,
                "HDRP restore fault restores enabled state and leaves histories alone");
            var targets = (RenderTexture[])typeof(HighDefinitionCameraPass).GetField("targets", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(hd);
            var historyType=typeof(HighDefinitionCameraPass).GetNestedType("TemporalHistory",BindingFlags.NonPublic);
            var history=RuntimeHelpers.GetUninitializedObject(historyType);
            Set(history,"written",new[]{new object(),new object()});
            Set(history,"lastFrame",new[]{Time.frameCount-1,Time.frameCount-1});
            Set(hd,"temporal",history);
            hd.ResetHistoryOnFrameGap=true;
            hd.SelectPair(left,right);
            check(eyes[0]!=null && eyes[1]!=null,"contiguous TAA frame needs no reset field");
            Set(history,"lastFrame",new[]{Time.frameCount-3,Time.frameCount-3});
            hd.SelectPair(left,right);
            check(eyes[0]==null && eyes[1]==null && scene.enabled,"missing reset field on gap retires both private eyes before rendering");
            eyes[0]=Live();
            eyes[1]=Live();
            targets[0]=left;
            targets[1]=right;
            hd.SelectPair(left,new RenderTexture());
            check(eyes[0]==null && eyes[1]==null,"right-only target replacement starts fresh before left eye");
            eyes[0]=Live();
            eyes[1]=Live();
            Set(hd,"temporal",history);
            Set(history,"lastFrame",new[]{Time.frameCount-1,Time.frameCount-2});
            hd.ResetHistoryOnFrameGap=false;
            hd.SelectPair(left,right);
            check(eyes[0]==null && eyes[1]==null,"aborted HDRP pair retires both histories even without gap resets");
            scene.cullingMask=27;
            scene.AttachedComponents = new Component[] { data };
            stack.Add(overlay);
            Borrow(urp,overlay,3);
            scope.Restore();
            long before=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1000;i++) { Borrow(urp,overlay,3); scope.Restore(); }
            long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
            check(bytes==0,"URP desktop stack steady state allocated "+bytes+" bytes");
        }
        finally { GraphicsSettings.currentRenderPipeline=previous; }
    }

    sealed class DesktopOverride : IDesktopOverride
    {
        public Camera Owned;
        public int Draws;
        public void BeforeDesktop(Camera camera) { Owned=camera; Draws++; }
        public void Restore() { Owned=null; }
    }

    static void FrameOverride(Action<bool,string> check)
    {
        var source=Live();
        var other=Live();
        var render=new DesktopOverride();
        var scope=new DesktopRenderSuppression { Override=render };
        scope.BeforeDesktop(source,false);
        scope.AfterPair(source,1,1);
        scope.BeforeDesktop(other,false);
        scope.AfterPair(source,1,1);
        scope.BeforeDesktop(source,true);
        check(render.Draws==0,"Frame waits for a completed pair on the same stereo camera");
        scope.AfterPair(source,1,1);
        scope.BeforeUpdate();
        scope.BeforeDesktop(source,false);
        scope.BeforeDesktop(source,false);
        check(render.Owned==source && render.Draws==1 && source.cullingMask==27,
            "one Frame override per completed pair with the original culling mask");
        scope.BeforeUpdate();
        check(render.Owned==null,"Frame releases the render callback even when end of frame was skipped");
        scope.AfterPair(source,1,1);
        scope.BeforeDesktop(source,false);
        scope.SetPaused(true);
        check(render.Draws==2 && render.Owned==null,"pause restores the Frame desktop callback");
    }

    public static void Run(Action<bool,string> check)
    {
        Configuration(check);
        FrameOverride(check);
        V5Checks(check);
        Srp(check);
        using var lifetime=new CameraLifetime(new RenderActivity());
        var suppression=new DesktopRenderSuppression();
        lifetime.Releasing+=suppression.Restore;
        var camera=Live();
        var other=Live();
        bool Original() => camera.enabled && camera.cullingMask==27 && camera.clearFlags==CameraClearFlags.Skybox;
        void Arm(ulong session=1) => suppression.AfterPair(camera,lifetime.Select(camera),session);
        void Acquire(ulong session=1)
        {
            Arm(session);
            suppression.BeforeUpdate();
            check(Original(),"game updates see original camera");
            suppression.BeforeDesktop(camera,false);
            check(!camera.enabled && !CameraLifetime.DesktopCandidate(camera) && camera.targetTexture==null &&
                camera.cullingMask==27 && camera.clearFlags==CameraClearFlags.Skybox,
                "disable the automatic pass while retaining the scene settings");
        }

        Acquire();
        suppression.BeforeUpdate();
        check(Original() && !suppression.Pending,"missing end-of-frame callback cannot hold camera across updates");
        suppression.BeforeDesktop(camera,false);
        check(Original(),"no new pair after a skipped callback leaves desktop draws enabled");
        Acquire();
        suppression.SetPaused(true);
        check(Original(),"pause restores an already suppressed desktop immediately");
        Arm();
        suppression.SetPaused(false);
        suppression.BeforeDesktop(camera,false);
        check(Original() && !suppression.Pending,"resume cannot consume a pair rendered while paused");
        Arm();
        float scale=Time.timeScale;
        try { Time.timeScale=0; suppression.BeforeDesktop(camera,false); }
        finally { Time.timeScale=scale; }
        check(Original() && !suppression.Pending,"game pause cancels pending desktop skip");
        Acquire();
        suppression.Restore();
        int draws=0;
        camera.RenderAction=()=>{ ++draws; check(Original(),"both eyes and flat capture see original scene"); };
        using(new CameraState(camera))
        {
            camera.Render();
            camera.Render();
        }
        Acquire();
        suppression.Restore();
        suppression.BeforeDesktop(camera,false);
        check(Original(),"missed pair or tracking pause cannot replay suppression");
        Arm();
        suppression.Restore();
        check(!suppression.Pending && Original(),"drain cancels pending desktop pass");
        Arm();
        suppression.BeforeDesktop(other,false);
        check(Original() && other.cullingMask==27,"selection changed before automatic pass");
        Arm();
        suppression.BeforeDesktop(camera,true);
        using(var current=new CameraCurrentScope(camera,false))
            FlatDisplayCapture.Render(camera,new RenderTexture(),null,default,current);
        check(draws==3 && Original(),"flat transition leaves automatic and borrowed scene available");

        Acquire();
        suppression.Restore();
        var left=new RenderTexture {width=512,height=512};
        var right=new RenderTexture {width=512,height=512};
        Camera.main=camera;
        try
        {
            var spectator=new SpectatorOutput();
            ulong frame=0;
            foreach(var eye in new[]{SpectatorEye.Left,SpectatorEye.Right})
            {
                var result=spectator.Present(1,1,++frame,left,right,eye,SpectatorSource.Upright);
                check(result.Status==SpectatorStatus.BlitIssued && Graphics.Source==(eye==SpectatorEye.Left?left:right) &&
                    Graphics.Destination==null && draws==3 && Original() && camera.targetTexture==null,
                    "spectator blits submitted "+eye+" eye to the backbuffer after the camera is restored");
            }
        }
        finally { Camera.main=null; Graphics.Source=Graphics.Destination=null; }
        Acquire();
        lifetime.Select(other);
        check(Original(),"switch releases outgoing camera immediately");
        Arm();
        camera.enabled=false;
        suppression.BeforeDesktop(other,false);
        check(!camera.enabled,"camera disabled by the game stays off");
        camera.enabled=true;
        Arm();
        check(!suppression.Pending,"game disable before desktop yields for this selection and generation");
        lifetime.Clear();
        Acquire();
        SceneManager.Unload(camera.gameObject.scene);
        check(Original(),"scene unload releases borrow synchronously");
        Acquire();
        SceneManager.ChangeActive(camera.gameObject.scene,default);
        check(Original(),"active scene change releases persistent camera");

        Acquire();
        camera.enabled=true;
        suppression.Restore();
        Arm();
        check(!suppression.Pending && Original(),"foreign re-enable yields for this selection and generation");
        Acquire(2);
        suppression.Restore();
        lifetime.Clear();
        Acquire();
        camera.Destroyed=true;
        check(lifetime.TakeLoss(),"destroyed camera drops ownership");
        camera=Live();
        Acquire();
        lifetime.Dispose();
        check(Original(),"shutdown restores active desktop borrow");

        using var offscreenLifetime=new CameraLifetime(new RenderActivity());
        var offscreenSuppression=new DesktopRenderSuppression();
        var offscreenMain=Live();
        offscreenMain.name="MainCamera";
        offscreenMain.cullingMask=0x48808317;
        offscreenMain.clearFlags=CameraClearFlags.Skybox;
        var composition=new RenderTexture { width=1280, height=720, created=true };
        offscreenMain.targetTexture=composition;
        long offscreenToken=offscreenLifetime.Select(offscreenMain);
        check(CameraLifetime.OffscreenSceneMain(offscreenMain),"offscreen main remains eligible for stereo");
        offscreenSuppression.AfterPair(offscreenMain,offscreenToken,1);
        offscreenSuppression.BeforeDesktop(offscreenMain,false);
        check(offscreenMain.enabled && offscreenMain.cullingMask==0x48808317 && offscreenMain.clearFlags==CameraClearFlags.Skybox &&
            offscreenMain.targetTexture==composition && !offscreenSuppression.Pending,
            "offscreen main keeps rendering its downstream composition input");
        offscreenMain.targetTexture=null;
        offscreenSuppression.AfterPair(offscreenMain,offscreenToken,1);
        offscreenMain.targetTexture=composition;
        offscreenSuppression.BeforeDesktop(offscreenMain,false);
        check(offscreenMain.enabled && offscreenMain.cullingMask==0x48808317,"late offscreen redirect cancels pending skip");
        offscreenMain.targetTexture=null;
        offscreenSuppression.AfterPair(offscreenMain,offscreenToken,1);
        offscreenSuppression.BeforeDesktop(offscreenMain,false);
        check(!offscreenMain.enabled,"same main can be suppressed while targeting desktop");
        offscreenMain.targetTexture=composition;
        offscreenMain.cullingMask=13;
        offscreenSuppression.Restore();
        check(offscreenMain.enabled && offscreenMain.cullingMask==13 && offscreenMain.clearFlags==CameraClearFlags.Skybox &&
            offscreenMain.targetTexture==composition,"offscreen switch preserves game settings and restores enabled");
        using var faultLifetime=new CameraLifetime(new RenderActivity());
        var faultSuppression=new DesktopRenderSuppression();
        var faultCamera=Live();
        long faultToken=faultLifetime.Select(faultCamera);
        faultSuppression.AfterPair(faultCamera,faultToken,1);
        faultSuppression.BeforeDesktop(faultCamera,false);
        faultCamera.EnabledSetter=()=>{ faultCamera.EnabledSetter=null; throw new InvalidOperationException("transient"); };
        bool threw=false;
        try { faultSuppression.Restore(); }
        catch(InvalidOperationException error) when(error.Message=="transient") { threw=true; }
        check(threw && faultCamera.enabled,"transient restore fault cannot strand a disabled camera");
        faultSuppression.AfterPair(faultCamera,faultToken,1);
        check(!faultSuppression.Pending,"restore fault yields for the selection");

        // Regression (R1 P1 #3): persistent double-throw during Restore() must NOT drop ownership;
        // subsequent lifecycle callbacks (e.g. pause / disable / shutdown) must still recover enabled=true.
        using var persistLifetime=new CameraLifetime(new RenderActivity());
        var persistSuppression=new DesktopRenderSuppression();
        var persistCamera=Live();
        long persistToken=persistLifetime.Select(persistCamera);
        persistSuppression.AfterPair(persistCamera,persistToken,1);
        persistSuppression.BeforeDesktop(persistCamera,false);
        check(!persistCamera.enabled,"camera disabled before persistent fault test");
        int setterCalls=0;
        persistCamera.EnabledSetter=()=>{ ++setterCalls; throw new InvalidOperationException("persistent"); };
        bool persistThrew=false;
        try { persistSuppression.Restore(); }
        catch(InvalidOperationException error) when(error.Message=="persistent") { persistThrew=true; }
        check(persistThrew && !persistCamera.enabled && setterCalls==2,
            "persistent fault bounds retries per Restore() call without clearing ownership");
        // Next lifecycle callback once the transient Unity fault clears must still restore enabled=true.
        persistCamera.EnabledSetter=null;
        persistSuppression.SetPaused(true);
        check(persistCamera.enabled,"retained ownership restores disabled camera on subsequent lifecycle callback");
        persistSuppression.SetPaused(false);
        persistSuppression.AfterPair(persistCamera,persistToken,1);
        check(!persistSuppression.Pending,"persistent fault stays yielded for the selection after recovery");

        // Regression (R1 P1 #2): legacy runtime fallback must NEVER subscribe to Canvas.willRenderCanvases
        // (which Canvas.ForceUpdateCanvases fires synchronously during gameplay Update), and must pair
        // Application.onBeforeRender strictly with OpenVR EndFrames WaitForEndOfFrame restoration.
        string runtimePath=System.IO.Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","Injector.Runtime.cs");
        if(System.IO.File.Exists(runtimePath))
        {
            string runtimeSource=System.IO.File.ReadAllText(runtimePath);
            check(!runtimeSource.Contains("willRenderCanvases") &&
                runtimeSource.Contains("Application.onBeforeRender += SuppressDesktopAfterLateUpdate") &&
                runtimeSource.Contains("(!desktopLoopInstalled && !endFramesRunning)") &&
                runtimeSource.Contains("RestoreDesktopBeforeGameplay();"),
                "legacy desktop suppression avoids Canvas.willRenderCanvases and pairs Application.onBeforeRender with EndFrames restoration");
        }
    }
}
