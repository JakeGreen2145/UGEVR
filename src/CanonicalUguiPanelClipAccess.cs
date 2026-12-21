using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Narrow public adapter for the two inspected UGUI builds. No guessed shader names.
    internal sealed class CanonicalUguiPanelClipAccess : IPanelClipAccess
    {
        static readonly MethodInfo BindGetterMethod =
            typeof(CanonicalUguiPanelClipAccess).GetMethod("BindGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        sealed class CachedBindings
        {
            public readonly Assembly Assembly;
            public readonly Type Image, Text, GraphicType, Mask, RectMask, Clippable, MaterialModifier, MeshModifier;
            public readonly Func<object, Canvas> GraphicCanvas;
            public readonly Func<object, CanvasRenderer> GraphicRenderer;
            public readonly Func<object, RectTransform> GraphicRect;
            public readonly Func<object, bool> GraphicActive;
            public readonly Func<object, Material> ImageMaterial, TextMaterial;
            public readonly Func<Material> DefaultGraphicMaterial;
            public readonly Func<CanvasRenderer, float> InheritedAlpha;
            public readonly Func<CanvasRenderer, Vector2> Softness;

            public CachedBindings(Assembly assembly)
            {
                Assembly = assembly;
                Image = PublicType(assembly, "Image");
                Text = PublicType(assembly, "Text");
                GraphicType = PublicType(assembly, "Graphic");
                Mask = PublicType(assembly, "Mask");
                RectMask = PublicType(assembly, "RectMask2D");
                Clippable = PublicType(assembly, "IClippable");
                MaterialModifier = PublicType(assembly, "IMaterialModifier");
                MeshModifier = PublicType(assembly, "IMeshModifier");
                if (!GraphicType.IsAssignableFrom(Image) || !GraphicType.IsAssignableFrom(Text) ||
                    !typeof(Component).IsAssignableFrom(GraphicType) || !Clippable.IsInterface ||
                    !MaterialModifier.IsInterface || !MeshModifier.IsInterface)
                    throw new InvalidOperationException("panel_clip_public_type_shape_unknown");
                GraphicCanvas = BindGetter<Canvas>(GraphicType, Getter(GraphicType, "canvas", typeof(Canvas), false));
                GraphicRenderer = BindGetter<CanvasRenderer>(GraphicType, Getter(GraphicType, "canvasRenderer", typeof(CanvasRenderer), false));
                GraphicRect = BindGetter<RectTransform>(GraphicType, Getter(GraphicType, "rectTransform", typeof(RectTransform), false));
                GraphicActive = BindGetter<bool>(GraphicType, Getter(GraphicType, "isActiveAndEnabled", typeof(bool), false));
                ImageMaterial = BindGetter<Material>(Image, Getter(Image, "material", typeof(Material), false));
                TextMaterial = BindGetter<Material>(Text, Getter(Text, "material", typeof(Material), false));
                var defaultMatGetter = Getter(GraphicType, "defaultGraphicMaterial", typeof(Material), true);
                DefaultGraphicMaterial = (Func<Material>)Delegate.CreateDelegate(typeof(Func<Material>), defaultMatGetter);
                var inherited = NativeUiStateDiagnostics.FindCachedFloatMethod(typeof(CanvasRenderer), "GetInheritedAlpha");
                if (inherited != null)
                    InheritedAlpha = (Func<CanvasRenderer, float>)Delegate.CreateDelegate(typeof(Func<CanvasRenderer, float>), inherited);
                var property = typeof(CanvasRenderer).GetProperty("clippingSoftness", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null)
                {
                    var softness = property.GetGetMethod();
                    if (softness == null || softness.IsVirtual || softness.ReturnType != typeof(Vector2) || softness.GetParameters().Length != 0)
                        throw new InvalidOperationException("panel_clip_softness_api_shape_unknown");
                    Softness = (Func<CanvasRenderer, Vector2>)Delegate.CreateDelegate(typeof(Func<CanvasRenderer, Vector2>), softness);
                }
            }
        }
        static volatile CachedBindings cachedBindings;

        static Func<object, TResult> BindGetter<TResult>(Type instanceType, MethodInfo getter)
        {
            var binder = BindGetterMethod.MakeGenericMethod(instanceType, typeof(TResult));
            return (Func<object, TResult>)binder.Invoke(null, new object[] { getter });
        }

        static Func<object, TResult> BindGetterGeneric<TInstance, TResult>(MethodInfo getter)
        {
            var typed = (Func<TInstance, TResult>)Delegate.CreateDelegate(typeof(Func<TInstance, TResult>), getter);
            return delegate(object target) { return typed((TInstance)target); };
        }

        static CachedBindings ResolveBindings(Assembly assembly)
        {
            var cached = cachedBindings;
            if (cached != null && cached.Assembly == assembly) return cached;
            var created = new CachedBindings(assembly);
            cachedBindings = created;
            return created;
        }

        static readonly object[] EmptyObjects = new object[0];
        static readonly int[] EmptyInts = new int[0];
        static readonly object uguiCacheLock = new object();
        static int assemblyGeneration;
        static int cachedUguiGeneration = -1;
        static Assembly cachedUguiAssembly;
        static bool cachedUguiAmbiguous;
        static CanonicalUguiPanelClipAccess()
        {
            AppDomain.CurrentDomain.AssemblyLoad += delegate { Interlocked.Increment(ref assemblyGeneration); };
        }
        readonly Canvas[] roots;
        readonly Material defaultMaterial;
        readonly Shader defaultShader;
        readonly CachedBindings bindings;
        readonly Vector3[] corners = new Vector3[4];
        readonly List<object> inventoryScratch = new List<object>();
        readonly List<PanelClipNode> nodesScratch = new List<PanelClipNode>();
        readonly List<float> placementScratch = new List<float>();
        readonly HashSet<int> seenScratch = new HashSet<int>();
        readonly List<CanvasRenderer> renderersScratch = new List<CanvasRenderer>();
        readonly List<Component> ancestorScratch = new List<Component>();
        readonly List<Component> childrenScratch = new List<Component>();
        readonly List<Component> attachedScratch = new List<Component>();
        public bool InheritedAlphaAvailable {get {return bindings.InheritedAlpha!=null;}}
        public bool SoftnessAvailable {get {return bindings.Softness!=null;}}
        internal static bool SupportedBuild(Guid value)
        {return value==new Guid("77113f89-90f5-421e-9612-be5b86cac085")||value==new Guid("576a1661-0fc3-4a1a-9fd2-ae2d01246769");}
        public CanonicalUguiPanelClipAccess(Canvas[] roots) : this(roots,FindUgui(),SupportedBuild) {}
        static Assembly FindUgui()
        {
            for (int attempt = 0; attempt < 4; ++attempt)
            {
                lock (uguiCacheLock)
                {
                    int gen = Interlocked.CompareExchange(ref assemblyGeneration, 0, 0);
                    if (cachedUguiGeneration == gen)
                    {
                        Assembly cached = cachedUguiAssembly;
                        bool cachedAmbiguous = cachedUguiAmbiguous;
                        if (Interlocked.CompareExchange(ref assemblyGeneration, 0, 0) == gen)
                        {
                            if (cachedAmbiguous) throw new InvalidOperationException("panel_clip_ambiguous_ugui_assembly");
                            if (cached == null) throw new InvalidOperationException("panel_clip_ugui_not_loaded");
                            return cached;
                        }
                    }
                }
                int before = Interlocked.CompareExchange(ref assemblyGeneration, 0, 0);
                Assembly result = null;
                bool ambiguous = false;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "UnityEngine.UI")
                    {
                        if (result != null) { ambiguous = true; break; }
                        result = assembly;
                    }
                }
                if (Interlocked.CompareExchange(ref assemblyGeneration, 0, 0) != before)
                    continue;
                lock (uguiCacheLock)
                {
                    if (Interlocked.CompareExchange(ref assemblyGeneration, 0, 0) != before)
                        continue;
                    cachedUguiGeneration = before;
                    cachedUguiAssembly = result;
                    cachedUguiAmbiguous = ambiguous;
                }
                if (ambiguous) throw new InvalidOperationException("panel_clip_ambiguous_ugui_assembly");
                if (result == null) throw new InvalidOperationException("panel_clip_ugui_not_loaded");
                return result;
            }
            throw new InvalidOperationException("panel_clip_ugui_assembly_changed_during_scan");
        }
        static Type PublicType(Assembly assembly,string name)
        {
            var type=assembly.GetType("UnityEngine.UI."+name,false);
            if(type==null||!type.IsPublic)throw new InvalidOperationException("panel_clip_public_type_unavailable");return type;
        }
        static MethodInfo Getter(Type type,string name,Type result,bool isStatic)
        {
            var property=type.GetProperty(name,BindingFlags.Public|(isStatic?BindingFlags.Static:BindingFlags.Instance));
            var getter=property==null?null:property.GetGetMethod();
            if(getter==null||getter.IsStatic!=isStatic||getter.ReturnType!=result||getter.GetParameters().Length!=0)throw new InvalidOperationException("panel_clip_public_getter_shape_unknown");return getter;
        }
        internal CanonicalUguiPanelClipAccess(Canvas[] roots,Assembly assembly,Func<Guid,bool> inspectedBuild)
        {
            if(!inspectedBuild(assembly.ManifestModule.ModuleVersionId))throw new InvalidOperationException("panel_clip_uninspected_ugui_build");
            if(roots==null||roots.Length==0)throw new InvalidOperationException("panel_clip_empty_roots");
            if(roots.Length>64)throw new InvalidOperationException("panel_clip_root_limit_exceeded");
            bindings=ResolveBindings(assembly);
            this.roots=(Canvas[])roots.Clone();
            defaultMaterial=bindings.DefaultGraphicMaterial();
            if(defaultMaterial==null||defaultMaterial.shader==null)throw new InvalidOperationException("panel_clip_default_material_unavailable");
            defaultShader=defaultMaterial.shader;
        }
        static void Add(List<object> inventory,object value)
        {if(inventory.Count==UiPanelClipScope.MaximumComponents)throw new InvalidOperationException("panel_clip_component_limit");inventory.Add(value);}
        Rect Bounds(RectTransform rect,RectTransform root)
        {
            rect.GetWorldCorners(corners);
            float minX=Single.PositiveInfinity,minY=Single.PositiveInfinity,maxX=Single.NegativeInfinity,maxY=Single.NegativeInfinity;
            for(int i=0;i<4;++i)
            {
                var p=root.InverseTransformPoint(corners[i]);
                if(Single.IsNaN(p.x)||Single.IsInfinity(p.x)||Single.IsNaN(p.y)||Single.IsInfinity(p.y)||Single.IsNaN(p.z)||Single.IsInfinity(p.z))throw new InvalidOperationException("panel_clip_nonfinite_canvas_corner");
                minX=Math.Min(minX,p.x);maxX=Math.Max(maxX,p.x);minY=Math.Min(minY,p.y);maxY=Math.Max(maxY,p.y);
            }
            return new Rect(minX,minY,maxX-minX,maxY-minY);
        }
        static void Pose(List<float> placement,Transform root)
        {
            var p=root.position;var q=root.rotation;var s=root.localScale;var m=root.localToWorldMatrix;
            placement.Add(p.x);placement.Add(p.y);placement.Add(p.z);
            placement.Add(q.x);placement.Add(q.y);placement.Add(q.z);placement.Add(q.w);
            placement.Add(s.x);placement.Add(s.y);placement.Add(s.z);
            for(int i=0;i<16;++i)placement.Add(m[i]);
        }
        public PanelClipSnapshot Capture(bool borrowed)
        {
            var b=bindings;
            var inventory=inventoryScratch;var nodes=nodesScratch;var placement=placementScratch;var seen=seenScratch;var renderers=renderersScratch;
            try
            {
                foreach(var canvas in roots)
                {
                    if(canvas==null||!canvas.isActiveAndEnabled||!canvas.isRootCanvas||canvas.renderMode!=(borrowed?RenderMode.WorldSpace:RenderMode.ScreenSpaceOverlay))throw new InvalidOperationException("panel_clip_root_activity_or_mode_changed");
                    var root=canvas.transform as RectTransform;if(root==null)throw new InvalidOperationException("panel_clip_root_rectangle_unavailable");
                    Add(inventory,canvas);Add(inventory,root);Add(inventory,root.parent);Pose(placement,root);
                    Transform ancestor=root.parent;int depth=0;
                    while(ancestor!=null)
                    {
                        if(++depth>128)throw new InvalidOperationException("panel_clip_ancestor_limit");
                        Add(inventory,ancestor);
                        ancestorScratch.Clear();
                        ancestor.GetComponents(ancestorScratch);
                        if(ancestorScratch.Count>UiPanelClipScope.MaximumComponents-inventory.Count)throw new InvalidOperationException("panel_clip_ancestor_component_limit");
                        for(int ci=0;ci<ancestorScratch.Count;++ci)
                        {var c=ancestorScratch[ci];if(c==null||b.Mask.IsInstanceOfType(c)||b.RectMask.IsInstanceOfType(c))throw new InvalidOperationException("panel_clip_unknown_or_masked_ancestor");Add(inventory,c);}
                        ancestor=ancestor.parent;
                    }
                    // Unity allocates/fills the complete result first; this is an inspection
                    // bound, not a native allocation limit. Never inspect a truncated prefix.
                    childrenScratch.Clear();
                    canvas.GetComponentsInChildren(true,childrenScratch);
                    if(childrenScratch.Count>UiPanelClipScope.MaximumComponents-inventory.Count)throw new InvalidOperationException("panel_clip_descendant_component_limit");
                    renderers.Clear();
                    for(int ci=0;ci<childrenScratch.Count;++ci)
                    {
                        var c=childrenScratch[ci];
                        if(c==null)throw new InvalidOperationException("panel_clip_unknown_component_slot");
                        Add(inventory,c);
                        if(!c.gameObject.activeInHierarchy||!c.gameObject.activeSelf)throw new InvalidOperationException("panel_clip_inactive_descendant");
                        if(b.Mask.IsInstanceOfType(c)||b.RectMask.IsInstanceOfType(c)||(c is Canvas && c!=canvas))throw new InvalidOperationException("panel_clip_mask_or_nested_canvas");
                        bool graphic=b.GraphicType.IsInstanceOfType(c);
                        if(graphic&&(c.GetType()!=b.Image&&c.GetType()!=b.Text))throw new InvalidOperationException("panel_clip_custom_graphic");
                        if((b.Clippable.IsInstanceOfType(c)||b.MaterialModifier.IsInstanceOfType(c)||b.MeshModifier.IsInstanceOfType(c))&&!graphic)throw new InvalidOperationException("panel_clip_custom_clipping_material_or_mesh_path");
                        var renderer=c as CanvasRenderer;if(renderer!=null)renderers.Add(renderer);
                    }
                    Rect panel=root.rect;Rect converted=Bounds(root,root);
                    if(renderers.Count==0)throw new InvalidOperationException("panel_clip_empty_renderer_inventory");
                    int rootId=canvas.GetInstanceID();
                    for(int ri=0;ri<renderers.Count;++ri)
                    {
                        var renderer=renderers[ri];
                        if(nodes.Count==UiPanelClipScope.MaximumRenderers)throw new InvalidOperationException("panel_clip_renderer_limit");
                        int rendererId=renderer.GetInstanceID();
                        if(renderer.GetType()!=typeof(CanvasRenderer)||!seen.Add(rendererId))throw new InvalidOperationException("panel_clip_duplicate_or_custom_renderer");
                        Component graphic=null;
                        attachedScratch.Clear();
                        renderer.GetComponents(attachedScratch);
                        if(attachedScratch.Count>64)throw new InvalidOperationException("panel_clip_renderer_component_limit");
                        for(int ai=0;ai<attachedScratch.Count;++ai){var c=attachedScratch[ai];if(c==null)throw new InvalidOperationException("panel_clip_unknown_attached_component");Add(inventory,c);if(b.Mask.IsInstanceOfType(c)||b.RectMask.IsInstanceOfType(c)||(b.MeshModifier.IsInstanceOfType(c)||b.MaterialModifier.IsInstanceOfType(c)||b.Clippable.IsInstanceOfType(c))&&!b.GraphicType.IsInstanceOfType(c))throw new InvalidOperationException("panel_clip_attached_mask_or_custom_path");if(b.GraphicType.IsInstanceOfType(c)){if(graphic!=null)throw new InvalidOperationException("panel_clip_multiple_graphics");graphic=c;}}
                        if(graphic==null||(graphic.GetType()!=b.Image&&graphic.GetType()!=b.Text)||!b.GraphicActive(graphic)||b.GraphicCanvas(graphic)!=canvas||b.GraphicRenderer(graphic)!=renderer||(graphic.GetType()==b.Image?b.ImageMaterial:b.TextMaterial)(graphic)!=defaultMaterial)throw new InvalidOperationException("panel_clip_noncanonical_graphic_or_material");
                        var rect=b.GraphicRect(graphic);if(rect==null)throw new InvalidOperationException("panel_clip_child_rectangle_missing");
                        int count=renderer.materialCount,pops=renderer.popMaterialCount;
                        if(count<0||count>UiPanelClipScope.MaximumMaterialSlots||pops<0||pops>UiPanelClipScope.MaximumMaterialSlots)throw new InvalidOperationException("panel_clip_material_slot_limit");
                        var materials=count==0?EmptyObjects:new object[count];var shaders=count==0?EmptyObjects:new object[count];var popMaterials=pops==0?EmptyObjects:new object[pops];var materialIds=count==0?EmptyInts:new int[count];var shaderIds=count==0?EmptyInts:new int[count];var popIds=pops==0?EmptyInts:new int[pops];
                        for(int i=0;i<count;++i){var material=renderer.GetMaterial(i);materials[i]=material;shaders[i]=material==null?null:material.shader;if(material!=defaultMaterial||material.shader!=defaultShader)throw new InvalidOperationException("panel_clip_custom_render_material_or_shader");materialIds[i]=material.GetInstanceID();shaderIds[i]=defaultShader.GetInstanceID();}
                        for(int i=0;i<pops;++i){var material=renderer.GetPopMaterial(i);popMaterials[i]=material;popIds[i]=material==null?0:material.GetInstanceID();}
                        var rendererObject=renderer.gameObject;
                        var parent=rect.parent;
                        var node=new PanelClipNode {Renderer=renderer,Root=canvas,Parent=parent,Graphic=graphic,ChildRect=rect,RendererObject=rendererObject,RendererId=rendererId,RootId=rootId,GraphicId=graphic.GetInstanceID(),ChildRectId=rect.GetInstanceID(),Panel=panel,ConvertedPanel=converted,Child=Bounds(rect,root),Clip=renderer.hasRectClipping,Cull=renderer.cull,Color=renderer.GetColor(),Alpha=renderer.GetAlpha(),Materials=materials,Shaders=shaders,PopMaterials=popMaterials,MaterialIds=materialIds,ShaderIds=shaderIds,PopMaterialIds=popIds,Pop=renderer.hasPopInstruction};
                        if(b.InheritedAlpha!=null)node.InheritedAlpha=b.InheritedAlpha(renderer);
                        if(b.Softness!=null)node.Softness=b.Softness(renderer);
                        node.ParentId=parent==null?0:parent.GetInstanceID();node.RendererObjectId=rendererObject.GetInstanceID();node.CanonicalGraphic=graphic.GetType()==b.Image?"Image":"Text";
                        nodes.Add(node);
                    }
                }
                return new PanelClipSnapshot {Inventory=inventory.ToArray(),Nodes=nodes.ToArray(),RootPlacement=placement.ToArray()};
            }
            finally
            {
                inventory.Clear();
                nodes.Clear();
                placement.Clear();
                seen.Clear();
                renderers.Clear();
                ancestorScratch.Clear();
                childrenScratch.Clear();
                attachedScratch.Clear();
            }
        }
        public void Enable(object renderer,Rect rectangle) {((CanvasRenderer)renderer).EnableRectClipping(rectangle);}
        public void Disable(object renderer) {((CanvasRenderer)renderer).DisableRectClipping();}
    }
}
