using System;
using Ugevr;
using UnityEngine;

namespace UnityEngine.UI
{
    public sealed class CanvasScaler : Component
    {
        public bool enabled => true;
        public string uiScaleMode => "ScaleWithScreenSize";
        public string referenceResolution => "(1920, 1080)";
        public string screenMatchMode => "MatchWidthOrHeight";
        public float matchWidthOrHeight => .5f;
        public float scaleFactor {get;set;}=1;
        public float referencePixelsPerUnit => 100;
        public float dynamicPixelsPerUnit => 1;
    }
    public sealed class GraphicRaycaster : Component
    {
        public bool enabled => true;
        public bool ignoreReversedGraphics => true;
        public string blockingObjects => "None";
        public string blockingMask => throw new InvalidOperationException();
        public Camera eventCamera {get;set;}
    }
}

static class OverlayPairPreparationChecks
{
    // Controlled translation coupling only. Native RectTransform layout,
    // matrices, Camera.Render and game callbacks are not reproduced here.
    sealed class Child : RectTransform
    {
        public override Vector3 position
        {
            get {var p=parent.position;var l=localPosition;return new Vector3(p.x+l.x,p.y+l.y,p.z+l.z);}
            set {var p=parent.position;localPosition=new Vector3(value.x-p.x,value.y-p.y,value.z-p.z);}
        }
    }
    sealed class Clip : IPanelClipAccess
    {
        public int Captures,Enables,Disables;public bool Active;
        readonly object token=new object();
        public bool InheritedAlphaAvailable {get {return false;}}
        public bool SoftnessAvailable {get {return false;}}
        public PanelClipSnapshot Capture(bool borrowed)
        {
            ++Captures;
            return new PanelClipSnapshot {Inventory=new[]{token},RootPlacement=new[]{borrowed?1f:0f},Nodes=new[]{new PanelClipNode {
                Renderer=token,Root=token,Parent=token,Graphic=token,ChildRect=token,RendererObject=token,
                RendererId=1,RootId=1,ParentId=1,GraphicId=1,ChildRectId=1,RendererObjectId=1,CanonicalGraphic="Image",
                Panel=new Rect(0,0,100,50),ConvertedPanel=new Rect(0,0,100,50),Child=new Rect(0,0,10,10),
                Clip=Active,Color=new Color {a=1},Alpha=1,Materials=new[]{token},Shaders=new[]{token},PopMaterials=new object[0],
                MaterialIds=new[]{1},ShaderIds=new[]{1},PopMaterialIds=new int[0]}}};
        }
        public void Enable(object value,Rect rectangle) {++Enables;Active=true;}
        public void Disable(object value) {++Disables;Active=false;}
    }
    static bool Exact(Vector3 a,Vector3 b) {return a.x==b.x&&a.y==b.y&&a.z==b.z;}
    static bool Exact(Quaternion a,Quaternion b) {return a.x==b.x&&a.y==b.y&&a.z==b.z&&a.w==b.w;}
    static RectTransform Root() {return new RectTransform {localPosition=new Vector3(1,2,3),localRotation=new Quaternion(0,0,0,1),localScale=new Vector3(1,1,1),sizeDelta=new Vector2(1920,1080),pivot=new Vector2(.5f,.5f)};}
    public static void Run(Action<bool,string> check)
    {
        try
        {
            RenderChecks(check,false,false);RenderChecks(check,true,false);
            RenderChecks(check,false,true);RenderChecks(check,true,true);
            LazyFirstEyeShowsRisk(check);
            SnapshotReuse(check);
            CoupledAnchorRestore(check);
            PortalAnchorChecks(check);
            CanvasSettings(check);
            ContextSampling(check);
            FailureChecks(check,false);FailureChecks(check,true);ZeroAndAdmissionChecks(check);ClipChecks(check);
        }
        finally {Canvas.Instances.Clear();Canvas.ForceAction=null;Resources.Extras.Clear();LayerMask.Name=null;}
    }
    static void CoupledAnchorRestore(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};
        var rect=Root();
        rect.AnchorReference=new Vector3(24.6f,-24.6f,0);
        rect.RoundTripLocalOn3DWrite=true;
        var saved=new Vector3(2.3f,-2.3f,-4);
        rect.anchoredPosition3D=saved;
        check(rect.anchoredPosition3D.x!=saved.x && rect.anchoredPosition3D.y!=saved.y,
            "Writing local Z last loses anchored XY precision in a coupled 3D setter");
        rect.anchoredPosition=new Vector2(saved.x,saved.y);
        Canvas.Instances.Add(new Canvas {Rects=new[]{rect},renderMode=RenderMode.ScreenSpaceOverlay});
        var overlay=new OverlayCanvasScope(camera,1,2,false);
        using(overlay)
        {
            overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
            overlay.PrepareForPair();
            rect.localPosition=new Vector3(4,5,6);
        }
        check(overlay.RestorationConflicts==0 && Exact(rect.anchoredPosition3D,saved),
            "Restore local Z before writing canonical anchored XY");
        rect.anchoredPosition=new Vector2(MathF.BitIncrement(saved.x),saved.y);
        overlay.RebuildRestoredGeometry();
        check(overlay.RestorationConflicts>0 && overlay.RestorationError.Contains("anchoredPosition3D"),
            "A genuine one-ULP anchored change after restore still fails verification");
    }
    static void PortalAnchorChecks(Action<bool,string> check)
    {
        void Run(float reference,bool quantize,float localOffset,bool changeAfterRestore,bool accepted)
        {
            Canvas.Instances.Clear();Canvas.ForceAction=null;
            var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};
            var rect=Root();
            var child=Root();
            rect.AnchorReference=new Vector3(reference,0,0);
            rect.anchoredPosition=new Vector2(2.3f,0);
            Canvas.Instances.Add(new Canvas {Rects=new[]{rect,child},renderMode=RenderMode.ScreenSpaceOverlay});
            var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,
                null,portalHeightMeters:1.0125);
            using(overlay)
            {
                overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
                overlay.PrepareForPair();
                rect.localPosition=new Vector3(4,5,6);
                rect.QuantizeAnchors=quantize;
                rect.DerivedLocalReadOffset=new Vector3(localOffset,0,0);
            }
            if(changeAfterRestore) rect.anchoredPosition=new Vector2(MathF.BitDecrement(2.3f),0);
            overlay.RebuildRestoredGeometry();
            check(child.AnchoredWrites==0,"Unchanged portal descendants skip layout writes");
            check((overlay.RestorationConflicts==0)==accepted,
                "Portal tolerates only an immediate, corroborated and stable subpixel readback");
            if(accepted) check(overlay.DerivedPositionRoundoff==2,"Both portal readback checks report roundoff");
        }
        Run(2,true,0,false,true);
        Run(24.6f,true,0,false,true);
        Run(64,true,0,false,true);
        Run(16384,true,0,false,false);
        Run(2,true,.00000048f,false,false);
        Run(2,false,0,true,false);
    }
    static void CanvasSettings(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};
        var canvas=new Canvas {Rects=new[]{Root()},renderMode=RenderMode.ScreenSpaceOverlay};
        Canvas.Instances.Add(canvas);
        OverlayCanvasScope Prepare(bool slice=true)
        {
            var overlay=new OverlayCanvasScope(camera,1,2,false);
            if(slice) overlay.UseDepthSlice(new Camera());
            overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
            overlay.PrepareForPair();
            canvas.SettingsWrites=0;
            return overlay;
        }
        var unchanged=Prepare();
        unchanged.Dispose();
        unchanged.RebuildRestoredGeometry();
        Console.WriteLine("Unchanged depth-slice canvas settings writes="+canvas.SettingsWrites);
        check(canvas.SettingsWrites==0,"Avoid rewriting matching depth-slice canvas settings");
        check(unchanged.DiagnosticJson().Contains("\"matchingCanvasSettings\":1,"),
              "Report one matching settings group per skipped canvas");
        check(unchanged.RestorationConflicts==0 && canvas.renderMode==RenderMode.ScreenSpaceOverlay &&
              canvas.worldCamera==null && canvas.planeDistance==0,"Always restore borrowed canvas properties");
        var changed=Prepare();
        canvas.ModeSetter=mode=>{if(mode==RenderMode.ScreenSpaceOverlay) canvas.referencePixelsPerUnit=41;};
        changed.Dispose();
        canvas.ModeSetter=null;
        check(changed.DiagnosticJson().Contains("\"matchingCanvasSettings\":0,"),
              "Do not count roots that required settings restoration");
        check(canvas.referencePixelsPerUnit==100 && canvas.SettingsWrites==10 && changed.RestorationConflicts==0,
              "Recheck all settings after mode callbacks and recover the full snapshot");
        var normal=Prepare(false);
        normal.Dispose();
        check(canvas.SettingsWrites==9,"Standard overlay still restores every setting");
        long RestoreChanged()
        {
            var scope=Prepare();
            canvas.referencePixelsPerUnit=41;
            long start=GC.GetAllocatedBytesForCurrentThread();
            scope.Dispose();
            scope.RebuildRestoredGeometry();
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            check(scope.RestorationConflicts==0 && canvas.SettingsWrites==10 && canvas.referencePixelsPerUnit==100,
                  "Warm full restoration still attempts all nine settings");
            return bytes;
        }
        RestoreChanged();
        long full=RestoreChanged();
        Console.WriteLine("Warm restoration and rebuild bytes with changed canvas settings="+full);
        check(full<1536,"Warm full canvas restoration avoids per-setting closures and labels");
        var failedWrite=Prepare();
        canvas.scaleFactor=3;
        canvas.SortingWrite=()=>throw new InvalidOperationException("controlled setter failure");
        failedWrite.Dispose();
        canvas.SortingWrite=null;
        check(canvas.SettingsWrites==10 && canvas.scaleFactor==1 && failedWrite.RestorationConflicts==1 &&
              failedWrite.RestorationError.Contains("sorting order: controlled setter failure"),
              "Failed setter retains its field label and does not suppress later settings");
        var failedRead=Prepare();
        canvas.scaleFactor=3;
        canvas.SortingRead=()=>{canvas.SortingRead=null;throw new InvalidOperationException("controlled read failure");};
        failedRead.Dispose();
        check(canvas.SettingsWrites==10 && canvas.scaleFactor==1 && failedRead.RestorationConflicts==1 &&
              failedRead.RestorationError.Contains("controlled read failure"),"Failed comparison still restores settings and records the conflict");
        var late=Prepare();
        Canvas.ForceAction=()=>canvas.sortingOrder=8;
        late.Dispose();
        Canvas.ForceAction=null;
        check(late.RestorationConflicts==1 && late.RestorationError.Contains("did not retain"),
              "Canvas rebuild changing a matching setting still fails verification");
        Canvas.Instances.Clear();
    }
    static void ContextSampling(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100,name="A\"B\\C\n"};
        var scaler=new UnityEngine.UI.CanvasScaler();
        var raycaster=new UnityEngine.UI.GraphicRaycaster {eventCamera=camera};
        var canvas=new Canvas {Rects=new[]{Root()},renderMode=RenderMode.ScreenSpaceOverlay,
            AttachedComponents=new Component[]{scaler,raycaster}};
        Canvas.Instances.Add(canvas);
        long Pair(bool mutate)
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            using var overlay=new OverlayCanvasScope(camera,1,2,false);
            overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
            for(int eye=0;eye<2;++eye)
            {
                overlay.ApplyEye(eye);
                if(mutate && eye==0) scaler.scaleFactor=2;
                if(mutate && eye==1) canvas.AttachedComponents=new Component[]{scaler};
                overlay.RecordAfterRender(eye);
            }
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            check(overlay.UnexpectedGeometryChanges==(mutate?2:0),"Observe live scaler values and raycaster removal between samples");
            if(mutate)
            {
                string json=overlay.DiagnosticJson();
                check(json.Contains("\"blockingMask\":null,\"eventCamera\":\"A\\\"B\\\\C\\u000a\"") &&
                    json.Contains("\"scaleFactor\":\"1\"") && json.Contains("\"scaleFactor\":\"2\""),
                    "Preserve escaped object names, getter failures and distinct scaler observations");
            }
            return bytes;
        }
        Pair(false);
        long warm=Pair(false);
        Console.WriteLine("One scaler and raycaster, warm pair bytes through second eye="+warm);
        check(warm<17500,"Warm UI observations reuse scratch space across both eyes");
        Pair(true);
        Canvas.Instances.Clear();
    }
    static void SnapshotReuse(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};
        var buffer=new OverlayCanvasScope.RectBuffer();
        var roots=new RectTransform[2711];
        for(int i=0;i<roots.Length;i++) roots[i]=Root();
        var canvas=new Canvas {Rects=roots,renderMode=RenderMode.ScreenSpaceOverlay};
        Canvas.Instances.Add(canvas);
        canvas.NestedCanvases=new[]{canvas};
        long Inventory()
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            using(var lease=buffer.Begin())
            using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,lease,true)) {}
            return GC.GetAllocatedBytesForCurrentThread()-start;
        }
        canvas.Renderers=new CanvasRenderer[2710];
        for(int i=0;i<canvas.Renderers.Length;i++) canvas.Renderers[i]=new CanvasRenderer();
        Inventory();
        long fullInventory=Inventory();
        canvas.Renderers=new CanvasRenderer[0];
        canvas.Rects=new[]{roots[0]};
        long smallInventory=Inventory();
        Console.WriteLine("Warm overlay inventory bytes, 1 rectangle="+smallInventory+" 2711 rectangles and 2710 renderers="+fullInventory);
        check(fullInventory<=smallInventory+1024,"Warm child queries avoid per-component result arrays");
        // Outer Wilds title had 14 protected canvases and six validation passes.
        // Vary the synthetic renderer count independently of the captured count.
        var protectedRoots=new Canvas[15];
        protectedRoots[0]=canvas;
        for(int i=1;i<protectedRoots.Length;i++) protectedRoots[i]=new Canvas {isActiveAndEnabled=false};
        canvas.NestedCanvases=protectedRoots;
        long ProtectedPair()
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            using(var lease=buffer.Begin())
            using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,lease,true))
                for(int pass=0;pass<6;pass++) overlay.ValidateInactiveCanvases("fixture");
            return GC.GetAllocatedBytesForCurrentThread()-start;
        }
        ProtectedPair();
        long emptyPair=ProtectedPair();
        for(int i=1;i<protectedRoots.Length;i++)
        {
            var items=protectedRoots[i].WorldRenderers=new Renderer[32];
            for(int j=0;j<items.Length;j++) items[j]=new Renderer {enabled=false};
        }
        ProtectedPair();
        long populatedPair=ProtectedPair();
        Console.WriteLine("Warm protected inventory and six passes bytes, empty="+emptyPair+" 32 renderers per canvas="+populatedPair);
        check(populatedPair<=emptyPair+256,"Fresh inactive renderer queries reuse result storage across callbacks");
        using(var lease=buffer.Begin())
        using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,lease,true))
        {
            check(lease.InactiveSeen.Count==14 && lease.WorldRenderers.Count==0,"Protected admission releases renderer references");
            overlay.ValidateInactiveCanvases("before replacement");
            protectedRoots[14].WorldRenderers=new[]{new Renderer {enabled=true}};
            bool refused=false;
            try {overlay.ValidateInactiveCanvases("after replacement");}
            catch(InvalidOperationException error) {refused=error.Message.Contains("active world renderer");}
            check(refused && lease.WorldRenderers.Count==0,"Detect replaced renderer and release early-return results");
        }
        protectedRoots[14].WorldRenderers=new Renderer[8193];
        bool oversized=false;
        try {ProtectedPair();} catch(InvalidOperationException error) {oversized=error.Message.Contains("8192");}
        check(oversized && buffer.InactiveSeen.Count==0 && buffer.WorldRenderers.Count==0 &&
            buffer.WorldRenderers.Capacity<=8192,"Failed protected admission releases identities and oversized renderer storage");
        canvas.NestedCanvases=new[]{canvas};
        canvas.Rects=roots;
        long Measure(OverlayCanvasScope.RectBuffer storage)
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            using(var lease=storage?.Begin())
            using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,lease)) {}
            return GC.GetAllocatedBytesForCurrentThread()-start;
        }
        Measure(null);Measure(buffer);
        long baseline=Measure(null),reused=Measure(buffer);
        Console.WriteLine("Overlay snapshot allocation for 2711 rectangles, fresh="+baseline+" reused="+reused);
        check(baseline-reused>2711*100,"Warm snapshots avoid per-rectangle allocation");
        long MeasureRestore()
        {
            using(buffer.Begin())
            {
                var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,buffer);
                overlay.UseDepthSlice(new Camera());
                overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
                overlay.PrepareForPair();
                long start=GC.GetAllocatedBytesForCurrentThread();
                overlay.Dispose();
                overlay.RebuildRestoredGeometry();
                long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
                check(overlay.RestorationConflicts==0,"Unchanged descendants verify after rebuild");
                return bytes;
            }
        }
        MeasureRestore();
        roots[1].AnchorReference=new Vector3(17,-9,0);
        roots[1].anchoredPosition3D=new Vector3(3,5,-2);
        foreach(var rect in roots) rect.LocalReads=0;
        long large=MeasureRestore();
        for(int i=1;i<roots.Length;i++)
            if(roots[i].LocalReads!=3) throw new Exception("Expected one local position read per phase for descendant "+i+", got "+roots[i].LocalReads);
        check(roots[1].anchoredPosition3D.Equals(new Vector3(3,5,-2)) && roots[1].localPosition.Equals(new Vector3(20,-4,-2)),
              "Shared local read preserves independent anchored XY and nonzero local Z");
        canvas.Rects=new[]{roots[0]};
        long single=MeasureRestore();
        Console.WriteLine("Overlay restoration and rebuild bytes, 1 rectangle="+single+" 2711 rectangles="+large);
        check(large<=single+1024,"Restoring unchanged descendants avoids per-rectangle allocations");
        var replacement=Root();replacement.name="new";replacement.localPosition=new Vector3(8,9,10);
        canvas.Rects=new[]{replacement,replacement};
        OverlayCanvasScope.RectState saved;
        using(buffer.Begin())
        {
            bool rejected=false;
            try { buffer.Begin(); } catch(InvalidOperationException){rejected=true;}
            check(rejected,"Nested borrowing cannot overwrite live snapshots");
            using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,buffer))
            {
                overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
                overlay.PrepareForPair();
            }
            saved=buffer.Active[0];
            check(buffer.Active.Count==1&&saved.Rect==replacement&&saved.Name=="new"&&Exact(replacement.localPosition,new Vector3(8,9,10)),"Replacement root restored from this pair only");
        }
        check(saved.Rect==null&&saved.Name==null&&buffer.Active.Count==0&&buffer.Seen.Count==0,"Release drops scene references");
        var child=Root();
        child.name="status";
        canvas.Rects=new[]{replacement,child};
        var renderer=new CanvasRenderer();
        renderer.gameObject.layer=7;
        canvas.Renderers=new[]{renderer};
        using(buffer.Begin())
        {
            var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,buffer,depthSliceOnly:true);
            check(buffer.Active[1].Name==null && child.InstanceIdQueries==1,"Depth slice saves child identity once without copying its name");
            bool rejected=false;
            try {overlay.UseAfterEffectsCamera(new Camera());} catch(InvalidOperationException) {rejected=true;}
            check(rejected,"A depth-only inventory cannot switch to layer borrowing");
            overlay.UseDepthSlice(new Camera());
            check((overlay.UiMask & (1<<7))!=0,"Depth-only inventory retains descendant renderer layers");
            overlay.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
            overlay.PrepareForPair();
            overlay.Dispose();
            child.name="renamed";
            child.sizeDelta=new Vector2(11,12);
            overlay.RebuildRestoredGeometry();
            check(overlay.RestorationConflicts>0 && overlay.RestorationError.Contains("renamed id="+child.GetInstanceID()),
                "Final mismatch reports the current descendant label and saved identity");
        }
        canvas.Renderers=new CanvasRenderer[0];
        canvas.Rects=new RectTransform[8193];
        for(int i=0;i<canvas.Rects.Length;i++)canvas.Rects[i]=Root();
        bool failed=false;
        try { Measure(buffer); } catch(InvalidOperationException e){failed=e.Message.Contains("8192");}
        check(failed&&buffer.Active.Count==0&&buffer.Seen.Count==0,"Failed admission releases partial inventory");
        check(buffer.Descendants.Count==0 && buffer.Descendants.Capacity<=8192 &&
              buffer.Renderers.Count==0 && buffer.Nested.Count==0,"Release failed queries and bound retained result storage");
        var second=Root();
        Canvas.Instances.Add(new Canvas {Rects=new[]{second},Renderers=new[]{renderer},renderMode=RenderMode.ScreenSpaceOverlay});
        canvas.Rects=new[]{replacement};
        using(buffer.Begin())
        using(var overlay=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,128,UiPanelClipping.None,null,false,buffer,true))
        {
            check(buffer.Active.Count==2 && buffer.Active[0].Rect==replacement && buffer.Active[1].Rect==second,
                  "Fresh inventory after failure preserves both roots in order");
            check(buffer.Renderers.Count==0 && buffer.Nested.Count==0 && buffer.Descendants.Count==0,
                  "Completed queries drop temporary scene references immediately");
        }
        Canvas.Instances.RemoveAt(1);
        canvas.Rects=roots;Measure(buffer);
        Canvas.Instances.Clear();
    }
    static void RenderChecks(Action<bool,string> check,bool cameraIsRoot,bool guarded)
    {
        Canvas.Instances.Clear();var root=Root();
        Transform transform=cameraIsRoot?(Transform)root:new Child {parent=root,localPosition=new Vector3(4,5,6),localRotation=new Quaternion(0,0,0,1),localScale=new Vector3(1,1,1)};
        var canvas=new Canvas {Rects=cameraIsRoot?new[]{root}:new[]{root,(RectTransform)transform},renderMode=RenderMode.ScreenSpaceOverlay};Canvas.Instances.Add(canvas);
        var camera=new Camera {transform=transform,nearClipPlane=.1f,farClipPlane=100,cullingMask=123};
        var original=camera.transform.position;int flushes=0,renders=0;Canvas.ForceAction=()=>++flushes;
        var overlays=new OverlayCanvasScope(camera,1,2,false);overlays.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
        var saved=new CameraState(camera,null,guarded?CameraTransformRestoration.GuardedLocal:CameraTransformRestoration.World);
        using(saved)
        using(overlays)
        {
            overlays.PrepareForPair();int preparedFlushes=flushes;var placed=root.position;
            check(preparedFlushes==1&&canvas.renderMode==RenderMode.WorldSpace,"Pair preparation performs shared layout before eye assignment");
            overlays.PrepareForPair();check(flushes==preparedFlushes,"Repeated pair preparation does not repeat shared layout");
            for(int eye=0;eye<2;++eye)
            {
                var expected=new Vector3(9+eye,8,7);var rotation=new Quaternion(0,.6f,0,.8f);camera.transform.position=expected;camera.transform.rotation=rotation;
                saved.RecordOwnedEyePose();camera.ResetWorldToCameraMatrix();camera.targetTexture=new RenderTexture();camera.projectionMatrix=new Matrix4x4 {Marker=31+eye};camera.rect=new Rect(0,0,1,1);
                overlays.ApplyEye(eye);
                check(Exact(camera.transform.position,expected)&&flushes==preparedFlushes,"ApplyEye preserves assigned eye after explicit preparation");
                var ui=new Camera();OverlayCameraPass.Prepare(camera,ui,1<<20);
                camera.RenderAction=()=>{++renders;check(Exact(camera.transform.position,expected)&&Exact(camera.transform.rotation,rotation)&&camera.worldToCameraMatrix.Marker==12+expected.x,"Game render callback sees the assigned eye pose and automatic view");};
                ui.RenderAction=()=>check(Exact(ui.transform.position,expected)&&Exact(ui.transform.rotation,rotation)&&ui.worldToCameraMatrix.Marker==12+expected.x&&ui.projectionMatrix.Marker==31+eye&&ui.targetTexture==camera.targetTexture&&ui.rect.width==1,"Independent UI render copies the assigned eye pose, view, projection and target");
                overlays.RenderGameEye(eye);OverlayCameraPass.Render(ui);
                if(!cameraIsRoot)check(Exact(root.position,placed),"Assigning a descendant camera eye leaves the prepared panel root fixed");
                else check(Exact(root.position,expected),"Camera-as-root remains a disclosed panel-role coupling, not an independent UI fidelity guarantee");
            }
        }
        check(renders==2&&Exact(camera.transform.position,original)&&canvas.renderMode==RenderMode.ScreenSpaceOverlay,"Prepared pair retains nested camera and overlay cleanup");
        if(guarded)check(saved.CachedLocalRestoration.AlreadyRestoredNoWrite && saved.CachedLocalRestoration.RestoreReturned,"Prepared eye pair and exact already-restored guard compose for overlapping camera/UI roles");
    }
    static void LazyFirstEyeShowsRisk(Action<bool,string> check)
    {
        Canvas.Instances.Clear();var root=Root();Canvas.Instances.Add(new Canvas {Rects=new[]{root}});
        var camera=new Camera {transform=root,nearClipPlane=.1f,farClipPlane=100};
        var overlays=new OverlayCanvasScope(camera,1,2,false);overlays.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
        var eye=new Vector3(9,8,7);camera.transform.position=eye;camera.ResetWorldToCameraMatrix();
        overlays.ApplyEye(0);
        camera.RenderAction=()=>check(!Exact(camera.transform.position,eye)&&camera.worldToCameraMatrix.Marker!=12+eye.x,"Old lazy first-eye placement can change the rendered eye without a game callback");
        overlays.RenderGameEye(0);overlays.Dispose();Canvas.ForceAction=null;
    }
    static void FailureChecks(Action<bool,string> check,bool failDuringPlacement)
    {
        Canvas.Instances.Clear();Resources.Extras.Clear();var root=Root();root.gameObject.layer=5;
        var canvas=new Canvas {Rects=new[]{root},gameObject=root.gameObject,renderMode=RenderMode.ScreenSpaceOverlay};Canvas.Instances.Add(canvas);
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100,cullingMask=-1};LayerMask.Name=layer=>"named";
        var overlays=new OverlayCanvasScope(camera,1,2,false);overlays.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));overlays.UseAfterEffectsCamera(new Camera(),20);
        bool failed=false;int rendered=0;camera.RenderAction=()=>++rendered;int flush=0;
        Canvas.ForceAction=()=>{if(++flush==1){check(root.gameObject.layer==20&&camera.cullingMask==~(1<<20),"Layer lease and game culling are applied before preparation layout");if(!failDuringPlacement)throw new InvalidOperationException("controlled preparation callback");}};
        bool firstRotation=true;
        if(failDuringPlacement)root.LocalRotationSetter=value=>{if(firstRotation){firstRotation=false;throw new InvalidOperationException("controlled preparation callback");}return value;};
        try {using(var saved=new CameraState(camera))using(overlays){overlays.PrepareForPair();camera.Render();}}
        catch(InvalidOperationException error){failed=error.Message=="controlled preparation callback";}
        check(failed&&rendered==0&&root.gameObject.layer==5&&camera.cullingMask==-1&&canvas.renderMode==RenderMode.ScreenSpaceOverlay&&Exact(root.position,new Vector3(1,2,3)),"Preparation failure unwinds partial placement, layer, canvas and camera before any eye render");
        Canvas.ForceAction=null;
        bool disposed=false;try {overlays.PrepareForPair();}catch(ObjectDisposedException){disposed=true;}check(disposed,"Preparation after disposal refuses");
    }
    static void ZeroAndAdmissionChecks(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Resources.Extras.Clear();int flushes=0;Canvas.ForceAction=()=>++flushes;
        var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};var empty=new OverlayCanvasScope(camera,1,2,false);
        int queries=Resources.QueryTypes.Count;empty.PrepareForPair();empty.ApplyEye(0);empty.Dispose();
        check(flushes==0&&queries==Resources.QueryTypes.Count,"Zero-root preparation makes no layout or layer query");
        var root=Root();Canvas.Instances.Add(new Canvas {Rects=new[]{root}});var missing=new OverlayCanvasScope(camera,1,2,false);
        bool refused=false;try {missing.PrepareForPair();}catch(InvalidOperationException){refused=true;}finally {missing.Dispose();}
        check(refused&&flushes==0,"Missing common head refuses before shared layout");
        Canvas.ForceAction=null;
    }
    static void ClipChecks(Action<bool,string> check)
    {
        Canvas.Instances.Clear();Resources.Extras.Clear();var root=Root();Canvas.Instances.Add(new Canvas {Rects=new[]{root}});
        var fake=new Clip();var camera=new Camera {nearClipPlane=.1f,farClipPlane=100};var ui=new Camera();LayerMask.Name=layer=>"named";
        var overlays=new OverlayCanvasScope(camera,1,2,false,1.8,false,null,false,1024,UiPanelClipping.CanonicalUguiDefaultRootV1,roots=>new UiPanelClipScope(fake));
        overlays.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));overlays.UseAfterEffectsCamera(ui,20);
        int admission=fake.Captures;overlays.PrepareForPair();
        check(fake.Captures==admission&&fake.Enables==0,"Pair preparation does not advance clipping placement evidence or enable native clipping");
        camera.transform.position=new Vector3(9,8,7);camera.ResetWorldToCameraMatrix();camera.targetTexture=new RenderTexture();
        overlays.ApplyEye(0);check(fake.Captures==admission+1&&fake.Enables==0,"Clipping placement remains in ApplyEye after eye assignment");
        overlays.ValidateLayerExclusive("before controlled game eye");OverlayCameraPass.Prepare(camera,ui,overlays.IsolatedMask);
        camera.RenderAction=()=>check(!fake.Active,"Game render remains outside clipping");ui.RenderAction=()=>check(fake.Active,"UI render remains inside clipping");
        overlays.RenderGameEye(0);overlays.RenderUiEye(0);overlays.ValidateLayerExclusive("after controlled UI eye");overlays.Dispose();
        check(fake.Enables==1&&fake.Disables==1&&!fake.Active&&overlays.RestorationConflicts==0,"Prepared clipping scope preserves bounded owned cleanup");
    }
}
