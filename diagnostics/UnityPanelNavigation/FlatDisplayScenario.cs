using System;
using System.Collections.Generic;
using System.IO;
using Ugevr;
using UnityEngine;

internal sealed class FlatDisplayScenario
{
    readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
    readonly RenderTexture[] eyes;
    readonly StereoOptics optics = new StereoOptics(new Valve.VR.CVRSystem());
    readonly TrackingOrigin origin = new TrackingOrigin();
    readonly RigidPose desktop = new RigidPose(new Position(0,0,0),Orientation.Identity);
    readonly RigidPose opening = new RigidPose(new Position(.09,0,0),Orientation.Yaw(.04));
    readonly Matrix4x4 projection = Matrix4x4.Perspective(60,4f/3,.05f,50);
    readonly Shader shader,hudBlendShader,captureCoverageShader;
    readonly string directory;
    Camera camera;
    Canvas hud,world,unrelated;
    RectTransform hudRoot;
    Texture2D readback;

    FlatDisplayScenario(RenderTexture[] eyes,Shader shader,Shader hudBlendShader,Shader captureCoverageShader,string directory)
    {
        this.eyes=eyes;
        this.shader=shader;
        this.hudBlendShader=hudBlendShader;
        this.captureCoverageShader=captureCoverageShader;
        this.directory=directory;
        origin.Recenter("true",opening);
    }

    internal static Action Run(RenderTexture[] eyes,Shader shader,Shader hudBlendShader,Shader captureCoverageShader,string output,Func<int> imguiPaints)
    {
        var scenario=new FlatDisplayScenario(eyes,shader,hudBlendShader,captureCoverageShader,Path.Combine(output,"display-transitions"));
        try
        {
            scenario.Capture();
            scenario.CaptureHudPresentation(imguiPaints);
            scenario.CaptureScreenCameraHud();
        }
        finally
        {
            foreach (var value in scenario.owned)
            {
                if (value is RenderTexture target) target.Release();
                if (value) UnityEngine.Object.Destroy(value);
            }
        }
        return () =>
        {
            if (scenario.owned.Exists(value => value))
                throw new InvalidOperationException("Flat display fixture resources survived teardown.");
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                if (material.name=="UGEVR Flat Display")
                    throw new InvalidOperationException("Flat display material survived teardown.");
        };
    }

    T Own<T>(T value) where T:UnityEngine.Object
    {
        owned.Add(value);
        return value;
    }

    Canvas CreateCanvas(string name,RenderMode mode,int display)
    {
        var root=Own(new GameObject(name,typeof(RectTransform),typeof(Canvas)));
        var canvas=root.GetComponent<Canvas>();
        canvas.renderMode=mode;
        canvas.targetDisplay=display;
        return canvas;
    }

    GameObject Marker(Canvas canvas,string name,Color color,Vector2 anchor,float halfSize,Shader markerShader=null)
    {
        var child=Own(new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer)));
        var rect=(RectTransform)child.transform;
        rect.SetParent(canvas.transform,false);
        rect.anchorMin=rect.anchorMax=anchor;
        rect.anchoredPosition=Vector2.zero;
        rect.sizeDelta=new Vector2(2*halfSize,2*halfSize);
        var mesh=Own(new Mesh());
        mesh.vertices=new[] {
            new Vector3(-halfSize,-halfSize,0),new Vector3(-halfSize,halfSize,0),
            new Vector3(halfSize,halfSize,0),new Vector3(halfSize,-halfSize,0)
        };
        mesh.colors=new[]{Color.white,Color.white,Color.white,Color.white};
        mesh.uv=new[]{Vector2.zero,Vector2.up,Vector2.one,Vector2.right};
        mesh.triangles=new[]{0,1,2,0,2,3};
        mesh.RecalculateBounds();
        var texture=Own(new Texture2D(1,1,TextureFormat.RGBA32,false));
        texture.SetPixel(0,0,color);
        texture.Apply(false,false);
        var material=Own(new Material(markerShader ?? shader));
        material.mainTexture=texture;
        var renderer=child.GetComponent<CanvasRenderer>();
        renderer.materialCount=1;
        renderer.SetMaterial(material,0);
        renderer.SetTexture(texture);
        renderer.SetColor(Color.white);
        renderer.SetMesh(mesh);
        return child;
    }

    void Capture()
    {
        Directory.CreateDirectory(directory);
        camera=Own(new GameObject("Flat fixture desktop camera")).AddComponent<Camera>();
        camera.projectionMatrix=projection;
        camera.nearClipPlane=.05f;
        camera.farClipPlane=50;
        camera.clearFlags=CameraClearFlags.Color;
        camera.backgroundColor=Color.black;
        camera.rect=new Rect(0,0,1,1);

        hud=CreateCanvas("Captured HUD",RenderMode.ScreenSpaceOverlay,0);
        hudRoot=(RectTransform)hud.transform;
        Marker(hud,"Captured green HUD",Color.green,new Vector2(.72f,.60f),50);
        unrelated=CreateCanvas("Unrelated desktop HUD",RenderMode.ScreenSpaceOverlay,1);
        Marker(unrelated,"Unrelated yellow HUD",Color.yellow,new Vector2(.23f,.24f),32);
        world=CreateCanvas("World UI",RenderMode.WorldSpace,0);
        var worldRoot=(RectTransform)world.transform;
        worldRoot.sizeDelta=new Vector2(100,100);
        worldRoot.position=new Vector3(-.65f,-.12f,2.1f);
        worldRoot.localScale=Vector3.one*.004f;
        Marker(world,"Cyan world UI",Color.cyan,new Vector2(.5f,.5f),50);
        Canvas.ForceUpdateCanvases();

        readback=Own(new Texture2D(eyes[0].width,eyes[0].height,TextureFormat.RGB24,false));
        var mono=Own(new RenderTexture(eyes[0].width,eyes[0].height,24,RenderTextureFormat.ARGB32));
        if (!mono.Create()) throw new InvalidOperationException("Flat fixture mono target unavailable.");

        var mode=new DisplayTransitions();
        var moved=new RigidPose(new Position(.25,.04,0),Orientation.Yaw(.11));
        var calibratedCenter=origin.Center;
        var calibratedYaw=origin.Yaw;
        // An overlay on an inactive display can still receive delayed layout
        // when Unity first renders. Settle the actual camera/eye render path
        // without borrowing any canvas, then require a second clean pass to
        // preserve that baseline before introducing the capture scope.
        var initial=new DesktopSnapshot(camera,hud,world,unrelated);
        Stereo(opening,false);
        Canvas.ForceUpdateCanvases();
        initial.SettleCanvasBaseline("unborrowed warmup",hud,world,unrelated);
        Stereo(opening,false);
        Canvas.ForceUpdateCanvases();
        initial.Verify("unborrowed baseline stability");
        CheckUnrelatedWrite(initial);
        Stereo(opening,mode.CapturesHud(true));
        SavePair("stereo");
        initial.Verify("stereo");

        mode.ToggleHud();
        Stereo(opening,mode.CapturesHud(true));
        SavePair("hud-hidden");
        initial.Verify("hud-hidden");

        if (mode.ToggleFlat(false) || mode.Flat) throw new InvalidOperationException("Unsupported flat transition admitted.");
        CheckRefusals(mono,initial);
        mode.ToggleHud();
        if (!mode.ToggleFlat(FlatDisplayStereo.Supported))
            throw new InvalidOperationException("Flat fixture requires a graphical flat display shader.");

        using (var flat=new FlatDisplayStereo())
        {
            Mono(mono,mode.CapturesHud(true));
            Save(mono,"mono.rgb");
            Composite(flat,mono,"flat");
            initial.Verify("flat");

            // The alternate authored stereo pose affects scene eyes. The mono
            // capture remains at the original desktop camera for the flat view.
            Stereo(moved,mode.CapturesHud(true));
            SavePair("stereo-moved");
            initial.Verify("stereo-moved");
            Mono(mono,mode.CapturesHud(true));
            Composite(flat,mono,"flat-moved");
            initial.Verify("flat-moved");
        }

        if (!mode.ToggleFlat(false) || mode.Flat) throw new InvalidOperationException("Could not exit flat.");
        Stereo(opening,mode.CapturesHud(true));
        SavePair("returned");
        initial.Verify("returned");
        if (!origin.Center.Equals(calibratedCenter) || !origin.Yaw.Equals(calibratedYaw))
            throw new InvalidOperationException("Display transition changed calibration.");
        File.WriteAllText(Path.Combine(directory,"display-trace.txt"),
            "stereo\nhud-hidden\nunsupported-refused\nancestor-refused\nforeign-camera-refused\nflat\nstereo-moved\nflat-moved\nreturned\nrestored\n");
    }

    void CaptureHudPresentation(Func<int> imguiPaints)
    {
        int desktopPaints=imguiPaints();
        if (desktopPaints==0) throw new InvalidOperationException("Desktop IMGUI repaint control did not run.");
        if (!hudBlendShader || !hudBlendShader.isSupported)
            throw new InvalidOperationException("Expected the authored alpha-blending HUD shader.");
        hudRoot.GetChild(0).gameObject.SetActive(false);
        var group=hud.gameObject.AddComponent<CanvasGroup>();
        group.alpha=1;
        world.transform.position=new Vector3(-1.3f,-.12f,2.1f);
        var cameraCanvas=CreateCanvas("Unborrowed camera HUD",RenderMode.ScreenSpaceCamera,0);
        cameraCanvas.worldCamera=camera;
        cameraCanvas.planeDistance=3;
        Marker(cameraCanvas,"Camera magenta HUD",Color.magenta,new Vector2(.8f,.8f),28);
        Canvas.ForceUpdateCanvases();
        Marker(hud,"Alpha green HUD",Color.green,new Vector2(.5f,.5f),hudRoot.rect.width/12,hudBlendShader);
        origin.Recenter("true",desktop);

        var right=new RigidPose(new Position(.30,0,0),Orientation.Identity);
        var fixedPanel=new OverlayPanelPlacement(OverlayPanelFollow.Fixed);
        var followPanel=new OverlayPanelPlacement(OverlayPanelFollow.HeadFollow);
        Action verifyUnborrowed=() =>
        {
            if (cameraCanvas.renderMode!=RenderMode.ScreenSpaceCamera || cameraCanvas.worldCamera!=camera ||
                cameraCanvas.planeDistance!=3 || cameraCanvas.targetDisplay!=0 || !cameraCanvas.isActiveAndEnabled ||
                world.renderMode!=RenderMode.WorldSpace || world.worldCamera!=null ||
                world.transform.position!=new Vector3(-1.3f,-.12f,2.1f))
                throw new InvalidOperationException("Non-overlay canvas entered the screen-overlay borrow.");
        };
        string overlayDirectory=Path.Combine(directory,"hud-presentation");
        Directory.CreateDirectory(overlayDirectory);
        void Pair(string name,RigidPose head,bool capture,RigidPose? anchor=null,float opacity=1)
        {
            Stereo(head,capture,anchor,opacity,verifyUnborrowed);
            if (group.alpha!=1 || hud.renderMode!=RenderMode.ScreenSpaceOverlay || hud.worldCamera!=null)
                throw new InvalidOperationException("Captured HUD presentation state was not restored.");
            for (int eye=0;eye<2;eye++) Save(eyes[eye],Path.Combine("hud-presentation",name+"-"+eye+".rgb"));
        }
        Pair("ordinary-open",desktop,false);
        Pair("ordinary-moved",right,false);
        Pair("fixed-open",desktop,true,fixedPanel.Select(1,1,desktop));
        Pair("fixed-moved",right,true,fixedPanel.Select(1,1,right));
        Pair("follow-open",desktop,true,followPanel.Select(1,1,desktop));
        Pair("follow-moved",right,true,followPanel.Select(1,1,right));
        Pair("follow-half",right,true,followPanel.Select(1,1,right),.5f);
        Pair("follow-zero",right,true,followPanel.Select(1,1,right),0);
        if (imguiPaints()!=desktopPaints)
            throw new InvalidOperationException("Manual HUD eye renders invoked the desktop IMGUI control.");
        File.WriteAllText(Path.Combine(overlayDirectory,"route-trace.txt"),
            "root-screen-overlay-borrowed\nscreen-camera-unborrowed\nworld-space-unborrowed\nimgui-desktop-repaint-only\nalpha-and-canvas-restored\n");
    }

    void CaptureScreenCameraHud()
    {
        if (!captureCoverageShader || !captureCoverageShader.isSupported)
            throw new InvalidOperationException("Expected the authored coverage-alpha capture shader.");
        const int layer=29,width=256,height=192;
        const string folder="screen-camera-hud";
        var path=Path.Combine(directory,folder);
        Directory.CreateDirectory(path);
        var captureCamera=Own(new GameObject("Dedicated screen HUD camera")).AddComponent<Camera>();
        captureCamera.enabled=false;
        captureCamera.stereoTargetEye=StereoTargetEyeMask.None;
        captureCamera.rect=new Rect(0,0,1,1);
        captureCamera.clearFlags=CameraClearFlags.Color;
        captureCamera.backgroundColor=Color.clear;
        captureCamera.cullingMask=1<<layer;
        var target=Own(new RenderTexture(width,height,24,RenderTextureFormat.ARGB32));
        if (!target.Create()) throw new InvalidOperationException("Dedicated screen HUD target unavailable.");
        captureCamera.targetTexture=target;

        var root=CreateCanvas("Owned screen-camera HUD",RenderMode.ScreenSpaceCamera,0);
        root.worldCamera=captureCamera;
        root.planeDistance=2;
        root.gameObject.layer=layer;
        var group=root.gameObject.AddComponent<CanvasGroup>();
        Marker(root,"Screen-camera red capture marker",Color.red,new Vector2(.5f,.5f),32,captureCoverageShader).layer=layer;

        void Ordinary(string name)
        {
            Stereo(desktop,false);
            for (int eye=0;eye<2;eye++)
                Save(eyes[eye],Path.Combine(folder,name+"-"+eye+".rgb"));
        }
        Ordinary("ordinary-before");
        var capture=new ScreenCameraHudCapture(captureCamera,root,target,layer);
        var rgba=Own(new Texture2D(width,height,TextureFormat.RGBA32,false));
        void Snapshot(string name)
        {
            capture.Capture();
            var prior=RenderTexture.active;
            try
            {
                RenderTexture.active=target;
                rgba.ReadPixels(new Rect(0,0,width,height),0,0);
                rgba.Apply(false,false);
                File.WriteAllBytes(Path.Combine(path,name+".rgba"),rgba.GetRawTextureData());
            }
            finally { RenderTexture.active=prior; }
        }

        int renders=0;
        Camera.CameraCallback observe=value => { if (value==captureCamera) renders++; };
        Camera.onPreRender+=observe;
        try
        {
            Snapshot("opaque");
            group.alpha=.5f;
            Snapshot("half");
            group.alpha=1;
            var intruder=Own(new GameObject("Foreign capture-layer object"));
            intruder.layer=layer;
            intruder.SetActive(false);
            ExpectRefusal(() => capture.Capture(),"Another loaded object");
            intruder.layer=0;
            captureCamera.stereoTargetEye=StereoTargetEyeMask.Both;
            ExpectRefusal(() => capture.Capture(),"disabled mono Built-in");
            captureCamera.stereoTargetEye=StereoTargetEyeMask.None;
        }
        finally { Camera.onPreRender-=observe; }
        if (renders!=2 || root.worldCamera!=captureCamera || root.renderMode!=RenderMode.ScreenSpaceCamera ||
            captureCamera.targetTexture!=target || group.alpha!=1)
            throw new InvalidOperationException("Screen-camera capture or refusal did not preserve the authored bindings.");
        Ordinary("ordinary-after");
        File.WriteAllText(Path.Combine(path,"capture-trace.txt"),
            "screen-camera-opaque\nscreen-camera-half\nforeign-layer-refused\nstereo-target-refused\nordinary-state-retained\n");
        captureCamera.targetTexture=null;
    }

    OverlayCanvasScope BorrowHud(bool visible)
    {
        if (!visible) return null;
        var scope=new OverlayCanvasScope(camera,1,1.5,true,1.2);
        if (scope.SelectedCount!=1)
        {
            scope.Dispose();
            throw new InvalidOperationException("Expected exactly one same-display screen HUD root.");
        }
        return scope;
    }

    void Stereo(RigidPose head,bool captureHud,RigidPose? panelHead=null,float opacity=1,Action verifyUnborrowed=null)
    {
        var hudScope=BorrowHud(captureHud);
        var active=RenderTexture.active;
        bool write=GL.sRGBWrite,invert=GL.invertCulling;
        try
        {
            using (var cameraState=new CameraState(camera))
            using (hudScope)
            {
                if (hudScope!=null)
                {
                    hudScope.SetCommonHead(TrackingMath.ComposeEye(desktop,panelHead ?? head,desktop,origin,1,false));
                    hudScope.UseOpacity(opacity);
                    hudScope.PrepareForPair();
                }
                for (int i=0;i<2;i++)
                {
                    var eye=optics[i];
                    var pose=TrackingMath.ComposeEye(desktop,head,eye.EyeToHead,origin,1,false);
                    camera.transform.SetPositionAndRotation(
                        new Vector3((float)pose.Position.X,(float)pose.Position.Y,(float)pose.Position.Z),
                        new Quaternion((float)pose.Rotation.X,(float)pose.Rotation.Y,(float)pose.Rotation.Z,(float)pose.Rotation.W));
                    camera.targetTexture=eyes[i];
                    camera.projectionMatrix=EyeCameraProjection.Projection(eye,.05f,50);
                    if (hudScope!=null) hudScope.ApplyEye(i);
                    verifyUnborrowed?.Invoke();
                    camera.Render();
                    hudScope?.ValidateInactiveCanvases("fixture after eye render");
                    verifyUnborrowed?.Invoke();
                }
            }
        }
        finally
        {
            try { if (hudScope!=null) hudScope.RebuildRestoredGeometry(); }
            finally
            {
                RenderTexture.active=active;
                GL.sRGBWrite=write;
                GL.invertCulling=invert;
            }
        }
        if (hudScope!=null && hudScope.RestorationConflicts!=0)
            throw new InvalidOperationException("Flat fixture stereo HUD restoration failed: "+hudScope.RestorationError);
    }

    void Mono(RenderTexture target,bool captureHud)
    {
        var active=RenderTexture.active;
        bool write=GL.sRGBWrite;
        try
        {
            RenderTexture.active=target;
            GL.sRGBWrite=target.sRGB;
            GL.Clear(true,true,Color.black);
            RenderTexture.active=active;
            GL.sRGBWrite=write;
            using (var current=new CameraCurrentScope(camera,false))
                FlatDisplayCapture.Render(camera,target,BorrowHud(captureHud),desktop,current);
            if (RenderTexture.active!=active)
                throw new InvalidOperationException("Flat camera borrow changed the caller render target.");
        }
        finally
        {
            RenderTexture.active=active;
            GL.sRGBWrite=write;
        }
    }

    void CheckUnrelatedWrite(DesktopSnapshot initial)
    {
        int original=unrelated.sortingOrder;
        try
        {
            unrelated.sortingOrder=original+1;
            ExpectRefusal(() => initial.Verify("injected unrelated write"),
                "Unrelated desktop HUD: sortingOrder expected=");
        }
        finally {unrelated.sortingOrder=original;}
        initial.Verify("unrelated write restored");
    }

    void CheckRefusals(RenderTexture target,DesktopSnapshot initial)
    {
        camera.transform.SetParent(hudRoot,false);
        try
        {
            ExpectRefusal(() => Mono(target,true),"below a borrowed HUD root");
            if (camera.targetTexture!=null || hud.renderMode!=RenderMode.ScreenSpaceOverlay)
                throw new InvalidOperationException("Ancestor refusal changed the camera or HUD.");
        }
        finally {camera.transform.SetParent(null,false);}
        initial.Verify("ancestor refusal");

        Camera.CameraCallback change=rendered =>
        {
            if (rendered==camera) camera.transform.position=new Vector3(.25f,0,0);
        };
        Camera.onPostRender+=change;
        try
        {
            ExpectRefusal(() => Mono(target,true),"original camera state");
            if (camera.transform.position.x!=.25f || camera.targetTexture!=null ||
                hud.renderMode!=RenderMode.ScreenSpaceOverlay)
                throw new InvalidOperationException("Failed flat capture overwrote foreign pose or leaked the HUD borrow.");
        }
        finally
        {
            Camera.onPostRender-=change;
            camera.transform.position=Vector3.zero;
        }
        initial.Verify("foreign-camera refusal");
    }

    static void ExpectRefusal(Action operation,string reason)
    {
        try {operation();}
        catch (InvalidOperationException error) when (error.Message.Contains(reason)) {return;}
        throw new InvalidOperationException("Expected flat capture refusal: "+reason);
    }

    void Composite(FlatDisplayStereo flat,RenderTexture source,string name)
    {
        var prior=RenderTexture.active;
        bool write=GL.sRGBWrite,invert=GL.invertCulling;
        flat.Draw(source,eyes,optics);
        if (RenderTexture.active!=prior || GL.sRGBWrite!=write || GL.invertCulling!=invert)
            throw new InvalidOperationException("Flat graphics state was not restored.");
        SavePair(name);
    }

    void SavePair(string name)
    {
        for (int i=0;i<2;i++) Save(eyes[i],name+"-"+i+".rgb");
    }

    void Save(RenderTexture target,string filename)
    {
        var prior=RenderTexture.active;
        try
        {
            RenderTexture.active=target;
            readback.ReadPixels(new Rect(0,0,target.width,target.height),0,0,false);
            File.WriteAllBytes(Path.Combine(directory,filename),readback.GetRawTextureData());
        }
        finally {RenderTexture.active=prior;}
    }

    sealed class DesktopSnapshot
    {
        readonly Camera camera;
        readonly Matrix4x4 projection,view;
        readonly int mask;
        readonly RenderTexture target;
        readonly Rect rect;
        CanvasSnapshot[] canvases;

        internal DesktopSnapshot(Camera camera,params Canvas[] surfaces)
        {
            this.camera=camera;
            projection=camera.projectionMatrix;
            view=camera.worldToCameraMatrix;
            mask=camera.cullingMask;
            target=camera.targetTexture;
            rect=camera.rect;
            canvases=Array.ConvertAll(surfaces,canvas => new CanvasSnapshot(canvas));
        }

        internal void SettleCanvasBaseline(string phase,params Canvas[] surfaces)
        {
            VerifyCamera(phase);
            foreach (var canvas in canvases)
            {
                string changes=canvas.Changes();
                if (changes.Length!=0) Debug.Log("DISPLAY_LAYOUT "+phase+" "+changes);
            }
            canvases=Array.ConvertAll(surfaces,canvas => new CanvasSnapshot(canvas));
        }

        void VerifyCamera(string phase)
        {
            if (camera.targetTexture!=target || !camera.rect.Equals(rect) || camera.cullingMask!=mask ||
                !camera.projectionMatrix.Equals(projection) || !camera.worldToCameraMatrix.Equals(view))
                throw new InvalidOperationException("DISPLAY_FIRST_DIVERGENCE "+phase+": desktop camera snapshot changed.");
        }

        internal void Verify(string phase)
        {
            VerifyCamera(phase);
            foreach (var canvas in canvases)
            {
                string changes=canvas.Changes();
                if (changes.Length!=0)
                    throw new InvalidOperationException("DISPLAY_FIRST_DIVERGENCE "+phase+" "+changes);
            }
        }
    }

    sealed class CanvasSnapshot
    {
        readonly Canvas canvas;
        readonly RenderMode mode;
        readonly Camera worldCamera;
        readonly int display,sortingOrder;
        readonly Vector3 position,scale;
        readonly Quaternion rotation;
        readonly Vector2 size;
        readonly float distance;

        internal CanvasSnapshot(Canvas canvas)
        {
            this.canvas=canvas;
            mode=canvas.renderMode;
            worldCamera=canvas.worldCamera;
            display=canvas.targetDisplay;
            sortingOrder=canvas.sortingOrder;
            position=canvas.transform.position;
            scale=canvas.transform.localScale;
            rotation=canvas.transform.rotation;
            size=((RectTransform)canvas.transform).sizeDelta;
            distance=canvas.planeDistance;
        }

        static void Compare<T>(List<string> changes,string field,T expected,T actual,Func<T,string> format=null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected,actual))
                changes.Add(field+" expected="+(format==null ? Convert.ToString(expected) : format(expected))+
                    " actual="+(format==null ? Convert.ToString(actual) : format(actual)));
        }

        internal string Changes()
        {
            var changes=new List<string>();
            Compare(changes,"renderMode",mode,canvas.renderMode);
            Compare(changes,"worldCamera",worldCamera,canvas.worldCamera);
            Compare(changes,"targetDisplay",display,canvas.targetDisplay);
            Compare(changes,"position",position,canvas.transform.position,value => value.ToString("F9"));
            Compare(changes,"localScale",scale,canvas.transform.localScale,value => value.ToString("F9"));
            Compare(changes,"rotation",rotation,canvas.transform.rotation,value => value.ToString("F9"));
            Compare(changes,"sizeDelta",size,((RectTransform)canvas.transform).sizeDelta,value => value.ToString("F9"));
            Compare(changes,"planeDistance",distance,canvas.planeDistance,value => value.ToString("R"));
            Compare(changes,"sortingOrder",sortingOrder,canvas.sortingOrder);
            return changes.Count==0 ? "" : canvas.name+": "+string.Join(" | ",changes.ToArray());
        }
    }
}
