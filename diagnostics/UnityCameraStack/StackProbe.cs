using System;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

// A controlled Built-in player. The scene and readback oracle are test code.
// Resolve the actual injector assembly without starting a VR runtime.
public sealed partial class StackProbe : MonoBehaviour
{
    public Shader shader;
    public bool universal, highDefinition;
    bool Srp { get { return universal || highDefinition; } }
    readonly Camera[] hdEyes=new Camera[2];
    readonly object[] histories=new object[2];
    MethodInfo hdHistory;
    bool hdMismatch;
    const int Size = 256;
    Camera scene, hands, map;
    RenderTexture mapTarget;
    Transform moving;
    readonly RenderTexture[] targets = new RenderTexture[2];
    readonly StackCalibration[] calibration = new StackCalibration[4];
    Texture2D pixels;
    Type state;
    object worldMode;
    MethodInfo render, find;
    object selector;
    object pipelinePass;
    bool measuring, done, faultRestored, edgeCulled;
    bool injected,overlay;
    int gameFrame;
    string order;
    int ticks, pairs, cantedEyes;
    float maxError, maxTemporalError;
    int temporalPairs;
    partial void EnableTemporal();
    partial void VerifyTemporal();
    partial void SnapshotMotion(ScriptableRenderContext context, Camera camera, int eye);
    partial void ReleaseMotion();
    partial void ObserveReset(object history,int eye);

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    Camera MakeCamera(string label, int layer)
    {
        var c = new GameObject(label).AddComponent<Camera>();
        c.cullingMask = 1 << layer;
        c.rect = new Rect(0,0,.5f,1);
        c.clearFlags = CameraClearFlags.Color;
        c.backgroundColor = Color.black;
        c.allowHDR = c.allowMSAA = false;
        return c;
    }

    Transform Quad(int layer, Color color, Vector3 position, float size)
    {
        var obj = GameObject.CreatePrimitive(PrimitiveType.Quad);
        obj.layer = layer;
        obj.transform.position = position;
        obj.transform.localScale = Vector3.one * size;
        var material=new Material(shader);
        if(highDefinition) material.SetColor("_UnlitColor",color);
        else material.color=color;
        obj.GetComponent<Renderer>().sharedMaterial=material;
        return obj.transform;
    }

    void Start()
    {
        try
        {
            Require(SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11,
                    "Expected D3D11");
            injected = Array.IndexOf(Environment.GetCommandLineArgs(),"-stack-injected")>=0;
            scene = MakeCamera("Player", 8);
            hands = MakeCamera("Hands", 9);
            hands.transform.SetParent(scene.transform, false);
            hands.depth = scene.depth + 1;
            hands.clearFlags = CameraClearFlags.Depth;
            hands.nearClipPlane = .01f;
            hands.farClipPlane = 1;
            // Same name and rectangle, but an offscreen target must not
            // compete with or be borrowed by the desktop stack.
            map = MakeCamera("Hands",10);
            mapTarget = new RenderTexture(64,64,24);
            map.targetTexture = mapTarget;
            moving = Quad(8, Color.red, new Vector3(0,0,2), .25f);
            Quad(9, Color.green, new Vector3(.125f,0,.5f), .0625f);
            Quad(10, Color.blue, new Vector3(0,0,.4f), .125f);
            if(highDefinition)
            {
                var asset=GraphicsSettings.currentRenderPipeline.GetType();
                Require(asset.Name=="HDRenderPipelineAsset","HDRP unavailable");
                var data=asset.Assembly.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData",true);
                var extra=scene.gameObject.AddComponent(data);
                var clear=data.GetField("clearColorMode");
                clear.SetValue(extra,Enum.Parse(clear.FieldType,"Color"));
                data.GetField("backgroundColorHDR").SetValue(extra,Color.black);
                if(injected) EnableTemporal();
                hdHistory=asset.Assembly.GetType("UnityEngine.Rendering.HighDefinition.HDCamera",true).GetMethod("GetOrCreate");
                hands.enabled=false;
                scene.cullingMask |= 1<<9;
                RenderPipelineManager.beginCameraRendering += Begin;
                RenderPipelineManager.endCameraRendering += End;
            }
            else if(universal)
            {
                Require(GraphicsSettings.currentRenderPipeline != null &&
                        GraphicsSettings.currentRenderPipeline.GetType().Name=="UniversalRenderPipelineAsset",
                        "Universal pipeline unavailable");
                overlay=Array.IndexOf(Environment.GetCommandLineArgs(),"-stack-overlay")>=0;
                var type=Type.GetType(
                    "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime",true);
                var data=scene.gameObject.AddComponent(type);
                if(overlay)
                {
                    var extra=hands.gameObject.AddComponent(type);
                    var mode=type.GetProperty("renderType");
                    mode.SetValue(extra,Enum.Parse(mode.PropertyType,"Overlay"),null);
                    ((System.Collections.IList)type.GetProperty("cameraStack").GetValue(data,null)).Add(hands);
                }
                else
                {
                    hands.enabled=false;
                    scene.cullingMask |= 1<<9;
                }
                RenderPipelineManager.beginCameraRendering += Begin;
                RenderPipelineManager.endCameraRendering += End;
            }
            else Camera.onPreRender += Observe;
            if(injected) return;
            var dll = Assembly.LoadFrom(Path.Combine(Application.dataPath, "..", "UnityVRInjector.dll"));
            for(int i=0;i<4;i++) calibration[i]=new StackCalibration(dll,i%2,i>=2);
            state = dll.GetType("Ugevr.CameraState", true);
            worldMode = Enum.Parse(dll.GetType("Ugevr.CameraTransformRestoration",true),"World");
            if(Srp) pipelinePass=Activator.CreateInstance(dll.GetType(highDefinition?"Ugevr.HighDefinitionCameraPass":"Ugevr.UniversalCameraPass",true));
            render = (Srp?pipelinePass.GetType():dll.GetType("Ugevr.ViewmodelPass", true)).GetMethod(overlay?"RenderStack":"Render");
            var viewport = dll.GetType("Ugevr.CameraViewport", true);
            selector = viewport.GetMethod("Parse").Invoke(null, new object[]{"0,0,0,0.5,1",Srp && !overlay?"":"Player,Hands"});
            if(overlay) viewport.GetProperty("UniversalStack").SetValue(selector,true,null);
            find = viewport.GetMethod("Find");
            Quad(8, new Color(1,1,0), new Vector3(-2.32f,0,2), .125f);
            Quad(8, Color.magenta, new Vector3(2.32f,0,2), .125f);
            for(int i=0;i<2;i++)
            {
                targets[i] = new RenderTexture(Size,Size,24,RenderTextureFormat.ARGB32);
                Require(targets[i].Create(),"Failed to allocate eye target");
            }
            pixels = new Texture2D(Size,Size,TextureFormat.RGB24,false);
        }
        catch(Exception e) { Fail(e); }
    }

    void Begin(ScriptableRenderContext context,Camera camera)
    {
        if(highDefinition && (measuring || (injected && camera!=map && camera.targetTexture!=null)))
        {
            int eye=String.IsNullOrEmpty(order)?0:1;
            var history=hdHistory.Invoke(null,new object[]{camera,0});
            bool replacement=injected && hdEyes[eye]==null;
            hdMismatch |= camera==scene || camera.enabled || (!injected && camera.targetTexture!=targets[eye]) ||
                (histories[eye]!=null && (replacement ? ReferenceEquals(history,histories[eye]) :
                    !ReferenceEquals(history,histories[eye]) || hdEyes[eye]!=camera));
            if(injected) ObserveReset(history,eye);
            hdEyes[eye]=camera;
            histories[eye]=history;
            order+="B";
            return;
        }
        if(measuring || (injected && camera!=map && camera.targetTexture!=null)) order+=camera==scene?"B":camera==hands?"H":"?";
    }
    void End(ScriptableRenderContext context,Camera camera)
    {
        if(highDefinition && (measuring || (injected && camera!=map && camera.targetTexture!=null)))
        {
            int eye=order.Length==1?0:1;
            hdMismatch |= camera!=hdEyes[eye];
            if(injected || pairs>=6)
            {
                try { SnapshotMotion(context,camera,eye); }
                catch(Exception ex) { Fail(ex); }
            }
            order+="E";
            return;
        }
        if(measuring || (injected && camera!=map && camera.targetTexture!=null)) order+=camera==scene?"E":camera==hands?"F":"?";
    }

    void OverrideProjection(ScriptableRenderContext context,Camera camera)
    {
        if(highDefinition || camera==(overlay?hands:scene)) camera.projectionMatrix=Matrix4x4.Perspective(45,1,.3f,100);
    }

    void CheckPipelineFault(object pipeline)
    {
        var saved=scene.projectionMatrix;
        var childSaved=hands.projectionMatrix;
        bool rejected=false;
        using((IDisposable)Activator.CreateInstance(state,new object[]{scene}))
        {
            scene.targetTexture=targets[0];
            scene.projectionMatrix=calibration[0].Projection(.3f,100);
            RenderPipelineManager.beginCameraRendering+=OverrideProjection;
            try { render.Invoke(pipelinePass,highDefinition?new object[]{scene,null,pipeline,0}:overlay?
                new object[]{scene,null,pipeline,hands,calibration[0].Projection(.01f,1)}:
                new object[]{scene,null,pipeline}); }
            catch(TargetInvocationException e)
            {
                if(!(e.InnerException is InvalidOperationException) ||
                   !e.InnerException.Message.Contains("eye camera callbacks")) throw;
                rejected=true;
            }
            finally { RenderPipelineManager.beginCameraRendering-=OverrideProjection; }
        }
        Require(rejected && scene.targetTexture==null && scene.projectionMatrix==saved &&
                hands.targetTexture==null && hands.projectionMatrix==childSaved && hands.rect.Equals(scene.rect),
                "Pipeline callback override was not rejected and restored");
        faultRestored=true;
    }

    void Observe(Camera camera)
    {
        if(injected && camera!=map && camera.targetTexture!=null)
            order += camera==scene?"S":camera==hands?"H":"?";
        if(measuring) order += camera==scene?"S":camera==hands?"H":"?";
    }

    void ClearSceneColor(Camera camera)
    {
        if(camera==hands) camera.clearFlags = CameraClearFlags.Color;
    }

    void CheckFault()
    {
        var desktop = hands.rect;
        var saved = hands.projectionMatrix;
        bool rejected = false;
        scene.targetTexture = targets[0];
        Camera.onPreRender += ClearSceneColor;
        try
        {
            render.Invoke(null,new object[]{scene,hands,targets[0],scene.worldToCameraMatrix,
                Matrix4x4.Perspective(90,1,.01f,1),0});
        }
        catch(TargetInvocationException e)
        {
            var cause = e.InnerException as InvalidOperationException;
            if(cause==null || !cause.Message.Contains("Viewmodel camera changed during eye rendering")) throw;
            rejected = true;
        }
        finally
        {
            Camera.onPreRender -= ClearSceneColor;
            scene.targetTexture = null;
        }
        Require(rejected && hands.clearFlags==CameraClearFlags.Depth && hands.targetTexture==null &&
                hands.rect.Equals(desktop) && hands.projectionMatrix==saved,"Fault recovery failed");
        faultRestored = true;
    }

    void Update()
    {
        if(done) return;
        if(injected)
        {
            if(!String.IsNullOrEmpty(order))
            {
                var desktop = new Rect(0,0,.5f,1);
                bool restored = scene.targetTexture==null && hands.targetTexture==null &&
                    scene.rect.Equals(desktop) && hands.rect.Equals(desktop) &&
                    scene.transform.position==Vector3.zero && scene.transform.rotation==Quaternion.identity &&
                    map.targetTexture==mapTarget && map.cullingMask==(1<<10);
                if(highDefinition)
                {
                    restored &= !hdMismatch && hdEyes[0]!=null && hdEyes[1]!=null &&
                        hdEyes[0].targetTexture==null && hdEyes[1].targetTexture==null &&
                        histories[0]!=null && histories[1]!=null && !ReferenceEquals(histories[0],histories[1]);
                    if(restored)
                    {
                        try { VerifyTemporal(); }
                        catch(Exception error) { Fail(error); return; }
                    }
                    if(restored) Debug.Log("STACK_HD "+gameFrame+" "+hdEyes[0].GetInstanceID()+" "+hdEyes[1].GetInstanceID());
                }
                Debug.Log("STACK_FRAME "+gameFrame+" "+ticks+" "+order+" "+restored);
            }
            order="";
            gameFrame=Time.frameCount;
            moving.position=new Vector3(-.5f+(++ticks%61)/240f,0,2);
            if(Time.realtimeSinceStartup>180) Fail(new TimeoutException("Injected player deadline"));
            return;
        }
        ++ticks;
        float x=highDefinition && ticks>6 ? -.625f+(ticks-7)/32f : -.5f + .125f*((ticks-1)%3);
        moving.position = new Vector3(x,0,2);
    }

    // Negative control outside the measured pair. A fixed desktop culling
    // matrix hides the left marker despite the wider canted projection.
    void CheckFixedCulling()
    {
        using ((IDisposable)Activator.CreateInstance(state,new object[]{scene}))
        {
            calibration[2].Apply(scene.transform);
            scene.rect = new Rect(0,0,1,1);
            scene.targetTexture = targets[0];
            scene.projectionMatrix = calibration[2].Projection(.3f,100);
            scene.Render();
            int red=0, yellow=0;
            foreach(var p in ReadEye(0))
            {
                if(p.r>200 && p.g<20) red++;
                if(p.r>200 && p.g>200) yellow++;
            }
            Require(red>0 && yellow==0,"Fixed desktop culling control did not hide the edge marker");
            edgeCulled=true;
        }
    }

    void LateUpdate()
    {
        if(done || injected) return;
        try
        {
            Require(ticks==pairs+1,"Simulation tick count changed");
            Require((Camera)find.Invoke(selector,null)==scene &&
                    (Camera)selector.GetType().GetProperty("Viewmodel").GetValue(selector,null)==(Srp && !overlay?null:hands),
                    "Stack selection failed");
            object pipeline=Srp?pipelinePass.GetType().GetMethod("Select").Invoke(pipelinePass,null):null;
            if(pairs==0)
            {
                if(Srp) CheckPipelineFault(pipeline);
                else CheckFault();
            }
            bool temporal=highDefinition && pairs>=6;
            if(temporal && pairs==6) EnableTemporal();
            bool canted=pairs>=3 && !temporal;
            var fixedCull=Matrix4x4.Perspective(55,1,.3f,100)*scene.worldToCameraMatrix;
            if(canted && !Srp) scene.cullingMatrix=fixedCull;
            if(pairs==3 && !Srp) CheckFixedCulling();
            order = "";
            measuring = true;
            var desktop = scene.rect;
            var saved = hands.projectionMatrix;
            using (var restore=(IDisposable)Activator.CreateInstance(state,
                       new object[]{scene,null,worldMode,null,canted && !Srp}))
            {
                for(int i=0;i<2;i++)
                {
                    var optics = calibration[i+(canted?2:0)];
                    optics.Apply(scene.transform);
                    scene.rect = new Rect(0,0,1,1);
                    scene.targetTexture = targets[i];
                    scene.projectionMatrix = optics.Projection(.3f,100);
                    if(highDefinition)
                    {
                        render.Invoke(pipelinePass,new object[]{scene,null,pipeline,i});
                        Require(hdEyes[i]!=null && hdEyes[i].targetTexture==null,"HDRP retained an eye target");
                        continue;
                    }
                    if(universal)
                    {
                        render.Invoke(pipelinePass,overlay?
                            new object[]{scene,null,pipeline,hands,optics.Projection(hands.nearClipPlane,hands.farClipPlane)}:
                            new object[]{scene,null,pipeline});
                        Require(hands.targetTexture==null && hands.rect.Equals(desktop) &&
                                hands.projectionMatrix==saved,"URP child restoration failed");
                        continue;
                    }
                    if(canted) state.GetMethod("PrepareEyeCulling").Invoke(restore,null);
                    scene.Render();
                    if(canted) state.GetMethod("VerifyEyeCulling").Invoke(restore,null);
                    var child = optics.Projection(hands.nearClipPlane,hands.farClipPlane);
                    render.Invoke(null,new object[]{scene,hands,targets[i],scene.worldToCameraMatrix,child,0});
                    Require(hands.targetTexture==null && hands.rect.Equals(desktop) &&
                            hands.projectionMatrix==saved,"Child restoration failed");
                }
            }
            measuring = false;
            if(highDefinition)
                Require(!hdMismatch && histories[0]!=null && histories[1]!=null &&
                        !ReferenceEquals(histories[0],histories[1]),"HDRP eye histories missing, changed or shared");
            Require(Srp || !canted || scene.cullingMatrix==fixedCull,"Desktop culling matrix lost");
            Require(order==(overlay?"BEHFBEHF":Srp?"BEBE":"SHSH") && ticks==pairs+1,"Unexpected manual camera order " + order);
            Require(scene.targetTexture==null && scene.rect.Equals(desktop) &&
                    scene.transform.position==Vector3.zero && scene.transform.rotation==Quaternion.identity &&
                    map.targetTexture==mapTarget &&
                    map.rect.Equals(desktop) && map.cullingMask==(1<<10),"Scene or map restoration failed");
            // Read both targets only after the second draw to catch eye aliasing.
            if(temporal) VerifyTemporal();
            else for(int eye=0;eye<2;eye++) Measure(eye);
            if(++pairs==(highDefinition?22:6))
            {
                if(highDefinition) ((IDisposable)pipelinePass).Dispose();
                done = true;
                Debug.Log("STACK_RESULT " + JsonUtility.ToJson(new Result {
                    unity=Application.unityVersion, highDefinition=highDefinition, universal=universal, overlay=overlay, ticks=ticks, pairs=pairs, maxPixelError=maxError,
                    temporalPairs=temporalPairs, maxTemporalError=maxTemporalError,
                    faultRestored=faultRestored, cantedEyes=cantedEyes, edgeCulled=edgeCulled
                }));
                Application.Quit(0);
            }
        }
        catch(Exception e) { Fail(e); }
    }

    Color32[] ReadEye(int eye)
    {
        var prior = RenderTexture.active;
        try
        {
            RenderTexture.active = targets[eye];
            pixels.ReadPixels(new Rect(0,0,Size,Size),0,0);
        }
        finally { RenderTexture.active = prior; }
        return pixels.GetPixels32();
    }

    void Measure(int eye)
    {
        var colors = ReadEye(eye);
        if(pairs>=3) { MeasureCanted(eye,colors); return; }
        int red=0, green=0, blue=0;
        float rx=0, gx=0;
        for(int i=0;i<colors.Length;i++)
        {
            float x = i%Size + .5f;
            if(colors[i].r>200) { red++; rx+=x; }
            if(colors[i].g>200) { green++; gx+=x; }
            if(colors[i].b>200) blue++;
        }
        if(red!=256 || green!=256 || blue!=0)
            Debug.Log("STACK_PIXELS center="+colors[128*Size+128]+" scene="+colors[128*Size+106]+
                      " hands="+colors[128*Size+176]+" shaderSupported="+shader.isSupported);
        Require(red==256 && green==256 && blue==0,
                "Unexpected layer coverage " + red + "/" + green + "/" + blue);
        float eyeX = eye==0 ? -.032f : .032f;
        float center = eye==0 ? 136 : 124;
        float expectedRed = center + 64*(-.5f+.125f*pairs-eyeX);
        float expectedGreen = center + 256*(.125f-eyeX);
        maxError = Mathf.Max(maxError,Mathf.Abs(rx/red-expectedRed),Mathf.Abs(gx/green-expectedGreen));
        Require(maxError<=.51f,"Eye centroid error " + maxError);
    }

    // Project world-space corners independently of Unity and injector math.
    // D3D11 snaps vertices to 1/256 pixel before rasterizing. For example
    // the moving red quad crosses pixel (112,111) only before that snap.
    struct QuadBounds
    {
        readonly double left,right,bottomL,bottomR,topL,topR;
        static double Snap(double value) { return Math.Round(value*256)/256; }

        public QuadBounds(int sign,double x,double z,double half)
        {
            double angle = sign*Math.PI/36;
            double sin=Math.Sin(angle), cos=Math.Cos(angle);
            double l=x-half-(.014+sign*.028), r=l+2*half;
            double zl=z*cos+l*sin, zr=z*cos+r*sin;
            double cx=sign<0 ? 136 : 124, cy=sign<0 ? 120 : 132;
            left=Snap(cx+128*(l*cos-z*sin)/zl);
            right=Snap(cx+128*(r*cos-z*sin)/zr);
            bottomL=Snap(cy+128*(-half-.0105)/zl);
            bottomR=Snap(cy+128*(-half-.0105)/zr);
            topL=Snap(cy+128*(half-.0105)/zl);
            topR=Snap(cy+128*(half-.0105)/zr);
        }

        public bool Contains(double x,double y)
        {
            if(x<left || x>=right) return false;
            double t=(x-left)/(right-left);
            return y>bottomL+t*(bottomR-bottomL) && y<=topL+t*(topR-topL);
        }
    }

    void MeasureCanted(int eye,Color32[] colors)
    {
        int sign = eye==0 ? -1 : 1;
        var movingQuad=new QuadBounds(sign,-.5+.125*(pairs-3),2,.125);
        var handQuad=new QuadBounds(sign,.125,.5,.03125);
        var edgeQuad=new QuadBounds(sign,sign*2.32,2,.0625);
        int mismatch=0, edge=0, red=0, green=0;
        for(int x=0;x<Size;x++)
        {
            for(int y=0;y<Size;y++)
            {
                int expected=0;
                if(movingQuad.Contains(x+.5,y+.5)) { expected=1; red++; }
                if(handQuad.Contains(x+.5,y+.5)) { expected=2; green++; }
                if(edgeQuad.Contains(x+.5,y+.5)) { expected=eye==0 ? 3 : 5; edge++; }
                Color32 pixel = colors[y*Size+x];
                int actual = (pixel.r>200?1:0) | (pixel.g>200?2:0) | (pixel.b>200?4:0);
                if(actual!=expected) mismatch++;
            }
        }
        Require(red>0 && green>0 && edge>0 && mismatch==0,
                "Canted pair "+pairs+" eye "+eye+" mismatched pixels "+mismatch+" edge area "+edge);
        cantedEyes++;
    }

    [Serializable] sealed class Result
    {
        public string unity;
        public int ticks,pairs,cantedEyes,temporalPairs;
        public float maxPixelError,maxTemporalError;
        public bool faultRestored,edgeCulled,universal,overlay,highDefinition;
    }
    void OnDestroy()
    {
        ReleaseMotion();
        Camera.onPreRender -= Observe;
        RenderPipelineManager.beginCameraRendering -= Begin;
        RenderPipelineManager.endCameraRendering -= End;
    }
    void Fail(Exception e)
    {
        done = true;
        Debug.LogError("STACK_FAILURE " + e.GetBaseException());
        Application.Quit(1);
    }
}
