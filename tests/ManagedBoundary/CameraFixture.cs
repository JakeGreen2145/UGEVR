using UnityEngine.SceneManagement;
// Model camera restoration and lifetime signals. Native Unity destruction and
// Camera.Render behavior still require a running player.
namespace UnityEngine
{
    public class Object
    {
        static int nextId;
        readonly int id=++nextId;
        public bool Destroyed;
        public static implicit operator bool(Object value) => value!=null;
        public int? InstanceIdOverride;
        public int InstanceIdQueries;
        public int NameQueries;
        string savedName="fixture";
        public string name {get {++NameQueries;return savedName;} set {savedName=value;}}
        public HideFlags hideFlags;
        public int GetInstanceID() { ++InstanceIdQueries;return InstanceIdOverride ?? id; }
        public static Object[] FindObjectsOfType(System.Type type) { return type==typeof(Canvas)?Canvas.Instances.ToArray():new Object[0]; }
        public static void DontDestroyOnLoad(Object value) {}
        public static void Destroy(Object value) {value.Destroyed=true;}
        public static bool operator ==(Object a,Object b) { return (System.Object.ReferenceEquals(a,null) || a.Destroyed)?(System.Object.ReferenceEquals(b,null) || b.Destroyed):System.Object.ReferenceEquals(a,b); }
        public static bool operator !=(Object a,Object b) { return !(a==b); }
        public override bool Equals(object other) { return System.Object.ReferenceEquals(this,other); }
        public override int GetHashCode() { return id; }
    }
    public enum HideFlags {None=0,HideInHierarchy=1,DontSave=52,HideAndDontSave=61}
    public class GameObject : Object
    {
        public T AddComponent<T>() where T:Component,new() => new T {gameObject=this};
        public Component AddComponent(System.Type type)
        {
            var component=(Component)System.Activator.CreateInstance(type);
            component.gameObject=this;
            return component;
        }
        public GameObject() {}
        public GameObject(string name) {this.name=name;}
        Transform cachedTransform;
        public Transform ObservedTransform;
        public Transform transform {get {if(ObservedTransform!=null)return ObservedTransform;if(cachedTransform==null) cachedTransform=new Transform {gameObject=this};return cachedTransform;}}
        public Component[] AdditionalComponents=new Component[0];
        public T[] GetComponents<T>() {var found=new System.Collections.Generic.List<T>();if(transform is T) found.Add((T)(object)transform);foreach(Component component in AdditionalComponents) if(component is T) found.Add((T)(object)component);return found.ToArray();}
        int savedLayer;
        public System.Action<int> LayerSetter;
        public bool activeSelf=true;
        public int layer {get {return savedLayer;} set {if(LayerSetter!=null) LayerSetter(value);savedLayer=value;}}
        Scene savedScene=new Scene {Valid=true,isLoaded=true};
        public int SceneQueries;
        public Scene scene {get {++SceneQueries;return savedScene;} set {savedScene=value;}}
        public bool activeInHierarchy=true;
        public Transform[] HierarchyTransforms=new Transform[0];
        public int HierarchyQueries;
        public bool? LastIncludeInactive;
        public System.Action HierarchyQueryAction;
        public T[] GetComponentsInChildren<T>(bool includeInactive)
        {
            ++HierarchyQueries;LastIncludeInactive=includeInactive;if(HierarchyQueryAction!=null) HierarchyQueryAction();
            if(typeof(T)!=typeof(Transform)) throw new System.NotSupportedException();
            return (T[])(object)HierarchyTransforms;
        }
    }
    public class Component : Object
    {
        public GameObject gameObject=new GameObject();
        public Component[] AttachedComponents=new Component[0];
        public int ComponentInventoryQueries;
        public T[] GetComponents<T>()
        {
            ++ComponentInventoryQueries;
            var found=new System.Collections.Generic.List<T>();
            foreach(Component component in AttachedComponents) if(component is T) found.Add((T)(object)component);
            return found.ToArray();
        }
        public void GetComponents<T>(System.Collections.Generic.List<T> results)
        {
            ++ComponentInventoryQueries;
            results.Clear();
            foreach(Component component in AttachedComponents) if(component is T) results.Add((T)(object)component);
        }
    }
    public class Renderer : Component
    {
        public bool enabled=true;
        public Bounds bounds;
        public Material sharedMaterial;
        public Rendering.ShadowCastingMode shadowCastingMode;
    }
    public static class Resources
    {
        public static System.Collections.Generic.List<Object> Extras=new System.Collections.Generic.List<Object>();
        public static System.Collections.Generic.List<System.Type> QueryTypes=new System.Collections.Generic.List<System.Type>();
        public static Object[] FindObjectsOfTypeAll(System.Type type)
        {
            QueryTypes.Add(type);
            var found=new System.Collections.Generic.List<Object>();
            var canvasObjects=new System.Collections.Generic.HashSet<GameObject>();
            foreach(var canvas in Canvas.Instances)
            {
                if(type==typeof(Transform)) found.AddRange(canvas.Rects);
                if(type==typeof(CanvasRenderer)) found.AddRange(canvas.Renderers);
                if(type==typeof(GameObject))
                {
                    canvasObjects.Add(canvas.gameObject);
                    foreach(var rect in canvas.Rects) if(rect!=null) canvasObjects.Add(rect.gameObject);
                    foreach(var renderer in canvas.Renderers) if(renderer!=null) canvasObjects.Add(renderer.gameObject);
                }
            }
            if(type==typeof(GameObject)) found.AddRange(canvasObjects);
            foreach(var item in Extras)
            {
                if(type.IsInstanceOfType(item)) found.Add(item);
                else if(type==typeof(GameObject) && item is Component) found.Add(((Component)item).gameObject);
            }
            return found.ToArray();
        }
    }
    public static class LayerMask {public static System.Func<int,string> Name;public static string LayerToName(int layer) {return Name==null?"":Name(layer);} }
    public struct Vector2 { public float x,y; public Vector2(float x,float y) {this.x=x;this.y=y;} }
    public class RectOffset {public int left,right,top,bottom;}
    public struct Vector3 {
        public float x,y,z; public Vector3(float x,float y,float z) {this.x=x;this.y=y;this.z=z;}
        public float sqrMagnitude {get {return x*x+y*y+z*z;}}
        public static Vector3 operator +(Vector3 a,Vector3 b) {return new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);}
        public static Vector3 operator -(Vector3 a,Vector3 b) {return new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);}
        public static Vector3 operator *(Vector3 a,float b) {return new Vector3(a.x*b,a.y*b,a.z*b);}
        public static bool operator ==(Vector3 a,Vector3 b) {var d=new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);return d.sqrMagnitude<9.9999994E-11f;}
        public static bool operator !=(Vector3 a,Vector3 b) {return !(a==b);}
        public override bool Equals(object other) {return other is Vector3 v && x==v.x && y==v.y && z==v.z;}
        public override int GetHashCode() {return x.GetHashCode()^y.GetHashCode()^z.GetHashCode();}
    }
    public partial struct Quaternion {
        public float x,y,z,w; public Quaternion(float x,float y,float z,float w) {this.x=x;this.y=y;this.z=z;this.w=w;}
        public static float Dot(Quaternion a,Quaternion b) {return a.x*b.x+a.y*b.y+a.z*b.z+a.w*b.w;}
        public static bool operator ==(Quaternion a,Quaternion b) {return Dot(a,b)>.999999f;}
        public static bool operator !=(Quaternion a,Quaternion b) {return !(a==b);}
        public override bool Equals(object other) {return other is Quaternion q && x==q.x && y==q.y && z==q.z && w==q.w;}
        public override int GetHashCode() {return x.GetHashCode()^y.GetHashCode()^z.GetHashCode()^w.GetHashCode();}
    }
    public struct Matrix4x4
    {
        public static Matrix4x4 identity => default;
        public float Marker;
        public float[] Elements;
        float m00, m10, m20, m30, m01, m11, m21, m31, m02, m12, m22, m32, m03, m13, m23, m33;
        bool hasInline;
        public static Matrix4x4 Frustum(float left,float right,float bottom,float top,float near,float far)
        {
            var m=new Matrix4x4();
            m[0,0]=2*near/(right-left); m[0,2]=(right+left)/(right-left);
            m[1,1]=2*near/(top-bottom); m[1,2]=(top+bottom)/(top-bottom);
            m[2,2]=-(far+near)/(far-near); m[2,3]=-2*far*near/(far-near);
            m[3,2]=-1;
            return m;
        }
        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b)
        {
            var result = new Matrix4x4();
            for(int col=0;col<4;col++)
                for(int row=0;row<4;row++)
                {
                    float sum=0;
                    for(int k=0;k<4;k++)
                        sum+=a[row,k]*b[k,col];
                    result[row,col]=sum;
                }
            return result;
        }
        public float this[int i]
        {
            get
            {
                if (Elements!=null) return Elements[i];
                if (!hasInline) return i==0?Marker:0;
                switch(i)
                {
                    case 0: return m00; case 1: return m10; case 2: return m20; case 3: return m30;
                    case 4: return m01; case 5: return m11; case 6: return m21; case 7: return m31;
                    case 8: return m02; case 9: return m12; case 10: return m22; case 11: return m32;
                    case 12: return m03; case 13: return m13; case 14: return m23; case 15: return m33;
                    default: throw new System.IndexOutOfRangeException();
                }
            }
        }
        public float this[int row,int column]
        {
            get { return this[row+4*column]; }
            set
            {
                if (Elements!=null)
                {
                    // A write to a Unity matrix copy cannot mutate the saved matrix.
                    Elements=(float[])Elements.Clone();
                    Elements[row+4*column]=value;
                    return;
                }
                if (!hasInline && Marker!=0) { m00=Marker; Marker=0; }
                hasInline=true;
                switch(row+4*column)
                {
                    case 0: m00=value; break; case 1: m10=value; break; case 2: m20=value; break; case 3: m30=value; break;
                    case 4: m01=value; break; case 5: m11=value; break; case 6: m21=value; break; case 7: m31=value; break;
                    case 8: m02=value; break; case 9: m12=value; break; case 10: m22=value; break; case 11: m32=value; break;
                    case 12: m03=value; break; case 13: m13=value; break; case 14: m23=value; break; case 15: m33=value; break;
                    default: throw new System.IndexOutOfRangeException();
                }
            }
        }
    }
    public struct Rect { public float x,y,width,height;public Rect(float x,float y,float width,float height){this.x=x;this.y=y;this.width=width;this.height=height;} }
    public partial class Shader : Object
    {
        public bool isSupported = true;
        internal static readonly Shader UberPost = new Shader();
        public static Shader Find(string name) => name == "Hidden/Universal Render Pipeline/UberPost" ? UberPost : null;
    }
    public class Texture : Object {}
    public class Sprite : Object {public Texture texture;}
    public class Material : Object
    {
        public float Alpha=1;
        public bool HasProperty(int id) => id==Shader.PropertyToID("_Color");
        public Color GetColor(int id) => new Color {a=Alpha};
        public Shader shader;
        public Texture mainTexture;
        public Material() : this(new Shader()) {}
        public Material(Shader shader) { this.shader = shader; }
        public int FindPass(string pass) => pass == "HiddenAreaDepth" ? 0 : -1;
    }
    public struct Color { public float r,g,b,a;public static Color clear {get {return new Color();}} }
    public enum RenderTextureFormat {ARGB32,ARGBHalf,Shadowmap}
    public partial class RenderTexture : Texture
    {
        public int depth = 24;
        public Rendering.TextureDimension dimension = Rendering.TextureDimension.Tex2D;
        public int width,height;
        public bool created=true,sRGB;
        public int antiAliasing=1;
        public RenderTextureFormat format;
        public bool IsCreated() { return created; }
        public virtual System.IntPtr GetNativeTexturePtr() => throw new System.InvalidOperationException("Unexpected native texture read");
        static RenderTexture savedActive;
        public static int ActiveQueries;
        public static bool ThrowActive;
        public static RenderTexture active {get {++ActiveQueries;if(ThrowActive) throw new System.InvalidOperationException();return savedActive;} set {savedActive=value;}}
    }
    public enum StereoTargetEyeMask {None=0,Left=1,Right=2,Both=3}
    public enum CameraClearFlags { Skybox=1, Color=2, SolidColor=Color, Depth=3, Nothing=4 }
    public class Transform : Component
    {
        public int childCount;
        public virtual Vector3 localScale {get;set;}
        public virtual Vector3 position {get {return localPosition;} set {localPosition=value;} }
        public virtual Vector3 localPosition {get;set;}
        public virtual Quaternion rotation {get {return localRotation;} set {localRotation=value;} }
        Quaternion savedLocalRotation;
        public System.Func<Quaternion,Quaternion> LocalRotationSetter;
        public virtual Quaternion localRotation {get {return savedLocalRotation;} set {savedLocalRotation=LocalRotationSetter==null?value:LocalRotationSetter(value);} }
        public Transform parent;
        int sibling;
        public int GetSiblingIndex() { return sibling; }
        public void SetSiblingIndex(int index) { sibling=index; }
        public virtual void SetParent(Transform next, bool keepWorld)
        {
            if(parent!=null) --parent.childCount;
            parent=next;
            sibling=parent==null?0:parent.childCount++;
        }
        public virtual Vector3 lossyScale {get;set;}=new Vector3(1,1,1);
        public virtual Matrix4x4 localToWorldMatrix {get;set;}
        public virtual Matrix4x4 worldToLocalMatrix {get;set;}
        public System.Func<Vector3,Vector3> InversePoint;
        public virtual Vector3 InverseTransformVector(Vector3 value) {return value;}
        public Vector3 InverseTransformPoint(Vector3 value) {if(InversePoint!=null)return InversePoint(value);return new Vector3(value.x-position.x,value.y-position.y,value.z-position.z);}
    }
    public class RectTransform : Transform
    {
        public Vector2 anchorMin,anchorMax,pivot,sizeDelta;
        Vector3 anchored,local;
        public Vector3 AnchorReference;
        public Vector3 WorldParentOffset;
        public Vector3 DerivedLocalReadOffset;
        public int AnchoredWrites;
        public int LocalReads;
        public bool RoundTripLocalOn3DWrite;
        public bool QuantizeAnchors;
        public Vector2 anchoredPosition
        {
            get {return new Vector2(anchored.x,anchored.y);}
            set
            {
                ++AnchoredWrites;
                anchored=new Vector3(value.x,value.y,local.z);
                local=new Vector3(value.x+AnchorReference.x,value.y+AnchorReference.y,local.z);
                if(QuantizeAnchors) localPosition=local;
            }
        }
        public Vector3 anchoredPosition3D
        {
            get {return new Vector3(anchored.x,anchored.y,localPosition.z);}
            set
            {
                anchoredPosition=new Vector2(value.x,value.y);
                if(RoundTripLocalOn3DWrite) localPosition=new Vector3(local.x,local.y,value.z);
                else local=new Vector3(local.x,local.y,value.z);
            }
        }
        public override Vector3 localPosition {get {++LocalReads;return new Vector3(local.x+DerivedLocalReadOffset.x,local.y+DerivedLocalReadOffset.y,local.z+DerivedLocalReadOffset.z);} set {local=value;anchored=new Vector3(value.x-AnchorReference.x,value.y-AnchorReference.y,value.z);} }
        public override Vector3 position
        {
            get {var value=localPosition;return new Vector3(value.x+WorldParentOffset.x,value.y+WorldParentOffset.y,value.z+WorldParentOffset.z);}
            set {localPosition=new Vector3(value.x-WorldParentOffset.x,value.y-WorldParentOffset.y,value.z-WorldParentOffset.z);}
        }
        public Rect rect {get {return new Rect {width=sizeDelta.x,height=sizeDelta.y};} }
        public enum Axis {Horizontal,Vertical}
        public void SetSizeWithCurrentAnchors(Axis axis,float value) {if(axis==Axis.Horizontal) sizeDelta.x=value;else sizeDelta.y=value;}
        public System.Action<Vector3[]> WorldCorners;
        public void GetWorldCorners(Vector3[] values){if(WorldCorners!=null){WorldCorners(values);return;}values[0]=position;values[1]=new Vector3(position.x,position.y+rect.height,position.z);values[2]=new Vector3(position.x+rect.width,position.y+rect.height,position.z);values[3]=new Vector3(position.x+rect.width,position.y,position.z);}
    }
    public class CanvasRenderer : Component
    {
        public bool CullValue,ClipValue,ThrowCull,ThrowInherited;
        public float AlphaValue=1,InheritedAlphaValue=1;
        public int NativeQueries;
        public bool cull {get {++NativeQueries;if(ThrowCull) throw new System.InvalidOperationException();return CullValue;}}
        public bool hasRectClipping {get {++NativeQueries;return ClipValue;}}
        public float GetAlpha() {++NativeQueries;return AlphaValue;}
        public float GetInheritedAlpha() {++NativeQueries;if(ThrowInherited) throw new System.InvalidOperationException();return InheritedAlphaValue;}
        public Color ColorValue=new Color {r=1,g=1,b=1,a=1};
        public Material[] Materials=new Material[0],PopMaterials=new Material[0];
        public int? ThrowMaterialSlot;
        public bool hasPopInstruction;
        public int materialCount {get {++NativeQueries;return Materials.Length;}}
        public int popMaterialCount {get {++NativeQueries;return PopMaterials.Length;}}
        public Material GetMaterial(int index){++NativeQueries;if(ThrowMaterialSlot==index)throw new System.InvalidOperationException();return Materials[index];}
        public Material GetPopMaterial(int index){++NativeQueries;return PopMaterials[index];}
        public Color GetColor(){++NativeQueries;return ColorValue;}
        public Vector2 clippingSoftness {get;set;}
        public int ClipEnables,ClipDisables;public Rect LastClip;
        public void EnableRectClipping(Rect rect){++ClipEnables;LastClip=rect;ClipValue=true;}
        public void DisableRectClipping(){++ClipDisables;ClipValue=false;}
    }
    public enum RenderMode {ScreenSpaceOverlay,ScreenSpaceCamera,WorldSpace}
    public class CanvasGroup : Behaviour
    {
        public bool ignoreParentGroups;
        float opacity=1;
        public System.Action<float> AlphaSetter;
        public float alpha
        {
            get { return opacity; }
            set { AlphaSetter?.Invoke(value); opacity=value; }
        }
    }
    public enum AdditionalCanvasShaderChannels {None=0,TexCoord1=1,Normal=2}
    public class Canvas : Component
    {
        public static System.Collections.Generic.List<Canvas> Instances=new System.Collections.Generic.List<Canvas>();
        public static System.Action ForceAction;
        public static void ForceUpdateCanvases() { if (ForceAction!=null) ForceAction(); }
        public bool isActiveAndEnabled=true,isRootCanvas=true;
        public int SettingsWrites;
        public System.Action SortingRead,SortingWrite;
        int display,order,layerId;
        bool sort,pixel,pixelOverride;
        AdditionalCanvasShaderChannels channels;
        float scale=1,pixels=100;
        public int targetDisplay {get=>display;set {++SettingsWrites;display=value;}}
        public int sortingOrder {get {SortingRead?.Invoke();return order;} set {++SettingsWrites;SortingWrite?.Invoke();order=value;}}
        public int sortingLayerID {get=>layerId;set {++SettingsWrites;layerId=value;}}
        public bool overrideSorting {get=>sort;set {++SettingsWrites;sort=value;}}
        public bool pixelPerfect {get=>pixel;set {++SettingsWrites;pixel=value;}}
        public bool overridePixelPerfect {get=>pixelOverride;set {++SettingsWrites;pixelOverride=value;}}
        public AdditionalCanvasShaderChannels additionalShaderChannels {get=>channels;set {++SettingsWrites;channels=value;}}
        public float scaleFactor {get=>scale;set {++SettingsWrites;scale=value;}}
        public float referencePixelsPerUnit {get=>pixels;set {++SettingsWrites;pixels=value;}}
        public float planeDistance;
        public Camera worldCamera;
        public System.Action<RenderMode> ModeSetter;
        RenderMode mode;
        public RenderMode renderMode {get {return mode;} set {if (ModeSetter!=null) ModeSetter(value);mode=value;} }
        public RectTransform[] Rects=new RectTransform[0];
        public Transform transform { get {return Rects.Length==0?null:Rects[0];} }
        public Rect pixelRect=new Rect {width=3840,height=2160};
        public CanvasRenderer[] Renderers=new CanvasRenderer[0];
        public Canvas[] NestedCanvases;
        public CanvasGroup[] CanvasGroups=new CanvasGroup[0];
        public Renderer[] WorldRenderers=new Renderer[0];
        public Component[] ClipComponents=new Component[0];
        T[] Children<T>() { return (T[])(object)(typeof(T)==typeof(Component)?(System.Array)ClipComponents:typeof(T)==typeof(Canvas)?(System.Array)(NestedCanvases??new[]{this}):typeof(T)==typeof(CanvasGroup)?(System.Array)CanvasGroups:typeof(T)==typeof(RectTransform)?(System.Array)Rects:typeof(T)==typeof(Renderer)?(System.Array)WorldRenderers:Renderers); }
        // Model the result storage of the two Unity query overloads.
        public T[] GetComponentsInChildren<T>(bool inactive) { return (T[])Children<T>().Clone(); }
        public void GetComponentsInChildren<T>(bool inactive, System.Collections.Generic.List<T> results)
        {
            if (!inactive) throw new System.Exception("Expected inactive children in overlay inventory");
            results.Clear();
            results.AddRange(Children<T>());
        }
    }
    public enum AnisotropicFiltering { Disable, Enable, ForceEnable }
    public static class Time { public static int frameCount; public static float timeScale=1; public static float fixedDeltaTime=0.02f; }
    public enum ShadowQuality { Disable, HardOnly, All }
    public struct Vector4 { public float x,y,z,w; public static Vector4 zero => default; }
    public partial class Camera : Component
    {
        public Component GetComponent(System.Type type) => System.Array.Find(AttachedComponents,type.IsInstanceOfType);
        public bool isActiveAndEnabled => enabled && gameObject.activeInHierarchy;
        public Rect pixelRect;
        public static Camera main;
        public delegate void CameraCallback(Camera camera);
        public static CameraCallback onPreRender;
        public int pixelWidth,pixelHeight;
        public Matrix4x4 nonJitteredProjectionMatrix;
        public bool useJitteredProjectionMatrixForTransparentRendering;
        public bool orthographic;
        public float depth;
        public static Camera[] DesktopCameras = new Camera[0];
        public static int allCamerasCount { get { return DesktopCameras.Length; } }
        public static int GetAllCameras(Camera[] buffer)
        {
            DesktopCameras.CopyTo(buffer, 0);
            return DesktopCameras.Length;
        }
        public float fieldOfView=55;
        public bool usePhysicalProperties {get;set;}
        static Camera savedCurrent;
        public static int CurrentQueries;
        public static System.Action CurrentGetterAction;
        public static System.Action<Camera> SetupCurrentAction;
        public static int SetupCurrentCalls;
        public static Camera current {get {++CurrentQueries;if(CurrentGetterAction!=null) CurrentGetterAction();return savedCurrent;} set {savedCurrent=value;}}
        public static void SetupCurrent(Camera value) {++SetupCurrentCalls;if(SetupCurrentAction!=null) SetupCurrentAction(value);else savedCurrent=value;}
        Transform cameraTransform=new Transform();
        public int TransformQueries;
        public Transform transform {get {++TransformQueries;return cameraTransform;} set {cameraTransform=value;}}
        RenderTexture savedTarget;
        public System.Action<RenderTexture> TargetSetter;
        public RenderTexture targetTexture {get {return savedTarget;}set {if(TargetSetter!=null)TargetSetter(value);savedTarget=value;}}
        Matrix4x4 projection,view;
        public bool AutomaticProjection=true,AutomaticView=true;
        public System.Action<Matrix4x4> ProjectionSetter;
        public System.Action ResetViewAction;
        public Matrix4x4 projectionMatrix { get { return AutomaticProjection?new Matrix4x4 {Marker=11}:projection; } set {if(ProjectionSetter!=null)ProjectionSetter(value);projection=value;AutomaticProjection=false; } }
        public Matrix4x4 worldToCameraMatrix { get { return AutomaticView?new Matrix4x4 {Marker=12+transform.position.x}:view; } set { view=value;AutomaticView=false; } }
        public void ResetProjectionMatrix() { AutomaticProjection=true; }
        public void ResetWorldToCameraMatrix() {if(ResetViewAction!=null)ResetViewAction();AutomaticView=true; }
        Matrix4x4 culling;
        public bool AutomaticCulling=true;
        public int CullingReads,CullingWrites,CullingResets;
        public System.Action<Matrix4x4> CullingSetter;
        public Matrix4x4 cullingMatrix
        {
            get { ++CullingReads; return AutomaticCulling ? projectionMatrix*worldToCameraMatrix : culling; }
            set { ++CullingWrites; if(CullingSetter!=null)CullingSetter(value); culling=value; AutomaticCulling=false; }
        }
        public void ResetCullingMatrix() { ++CullingResets; AutomaticCulling=true; }
        public Rect rect;
        public bool useOcclusionCulling;
        public Color backgroundColor;
        CameraClearFlags savedClear;
        public System.Action ClearSetter;
        public CameraClearFlags clearFlags {get {return savedClear;} set {ClearSetter?.Invoke();savedClear=value;}}
        int savedMask=-1;
        public System.Action MaskSetter;
        public int cullingMask {get {return savedMask;} set {MaskSetter?.Invoke();savedMask=value;}}
        public int targetDisplay;
        public StereoTargetEyeMask stereoTargetEye=StereoTargetEyeMask.Both;
        public float nearClipPlane=1;
        float farPlane=2500;
        public int FarWrites;
        public System.Action<float> AfterFarWrite;
        public float farClipPlane
        {
            get { return farPlane; }
            set { ++FarWrites; farPlane=value; AfterFarWrite?.Invoke(value); }
        }
        public bool layerCullSpherical;
        bool savedEnabled;
        public System.Action EnabledSetter;
        public bool enabled {get {return savedEnabled;} set {EnabledSetter?.Invoke();savedEnabled=value;}}
        public RenderingPath renderingPath;
        public DepthTextureMode depthTextureMode;
        public bool allowMSAA;
        bool hdr;
        public int HdrWrites;
        public System.Action<bool> AfterHdrWrite;
        public bool allowHDR
        {
            get { return hdr; }
            set { ++HdrWrites; hdr=value; AfterHdrWrite?.Invoke(value); }
        }
        bool dynRes;
        public int DynResWrites;
        public System.Action<bool> BeforeDynResWrite;
        public System.Action<bool> AfterDynResWrite;
        public bool allowDynamicResolution
        {
            get { return dynRes; }
            set { ++DynResWrites; BeforeDynResWrite?.Invoke(value); dynRes=value; AfterDynResWrite?.Invoke(value); }
        }
        public System.Action RenderAction;
        public static CameraCallback PipelineRender;
        public void Render() {if(RenderAction!=null) RenderAction(); else PipelineRender?.Invoke(this);}
        public void CopyFrom(Camera source) {depthTextureMode=source.depthTextureMode;allowHDR=source.allowHDR;allowMSAA=source.allowMSAA;targetTexture=source.targetTexture;projectionMatrix=source.projectionMatrix;worldToCameraMatrix=source.worldToCameraMatrix;rect=source.rect;cullingMask=source.cullingMask;clearFlags=source.clearFlags;nearClipPlane=source.nearClipPlane;farClipPlane=source.farClipPlane;layerCullSpherical=source.layerCullSpherical;AutomaticCulling=source.AutomaticCulling;culling=source.culling;}
    }
    public enum DepthTextureMode {None,Depth,DepthNormals,MotionVectors=4}
    public enum RenderingPath {Forward,DeferredShading}
}
namespace UnityEngine.Rendering
{
    public static class GraphicsSettings
    {
        public static object currentRenderPipeline { get; set; }
        public static object renderPipelineAsset { get; set; }
    }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public bool Valid,isLoaded;
        public int handle;
        public UnityEngine.GameObject[] Roots;
        public System.Action RootsQueryAction;
        public bool IsValid() {return Valid;}
        public static bool operator ==(Scene left,Scene right) => left.handle == right.handle;
        public static bool operator !=(Scene left,Scene right) => left.handle != right.handle;
        public override int GetHashCode() {return handle;}
        public override bool Equals(object other) {return other is Scene && ((Scene)other).handle==handle;}
        public int rootCount {get {return Roots==null?0:Roots.Length;}}
        public UnityEngine.GameObject[] GetRootGameObjects() {if(RootsQueryAction!=null) RootsQueryAction();return Roots??new UnityEngine.GameObject[0];}
    }
    public enum LoadSceneMode { Single = 0, Additive = 1 }
    public static class SceneManager
    {
        public static event System.Action<Scene,Scene> activeSceneChanged;
        public static event System.Action<Scene,LoadSceneMode> sceneLoaded;
        public static event System.Action<Scene> sceneUnloaded;
        public static int ActiveObservers => activeSceneChanged?.GetInvocationList().Length ?? 0;
        public static int LoadObservers => sceneLoaded?.GetInvocationList().Length ?? 0;
        public static int UnloadObservers => sceneUnloaded?.GetInvocationList().Length ?? 0;
        public static void ChangeActive(Scene previous,Scene next) => activeSceneChanged?.Invoke(previous,next);
        public static void Load(Scene scene,LoadSceneMode mode=LoadSceneMode.Additive) => sceneLoaded?.Invoke(scene,mode);
        public static void Unload(Scene scene) => sceneUnloaded?.Invoke(scene);
        public static System.Collections.Generic.List<Scene> Scenes=new System.Collections.Generic.List<Scene>();
        public static int sceneCount {get {return Scenes.Count;}}
        public static Scene GetSceneAt(int index) {return Scenes[index];}
    }
}
