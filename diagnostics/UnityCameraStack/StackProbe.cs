using System;
using System.IO;
using System.Reflection;
using UnityEngine;

// A controlled Built-in player. The scene and readback oracle are test code.
// Resolve the actual injector assembly without starting a VR runtime.
public sealed class StackProbe : MonoBehaviour
{
    public Shader shader;
    const int Size = 256;
    Camera scene, hands, map;
    RenderTexture mapTarget;
    Transform moving;
    readonly RenderTexture[] targets = new RenderTexture[2];
    Texture2D pixels;
    Type state;
    MethodInfo render, find;
    object selector;
    bool measuring, done, faultRestored;
    string order;
    int ticks, pairs;
    float maxError;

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
        obj.GetComponent<Renderer>().sharedMaterial = new Material(shader) { color = color };
        return obj.transform;
    }

    void Start()
    {
        try
        {
            Require(SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11,
                    "Expected D3D11");
            var dll = Assembly.LoadFrom(Path.Combine(Application.dataPath, "..", "UnityVRInjector.dll"));
            state = dll.GetType("Ugevr.CameraState", true);
            render = dll.GetType("Ugevr.ViewmodelPass", true).GetMethod("Render");
            var viewport = dll.GetType("Ugevr.CameraViewport", true);
            selector = viewport.GetMethod("Parse").Invoke(null, new object[]{"0,0,0,0.5,1","Player,Hands"});
            find = viewport.GetMethod("Find");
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
            for(int i=0;i<2;i++)
            {
                targets[i] = new RenderTexture(Size,Size,24,RenderTextureFormat.ARGB32);
                Require(targets[i].Create(),"Failed to allocate eye target");
            }
            pixels = new Texture2D(Size,Size,TextureFormat.RGB24,false);
            Camera.onPreRender += Observe;
        }
        catch(Exception e) { Fail(e); }
    }

    void Observe(Camera camera)
    {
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
        ++ticks;
        moving.position = new Vector3(-.5f + .125f*(ticks-1),0,2);
    }

    void LateUpdate()
    {
        if(done) return;
        try
        {
            Require(ticks==pairs+1,"Simulation tick count changed");
            Require((Camera)find.Invoke(selector,null)==scene &&
                    (Camera)selector.GetType().GetProperty("Viewmodel").GetValue(selector,null)==hands,
                    "Stack selection failed");
            if(pairs==0) CheckFault();
            order = "";
            measuring = true;
            var desktop = scene.rect;
            var saved = hands.projectionMatrix;
            using ((IDisposable)Activator.CreateInstance(state,new object[]{scene}))
            {
                for(int i=0;i<2;i++)
                {
                    float x = i==0 ? -.032f : .032f;
                    float shift = i==0 ? -.0625f : .03125f;
                    scene.transform.position = new Vector3(x,0,0);
                    scene.rect = new Rect(0,0,1,1);
                    scene.targetTexture = targets[i];
                    var projection = Matrix4x4.Perspective(90,1,.3f,100);
                    projection[0,2] = shift;
                    scene.projectionMatrix = projection;
                    scene.Render();
                    var child = Matrix4x4.Perspective(90,1,hands.nearClipPlane,hands.farClipPlane);
                    child[0,2] = shift;
                    render.Invoke(null,new object[]{scene,hands,targets[i],scene.worldToCameraMatrix,child,0});
                    Require(hands.targetTexture==null && hands.rect.Equals(desktop) &&
                            hands.projectionMatrix==saved,"Child restoration failed");
                }
            }
            measuring = false;
            Require(order=="SHSH" && ticks==pairs+1,"Unexpected manual camera order " + order);
            Require(scene.targetTexture==null && scene.rect.Equals(desktop) &&
                    scene.transform.position==Vector3.zero && map.targetTexture==mapTarget &&
                    map.rect.Equals(desktop) && map.cullingMask==(1<<10),"Scene or map restoration failed");
            // Read both targets only after the second draw to catch eye aliasing.
            for(int eye=0;eye<2;eye++) Measure(eye);
            if(++pairs==3)
            {
                done = true;
                Debug.Log("STACK_RESULT " + JsonUtility.ToJson(new Result {
                    unity=Application.unityVersion, ticks=ticks, pairs=pairs, maxPixelError=maxError,
                    faultRestored=faultRestored
                }));
                Application.Quit(0);
            }
        }
        catch(Exception e) { Fail(e); }
    }

    void Measure(int eye)
    {
        var prior = RenderTexture.active;
        try
        {
            RenderTexture.active = targets[eye];
            pixels.ReadPixels(new Rect(0,0,Size,Size),0,0);
        }
        finally { RenderTexture.active = prior; }
        var colors = pixels.GetPixels32();
        int red=0, green=0, blue=0;
        float rx=0, gx=0;
        for(int i=0;i<colors.Length;i++)
        {
            float x = i%Size + .5f;
            if(colors[i].r>200) { red++; rx+=x; }
            if(colors[i].g>200) { green++; gx+=x; }
            if(colors[i].b>200) blue++;
        }
        Require(red==256 && green==256 && blue==0,
                "Unexpected layer coverage " + red + "/" + green + "/" + blue);
        float eyeX = eye==0 ? -.032f : .032f;
        float center = eye==0 ? 136 : 124;
        float expectedRed = center + 64*(-.5f+.125f*pairs-eyeX);
        float expectedGreen = center + 256*(.125f-eyeX);
        maxError = Mathf.Max(maxError,Mathf.Abs(rx/red-expectedRed),Mathf.Abs(gx/green-expectedGreen));
        Require(maxError<=.51f,"Eye centroid error " + maxError);
    }

    [Serializable] sealed class Result
    {
        public string unity;
        public int ticks,pairs;
        public float maxPixelError;
        public bool faultRestored;
    }
    void OnDestroy() { Camera.onPreRender -= Observe; }
    void Fail(Exception e)
    {
        done = true;
        Debug.LogError("STACK_FAILURE " + e.GetBaseException());
        Application.Quit(1);
    }
}
