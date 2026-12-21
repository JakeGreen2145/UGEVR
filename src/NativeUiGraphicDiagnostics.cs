using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    // Additional explicit diagnostic only. Never ask Graphic for a material,
    // canvas or cached transform; never call mesh/layout/update callbacks.
    public sealed class NativeUiGraphicDiagnostics
    {
        public const int PerRootLimit=64,RendererLimit=256,MaterialSlotLimit=4,ComponentLimit=16,StringLimit=256,PhaseCharacterLimit=524288;
        sealed class Root {public RectTransform Rect;public int Id,Order,Admitted,Dropped;}
        sealed class Entry
        {
            public CanvasRenderer Renderer;public Root Root;public RectTransform Rect;
            public Component Graphic;public int RendererId,RectId,GraphicId,ComponentCount;
            public string Type,Unavailable;public readonly string[] Samples=new string[NativeUiStateDiagnostics.PhaseCount];
        }
        readonly List<Root> roots=new List<Root>();
        readonly List<Entry> entries=new List<Entry>();
        readonly Dictionary<int,Root> byRoot=new Dictionary<int,Root>();
        readonly bool[] captured=new bool[NativeUiStateDiagnostics.PhaseCount];
        readonly int[] omittedPhaseRows=new int[NativeUiStateDiagnostics.PhaseCount];
        readonly GraphicAccess access;
        readonly Vector3[] cornersBuffer=new Vector3[4];
        readonly Vector3[] localBuffer=new Vector3[4];
        readonly List<Component> componentScratch=new List<Component>(16);
        readonly StringBuilder sampleBuffer=new StringBuilder(512);
        int drops,errors,queries,nonfinite,stringTruncations,componentDrops;
        long slotDrops;
        static volatile GraphicAccess cachedDefaultAccess;
        public NativeUiGraphicDiagnostics()
        {
            var assembly=FindUgui();
            var cached=cachedDefaultAccess;
            if(cached!=null && ReferenceEquals(cached.Assembly,assembly)) {access=cached;return;}
            var created=new GraphicAccess(assembly,CanonicalUguiPanelClipAccess.SupportedBuild);
            cachedDefaultAccess=created;
            access=created;
        }
        internal NativeUiGraphicDiagnostics(Assembly assembly,Func<Guid,bool> supported)
        {access=new GraphicAccess(assembly,supported);}
        static Assembly FindUgui()
        {
            Assembly found=null;
            foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())if(assembly.GetName().Name=="UnityEngine.UI")
            {if(found!=null)return null;found=assembly;}
            return found;
        }
        sealed class GraphicAccess
        {
            static readonly MethodInfo BindGetterMethod=typeof(GraphicAccess).GetMethod("BindGetterGeneric",BindingFlags.Static|BindingFlags.NonPublic);
            public readonly Assembly Assembly;
            public Type Graphic,Image,Text;public Func<object,Color> Color;public Func<object,Sprite> Sprite;public string Unavailable;
            public GraphicAccess(Assembly assembly,Func<Guid,bool> supported)
            {
                Assembly=assembly;
                try
                {
                    if(assembly==null || !supported(assembly.ManifestModule.ModuleVersionId)) {Unavailable="ugui_build_not_inspected_or_ambiguous";return;}
                    Graphic=assembly.GetType("UnityEngine.UI.Graphic",false);Image=assembly.GetType("UnityEngine.UI.Image",false);Text=assembly.GetType("UnityEngine.UI.Text",false);
                    if(Graphic==null || Image==null || Text==null || !Graphic.IsPublic || !Image.IsPublic || !Text.IsPublic
                       || !typeof(Component).IsAssignableFrom(Graphic) || !Graphic.IsAssignableFrom(Image) || !Graphic.IsAssignableFrom(Text))
                        throw new InvalidOperationException();
                    var colorMethod=Getter(Graphic,"color",typeof(Color));
                    var spriteMethod=Getter(Image,"sprite",typeof(Sprite));
                    if(Image.GetProperty("color").GetGetMethod().DeclaringType!=Graphic || Text.GetProperty("color").GetGetMethod().DeclaringType!=Graphic)
                        throw new InvalidOperationException();
                    Color=BindGetter<Color>(Graphic,colorMethod);
                    Sprite=BindGetter<Sprite>(Image,spriteMethod);
                }
                catch {Graphic=null;Image=null;Text=null;Color=null;Sprite=null;Unavailable="inspected_public_getter_shape_unavailable";}
            }
            static Func<object,TResult> BindGetter<TResult>(Type instanceType,MethodInfo getter)
            {return (Func<object,TResult>)BindGetterMethod.MakeGenericMethod(instanceType,typeof(TResult)).Invoke(null,new object[]{getter});}
            static Func<object,TResult> BindGetterGeneric<TInstance,TResult>(MethodInfo getter)
            {var typed=(Func<TInstance,TResult>)Delegate.CreateDelegate(typeof(Func<TInstance,TResult>),getter);return delegate(object target) { return typed((TInstance)target); };}
            static MethodInfo Getter(Type type,string name,Type result)
            {
                var property=type.GetProperty(name,BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly);
                var getter=property==null?null:property.GetGetMethod();
                // color is virtual in inspected uGUI; callers require the exact
                // canonical Image/Text type with no override of that getter.
                if(getter==null || getter.ReturnType!=result || getter.IsStatic || getter.ContainsGenericParameters || getter.GetParameters().Length!=0)
                    throw new InvalidOperationException();
                return getter;
            }
        }
        public void RegisterRoot(int rootId,RectTransform root)
        {
            if(byRoot.ContainsKey(rootId))return;
            // The overlay already refuses more than64 roots. Keep this class
            // independently bounded if called outside that scope.
            if(roots.Count>=64) {++drops;return;}
            var entry=new Root {Id=rootId,Rect=root,Order=roots.Count};roots.Add(entry);byRoot.Add(rootId,entry);
        }
        public void Admit(CanvasRenderer renderer,int rendererId,int rootId)
        {
            Root root;
            if(!byRoot.TryGetValue(rootId,out root)) {++drops;return;}
            if(root.Admitted>=PerRootLimit || entries.Count>=RendererLimit) {++root.Dropped;++drops;return;}
            var entry=new Entry {Renderer=renderer,RendererId=rendererId,Root=root};entries.Add(entry);++root.Admitted;
            try
            {
                ++queries;entry.Rect=renderer.gameObject.transform as RectTransform;
                if(entry.Rect!=null) {++queries;entry.RectId=entry.Rect.GetInstanceID();}
                if(access.Graphic==null) {entry.Unavailable=access.Unavailable;return;}
                componentScratch.Clear();
                ++queries;renderer.GetComponents(componentScratch);entry.ComponentCount=componentScratch.Count;
                if(componentScratch.Count>ComponentLimit) {componentDrops+=componentScratch.Count-ComponentLimit;entry.Unavailable="component_inventory_exceeds16";return;}
                for(int i=0;i<componentScratch.Count;++i)
                {
                    var component=componentScratch[i];
                    if(component!=null && access.Graphic.IsAssignableFrom(component.GetType()))
                    {
                        if(entry.Graphic!=null) {entry.Graphic=null;entry.Unavailable="multiple_graphics_on_renderer_object";return;}
                        entry.Graphic=component;
                    }
                }
                if(entry.Graphic==null) {entry.Unavailable="no_graphic_on_renderer_object";return;}
                ++queries;entry.GraphicId=entry.Graphic.GetInstanceID();entry.Type=entry.Graphic.GetType().FullName;
                if(entry.Type.Length>StringLimit){entry.Type=entry.Type.Substring(0,StringLimit);++stringTruncations;}
                if(entry.Graphic.GetType()!=access.Image && entry.Graphic.GetType()!=access.Text)entry.Unavailable="custom_graphic_getters_not_invoked";
            }
            catch {++errors;entry.Unavailable="admission_query_failed";}
            finally {componentScratch.Clear();}
        }
        public void Capture(int phase)
        {
            if(phase<0 || phase>=captured.Length)throw new ArgumentOutOfRangeException("phase");
            if(captured[phase])return;captured[phase]=true;
            int characters=0;
            var b=sampleBuffer;
            for(int index=0;index<entries.Count;++index)
            {
                var entry=entries[index];
                int startErrors=errors,startNonfinite=nonfinite,startQueries=queries;
                long startDrops=slotDrops;
                b.Length=0;
                b.Append("{\"destroyed\":").Append(entry.Renderer==null?"true":"false");
                if(entry.Renderer!=null)
                {
                    b.Append(",\"rendererObjectId\":");
                    try {++queries;b.Append(Id(entry.Renderer.gameObject));} catch {++errors;b.Append("null");}
                    b.Append(",\"activeSelf\":");
                    try {++queries;b.Append(Flag(entry.Renderer.gameObject.activeSelf));} catch {++errors;b.Append("null");}
                    b.Append(",\"activeInHierarchy\":");
                    try {++queries;b.Append(Flag(entry.Renderer.gameObject.activeInHierarchy));} catch {++errors;b.Append("null");}
                    b.Append(",\"rect\":");
                    try {b.Append(Geometry(entry));} catch {++errors;b.Append("null");}
                    b.Append(",\"rendererColor\":");
                    try {++queries;b.Append(ColorValue(entry.Renderer.GetColor()));} catch {++errors;b.Append("null");}
                    b.Append(",\"materialCount\":").Append(Materials(entry.Renderer,false))
                     .Append(",\"popMaterialCount\":").Append(Materials(entry.Renderer,true))
                     .Append(",\"hasPopInstruction\":");
                    try {++queries;b.Append(Flag(entry.Renderer.hasPopInstruction));} catch {++errors;b.Append("null");}
                    if(entry.Unavailable==null && entry.Graphic!=null)
                    {
                        b.Append(",\"graphicActive\":");
                        try {++queries;b.Append(Flag(((Behaviour)entry.Graphic).isActiveAndEnabled));} catch {++errors;b.Append("null");}
                        b.Append(",\"graphicColor\":");
                        try {++queries;b.Append(ColorValue(access.Color(entry.Graphic)));} catch {++errors;b.Append("null");}
                        if(entry.Graphic.GetType()==access.Image)
                        {
                            b.Append(",\"imageSprite\":");
                            try {++queries;b.Append(SpriteValue(access.Sprite(entry.Graphic)));} catch {++errors;b.Append("null");}
                        }
                    }
                }
                b.Append(",\"queryErrors\":").Append(errors-startErrors).Append(",\"readOperationAttempts\":").Append(queries-startQueries)
                 .Append(",\"nonfiniteValues\":").Append(nonfinite-startNonfinite).Append(",\"omittedMaterialSlots\":").Append(slotDrops-startDrops).Append('}');
                if(b.Length>PhaseCharacterLimit-characters) {omittedPhaseRows[phase]=entries.Count-index;break;}
                entry.Samples[phase]=b.ToString();characters+=b.Length;
            }
            b.Length=0;
        }
        string Geometry(Entry entry)
        {
            if(entry.Rect==null || entry.Root.Rect==null)return "null";
            ++queries;Transform parent=entry.Rect.parent;
            var corners=cornersBuffer;++queries;entry.Rect.GetWorldCorners(corners);
            var local=localBuffer;for(int i=0;i<4;++i){++queries;local[i]=entry.Root.Rect.InverseTransformPoint(corners[i]);}
            string parentId=Id(parent);
            string rootRectId=Id(entry.Root.Rect);
            ++queries;string childRect=RectValue(entry.Rect.rect);
            ++queries;string rootRect=RectValue(entry.Root.Rect.rect);
            ++queries;string anchored=Vector(entry.Rect.anchoredPosition3D);
            ++queries;string anchorMin=Vector(entry.Rect.anchorMin);
            ++queries;string anchorMax=Vector(entry.Rect.anchorMax);
            ++queries;string pivot=Vector(entry.Rect.pivot);
            ++queries;string sizeDelta=Vector(entry.Rect.sizeDelta);
            return "{\"parentId\":"+parentId+",\"rootRectId\":"+rootRectId+",\"childRect\":"+childRect
                +",\"rootRect\":"+rootRect+",\"anchoredPosition3D\":"+anchored
                +",\"anchorMin\":"+anchorMin+",\"anchorMax\":"+anchorMax
                +",\"pivot\":"+pivot+",\"sizeDelta\":"+sizeDelta
                +",\"worldCorners\":"+Corners(corners)+",\"rootLocalCorners\":"+Corners(local)+"}";
        }
        string Materials(CanvasRenderer renderer,bool pop)
        {
            try
            {
                ++queries;int count=pop?renderer.popMaterialCount:renderer.materialCount;
                if(count<0)throw new InvalidOperationException();
                slotDrops+=Math.Max(0,count-MaterialSlotLimit);
                var b=new StringBuilder("{\"count\":").Append(count).Append(",\"slots\":[");
                for(int i=0;i<count && i<MaterialSlotLimit;++i)
                {
                    if(i>0)b.Append(',');
                    try {++queries;b.Append(MaterialValue(pop?renderer.GetPopMaterial(i):renderer.GetMaterial(i)));}
                    catch {++errors;b.Append("null");}
                }
                return b.Append("]}").ToString();
            }
            catch {++errors;return "null";}
        }
        string MaterialValue(Material material)
        {
            if(material==null)return "null";
            string mat=Asset(material);
            string shader;
            try {++queries;shader=Asset(material.shader);} catch {++errors;shader="null";}
            string tex;
            try {++queries;tex=Asset(material.mainTexture);} catch {++errors;tex="null";}
            return "{\"material\":"+mat+",\"shader\":"+shader+",\"materialMainTexture\":"+tex+"}";
        }
        string SpriteValue(Sprite sprite)
        {
            if(sprite==null)return "null";
            string sp=Asset(sprite);
            string tex;
            try {++queries;tex=Asset(sprite.texture);} catch {++errors;tex="null";}
            return "{\"sprite\":"+sp+",\"texture\":"+tex+"}";
        }
        string Asset(UnityEngine.Object value)
        {
            if(value==null)return "null";
            string id=Id(value);
            ++queries;string name=value.name;
            return "{\"id\":"+id+",\"name\":"+Text(name)+"}";
        }
        string Id(UnityEngine.Object value) {if(value==null)return "null";++queries;return value.GetInstanceID().ToString(CultureInfo.InvariantCulture);}
        static string Flag(bool value) {return value?"true":"false";}
        string Number(float value) {if(Single.IsNaN(value)||Single.IsInfinity(value)){++nonfinite;return "null";}return value.ToString("R",CultureInfo.InvariantCulture);}
        string Vector(Vector2 value) {return "["+Number(value.x)+","+Number(value.y)+"]";}
        string Vector(Vector3 value) {return "["+Number(value.x)+","+Number(value.y)+","+Number(value.z)+"]";}
        string RectValue(Rect value) {return "["+Number(value.x)+","+Number(value.y)+","+Number(value.width)+","+Number(value.height)+"]";}
        string ColorValue(Color value) {return "["+Number(value.r)+","+Number(value.g)+","+Number(value.b)+","+Number(value.a)+"]";}
        string Corners(Vector3[] values) {var b=new StringBuilder("[");for(int i=0;i<values.Length;++i){if(i>0)b.Append(',');b.Append(Vector(values[i]));}return b.Append(']').ToString();}
        string Text(string value,bool countTruncation=true)
        {
            if(value==null)return "null";
            if(value.Length>StringLimit){value=value.Substring(0,StringLimit);if(countTruncation)++stringTruncations;}
            var b=new StringBuilder("\"");
            for(int i=0;i<value.Length;++i)
            {
                char c=value[i];
                if(c=='"'||c=='\\')b.Append('\\').Append(c);
                else if(Char.IsControl(c))b.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
                else if(Char.IsHighSurrogate(c)) {if(i+1<value.Length&&Char.IsLowSurrogate(value[i+1]))b.Append(c).Append(value[++i]);else b.Append("\\ufffd");}
                else if(Char.IsLowSurrogate(c))b.Append("\\ufffd");else b.Append(c);
            }
            return b.Append('"').ToString();
        }
        public string DiagnosticJson()
        {
            // All engine observations are already frozen; JSON performs no queries.
            var b=new StringBuilder("{\"scope\":\"borrowed renderer geometry and asset identities; no draw attribution\",\"rendererLimit\":256,\"perRootLimit\":64,\"materialSlotLimit\":4,\"componentLimit\":16,\"stringLimit\":256,\"admittedRenderers\":").Append(entries.Count)
                .Append(",\"droppedRenderers\":").Append(drops).Append(",\"queryErrors\":").Append(errors).Append(",\"readOperationAttempts\":").Append(queries)
                .Append(",\"nonfiniteValues\":").Append(nonfinite).Append(",\"omittedMaterialSlots\":").Append(slotDrops).Append(",\"omittedComponents\":").Append(componentDrops)
                .Append(",\"stringTruncations\":").Append(stringTruncations).Append(",\"canonicalGetterUnavailable\":").Append(Text(access.Unavailable,false))
                .Append(",\"canvasRendererTextureBinding\":\"unavailable; materialMainTexture does not observe SetTexture overrides\",\"phaseCharacterLimit\":").Append(PhaseCharacterLimit)
                .Append(",\"phases\":[");
            for(int phase=0;phase<captured.Length;++phase){if(phase>0)b.Append(',');b.Append("{\"phaseIndex\":").Append(phase).Append(",\"captured\":").Append(Flag(captured[phase])).Append(",\"omittedRows\":").Append(omittedPhaseRows[phase]).Append('}');}
            b.Append("],\"roots\":[");
            for(int i=0;i<roots.Count;++i){if(i>0)b.Append(',');var root=roots[i];b.Append("{\"order\":").Append(root.Order).Append(",\"rootCanvasId\":").Append(root.Id).Append(",\"admitted\":").Append(root.Admitted).Append(",\"dropped\":").Append(root.Dropped).Append('}');}
            b.Append("],\"renderers\":[");
            for(int i=0;i<entries.Count;++i)
            {
                if(i>0)b.Append(',');var entry=entries[i];
                b.Append("{\"rendererId\":").Append(entry.RendererId).Append(",\"rootCanvasId\":").Append(entry.Root.Id).Append(",\"childRectId\":").Append(entry.RectId)
                 .Append(",\"graphicId\":").Append(entry.GraphicId).Append(",\"graphicType\":").Append(Text(entry.Type,false)).Append(",\"graphicGetterUnavailable\":").Append(Text(entry.Unavailable,false))
                 .Append(",\"componentCount\":").Append(entry.ComponentCount).Append(",\"phases\":[");
                for(int phase=0;phase<captured.Length;++phase){if(phase>0)b.Append(',');b.Append(entry.Samples[phase]??"null");}b.Append("]}");
            }
            return b.Append("]}").ToString();
        }
    }
}
