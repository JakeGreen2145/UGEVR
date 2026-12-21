using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    public enum UiPanelClipping { None, CanonicalUguiDefaultRootV1 }
    internal sealed class PanelClipNode
    {
        public object Renderer,Root,Parent,Graphic,ChildRect,RendererObject;
        public int RendererId,RootId,GraphicId,ChildRectId;
        public int ParentId,RendererObjectId;
        public string CanonicalGraphic;
        public Rect Panel,ConvertedPanel,Child;
        public bool Clip,Cull,Pop;
        public Color Color;
        public float Alpha;
        public float? InheritedAlpha;
        public Vector2? Softness;
        public object[] Materials,Shaders,PopMaterials;
        public int[] MaterialIds,ShaderIds,PopMaterialIds;
    }
    internal sealed class PanelClipSnapshot
    {
        public object[] Inventory;
        public float[] RootPlacement;
        public PanelClipNode[] Nodes;
    }
    internal interface IPanelClipAccess
    {
        PanelClipSnapshot Capture(bool borrowed);
        void Enable(object renderer,Rect rectangle);
        void Disable(object renderer);
        bool InheritedAlphaAvailable {get;}
        bool SoftnessAvailable {get;}
    }
    // A public-field experiment, not complete rectangle/native-state ownership.
    public sealed class UiPanelClipScope : IDisposable
    {
        public const int MaximumRenderers=8192,MaximumComponents=65536,MaximumMaterialSlots=8;
        const int DiagnosticRenderers=64,MaximumDiagnosticCharacters=262144,MaximumObservations=8;
        struct DiagnosticNode
        {
            public int RendererId,RootId,GraphicId,ChildRectId,ParentId,RendererObjectId,MaterialCount,PopMaterialCount;
            public bool IsText,Clip,Cull,Pop;
            public Rect Panel,ConvertedPanel,Child;
            public Color Color;
            public float Alpha;
            public float? InheritedAlpha;
            public Vector2? Softness;
            public int[] MaterialIds,ShaderIds,PopMaterialIds;
        }
        struct Observation { public string Phase; public int RendererCount; public DiagnosticNode[] Nodes; }
        int droppedObservations,observationCount;
        readonly IPanelClipAccess access;
        readonly PanelClipSnapshot initial;
        PanelClipSnapshot placed;
        readonly Observation[] observations=new Observation[MaximumObservations];
        List<string> errors;
        bool[] attempted,cleanupTried;
        bool disposed,eyeActive;
        int activeEye=-1;
        public int Conflicts {get;private set;}
        public string LastError {get;private set;}
        public static UiPanelClipping Parse(string value)
        {
            if(value=="none")return UiPanelClipping.None;
            if(value=="canonical-ugui-default-root-v1")return UiPanelClipping.CanonicalUguiDefaultRootV1;
            throw new ArgumentException("UI.PanelClipping must be none or canonical-ugui-default-root-v1.");
        }
        public UiPanelClipScope(Canvas[] roots) : this(new CanonicalUguiPanelClipAccess(roots)) {}
        internal UiPanelClipScope(IPanelClipAccess access)
        {
            this.access=access;initial=access.Capture(false);ValidateShape(initial);
            foreach(var node in initial.Nodes)if(node.Clip)throw new InvalidOperationException("panel_clip_existing_native_clip");
            attempted=new bool[initial.Nodes.Length];cleanupTried=new bool[attempted.Length];LastError="";
            Observe("admission",initial);
        }
        static bool Finite(float value) {return !Single.IsNaN(value)&&!Single.IsInfinity(value);}
        static bool Finite(Rect value) {return Finite(value.x)&&Finite(value.y)&&Finite(value.width)&&Finite(value.height)&&value.width>0&&value.height>0;}
        static void ValidateShape(PanelClipSnapshot snapshot)
        {
            if(snapshot==null||snapshot.Inventory==null||snapshot.Inventory.Length==0||snapshot.Inventory.Length>MaximumComponents||snapshot.Nodes==null||snapshot.Nodes.Length==0||snapshot.Nodes.Length>MaximumRenderers||snapshot.RootPlacement==null||snapshot.RootPlacement.Length==0||snapshot.RootPlacement.Length>64*26)throw new InvalidOperationException("panel_clip_incomplete_or_empty_inventory");
            foreach(float v in snapshot.RootPlacement)if(!Finite(v))throw new InvalidOperationException("panel_clip_nonfinite_placement");
            foreach(var node in snapshot.Nodes)
            {
                if(node==null||node.Renderer==null||node.Root==null||!Finite(node.Panel)||!Finite(node.ConvertedPanel)||!Finite(node.Child)||!Finite(node.Alpha)||!Finite(node.Color.r)||!Finite(node.Color.g)||!Finite(node.Color.b)||!Finite(node.Color.a)||node.Materials==null||node.Shaders==null||node.Materials.Length!=1||node.Shaders.Length!=1||node.Materials[0]==null||node.Shaders[0]==null||node.PopMaterials==null||node.PopMaterials.Length!=0||node.Pop)throw new InvalidOperationException("panel_clip_required_fields_unavailable_or_noncanonical");
                if(node.InheritedAlpha.HasValue&&!Finite(node.InheritedAlpha.Value))throw new InvalidOperationException("panel_clip_nonfinite_inherited_alpha");
                if(node.Softness.HasValue&&(!Finite(node.Softness.Value.x)||!Finite(node.Softness.Value.y)||node.Softness.Value.x!=0||node.Softness.Value.y!=0))throw new InvalidOperationException("panel_clip_softness_not_zero_or_nonfinite");
                if(node.MaterialIds==null||node.MaterialIds.Length!=node.Materials.Length||node.ShaderIds==null||node.ShaderIds.Length!=node.Shaders.Length||node.PopMaterialIds==null||node.PopMaterialIds.Length!=node.PopMaterials.Length)throw new InvalidOperationException("panel_clip_material_identity_inventory_unavailable");
                if(node.Graphic==null||node.ChildRect==null||node.RendererObject==null||node.RendererId==0||node.RootId==0||node.GraphicId==0||node.ChildRectId==0||node.MaterialIds[0]==0||node.ShaderIds[0]==0)throw new InvalidOperationException("panel_clip_required_identity_unavailable");
                if(node.RendererObjectId==0||(node.CanonicalGraphic!="Image"&&node.CanonicalGraphic!="Text"))throw new InvalidOperationException("panel_clip_canonical_identity_unavailable");
            }
        }
        static bool Same(object[] a,object[] b)
        {if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;++i)if(!System.Object.ReferenceEquals(a[i],b[i]))return false;return true;}
        static bool Same(float[] a,float[] b)
        {if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;++i)if(a[i]!=b[i])return false;return true;}
        static bool Same(Rect a,Rect b) {return a.x==b.x&&a.y==b.y&&a.width==b.width&&a.height==b.height;}
        void Guard(PanelClipSnapshot current,bool placement)
        {
            ValidateShape(current);
            if(!Same(initial.Inventory,current.Inventory)||current.Nodes.Length!=initial.Nodes.Length)throw new InvalidOperationException("panel_clip_component_inventory_changed");
            if(placement && !Same(placed.RootPlacement,current.RootPlacement))throw new InvalidOperationException("panel_clip_owned_panel_placement_changed");
            for(int i=0;i<initial.Nodes.Length;++i)
            {
                var a=initial.Nodes[i];var b=current.Nodes[i];
                if(a.ParentId!=b.ParentId||a.RendererObjectId!=b.RendererObjectId||a.CanonicalGraphic!=b.CanonicalGraphic)throw new InvalidOperationException("panel_clip_public_identity_changed");
                if(!System.Object.ReferenceEquals(a.Renderer,b.Renderer)||!System.Object.ReferenceEquals(a.Root,b.Root)||!System.Object.ReferenceEquals(a.Parent,b.Parent)||!System.Object.ReferenceEquals(a.Graphic,b.Graphic)||!System.Object.ReferenceEquals(a.ChildRect,b.ChildRect)||!System.Object.ReferenceEquals(a.RendererObject,b.RendererObject)||a.RendererId!=b.RendererId||a.RootId!=b.RootId||a.GraphicId!=b.GraphicId||a.ChildRectId!=b.ChildRectId||!Same(a.Panel,b.Panel)||!Same(a.Materials,b.Materials)||!Same(a.Shaders,b.Shaders)||!Same(a.PopMaterials,b.PopMaterials))throw new InvalidOperationException("panel_clip_identity_hierarchy_rectangle_or_material_changed");
            }
        }
        public void RecordPanelPlacement()
        {
            if(disposed||placed!=null)return;
            var current=access.Capture(true);Guard(current,false);
            foreach(var node in current.Nodes)if(node.Clip)throw new InvalidOperationException("panel_clip_new_native_clip_before_placement");
            placed=current;
        }
        public void BeginEye(int eye)
        {
            if(disposed||eyeActive||placed==null||eye<0||eye>1)throw new InvalidOperationException("panel_clip_pass_not_admitted");
            var current=access.Capture(true);Guard(current,true);
            foreach(var node in current.Nodes)if(node.Clip)throw new InvalidOperationException("panel_clip_new_native_clip_before_eye");
            eyeActive=true;activeEye=eye;Array.Clear(attempted,0,attempted.Length);Array.Clear(cleanupTried,0,cleanupTried.Length);
            Observe(eye==0?"before_left_ui":"before_right_ui",current);
            for(int i=0;i<current.Nodes.Length;++i)
            {
                // Mark before the void native setter; throwing does not prove no write.
                attempted[i]=true;access.Enable(current.Nodes[i].Renderer,current.Nodes[i].Panel);
            }
        }
        public void ObserveAfterEye(int eye)
        {
            if(!eyeActive)return;
            eye=activeEye;
            try {var current=access.Capture(true);Guard(current,true);Observe(eye==0?"after_left_ui":"after_right_ui",current);foreach(var n in current.Nodes)if(!n.Clip)Conflict("panel_clip_flag_lost_during_ui");}
            catch {Conflict("panel_clip_post_ui_query_or_context_failure");}
        }
        void Conflict(string error) {++Conflicts;LastError=error;if(errors==null)errors=new List<string>();if(errors.Count<16&&!errors.Contains(error))errors.Add(error);}
        public void EndEye(int eye)
        {
            if(!eyeActive)return;
            eye=activeEye;
            try
            {
                PanelClipSnapshot current;
                try {current=access.Capture(true);Guard(current,true);}
                catch {Conflict("panel_clip_cleanup_context_unconfirmed_foreign_state_preserved");return;}
                for(int i=0;i<attempted.Length;++i)
                {
                    if(!attempted[i]||cleanupTried[i])continue;cleanupTried[i]=true;
                    if(!current.Nodes[i].Clip){attempted[i]=false;continue;}
                    try {access.Disable(current.Nodes[i].Renderer);}
                    catch {Conflict("panel_clip_disable_exception_no_second_write");}
                }
                try
                {
                    current=access.Capture(true);Guard(current,true);Observe(eye==0?"after_left_cleanup":"after_right_cleanup",current);
                    for(int i=0;i<attempted.Length;++i)if(attempted[i]){if(current.Nodes[i].Clip)Conflict("panel_clip_cleanup_flag_still_enabled");else attempted[i]=false;}
                }
                catch {Conflict("panel_clip_cleanup_readback_unconfirmed");}
            }
            finally {eyeActive=false;activeEye=-1;}
        }
        public void ObserveDesktop()
        {
            if(!disposed)return;
            try {var current=access.Capture(false);Guard(current,false);Observe("after_desktop_rebuild",current);foreach(var n in current.Nodes)if(n.Clip)Conflict("panel_clip_desktop_flag_enabled");}
            catch {Conflict("panel_clip_desktop_readback_unconfirmed");}
        }
        public void Dispose()
        {if(disposed)return;if(eyeActive)EndEye(-1);disposed=true;}
        static void AppendFloat(StringBuilder text,float v) { if(Finite(v)) text.Append(v.ToString("R",CultureInfo.InvariantCulture)); else text.Append("null"); }
        static void AppendRect(StringBuilder text,Rect r) { text.Append('['); AppendFloat(text,r.x); text.Append(','); AppendFloat(text,r.y); text.Append(','); AppendFloat(text,r.width); text.Append(','); AppendFloat(text,r.height); text.Append(']'); }
        static void AppendIds(StringBuilder text,int[] values)
        {
            if(values==null) { text.Append("null"); return; }
            text.Append('[');
            for(int i=0;i<values.Length;++i)
            {
                if(i!=0) text.Append(',');
                text.Append(values[i].ToString(CultureInfo.InvariantCulture));
            }
            text.Append(']');
        }
        static string FormatObservation(Observation observation)
        {
            var text=new StringBuilder("{\"phase\":\"").Append(observation.Phase).Append("\",\"rendererCount\":").Append(observation.RendererCount).Append(",\"droppedDetailedRenderers\":").Append(Math.Max(0,observation.RendererCount-DiagnosticRenderers)).Append(",\"renderers\":[");
            var nodes=observation.Nodes;
            for(int i=0;i<nodes.Length;++i)
            {
                if(i!=0)text.Append(',');var n=nodes[i];
                text.Append("{\"rendererId\":").Append(n.RendererId).Append(",\"rootId\":").Append(n.RootId).Append(",\"graphicId\":").Append(n.GraphicId).Append(",\"childRectId\":").Append(n.ChildRectId).Append(",\"parentId\":").Append(n.ParentId).Append(",\"rendererObjectId\":").Append(n.RendererObjectId).Append(",\"canonicalGraphic\":\"").Append(n.IsText?"Text":"Image").Append("\",\"activityChecked\":true").Append(",\"panelRootLocalRectangle\":");
                AppendRect(text,n.Panel);
                text.Append(",\"convertedPanelRootLocalRectangle\":");
                AppendRect(text,n.ConvertedPanel);
                text.Append(",\"childRootLocalRectangle\":");
                AppendRect(text,n.Child);
                text.Append(",\"clip\":").Append(n.Clip?"true":"false").Append(",\"cull\":").Append(n.Cull?"true":"false").Append(",\"color\":[");
                AppendFloat(text,n.Color.r); text.Append(','); AppendFloat(text,n.Color.g); text.Append(','); AppendFloat(text,n.Color.b); text.Append(','); AppendFloat(text,n.Color.a);
                text.Append("],\"alpha\":");
                AppendFloat(text,n.Alpha);
                text.Append(",\"inheritedAlpha\":");
                if(n.InheritedAlpha.HasValue) AppendFloat(text,n.InheritedAlpha.Value); else text.Append("null");
                text.Append(",\"softness\":");
                if(n.Softness.HasValue) { text.Append('['); AppendFloat(text,n.Softness.Value.x); text.Append(','); AppendFloat(text,n.Softness.Value.y); text.Append(']'); }
                else text.Append("null");
                text.Append(",\"materialCount\":").Append(n.MaterialCount).Append(",\"materialIds\":");
                AppendIds(text,n.MaterialIds);
                text.Append(",\"shaderIds\":");
                AppendIds(text,n.ShaderIds);
                text.Append(",\"popMaterialIds\":");
                AppendIds(text,n.PopMaterialIds);
                text.Append(",\"popMaterialCount\":").Append(n.PopMaterialCount).Append(",\"hasPopInstruction\":").Append(n.Pop?"true":"false").Append('}');
            }
            return text.Append("]}").ToString();
        }
        void Observe(string phase,PanelClipSnapshot value)
        {
            if(phase!="admission")for(int i=0;i<value.Nodes.Length;++i)
            {
                var a=initial.Nodes[i];var b=value.Nodes[i];
                if(a.Cull!=b.Cull||a.Alpha!=b.Alpha||a.Color.r!=b.Color.r||a.Color.g!=b.Color.g||a.Color.b!=b.Color.b||a.Color.a!=b.Color.a||a.InheritedAlpha!=b.InheritedAlpha)Conflict("panel_clip_unrelated_public_fields_changed_preserved");
            }
            if(observationCount==MaximumObservations){++droppedObservations;return;}
            // Retain only the bounded <=64 diagnostic fields so the full snapshot
            // (up to 8,192 nodes, component inventory, and engine refs) can be collected immediately.
            int limit=Math.Min(DiagnosticRenderers,value.Nodes.Length);
            var bounded=new DiagnosticNode[limit];
            for(int i=0;i<limit;++i)
            {
                var n=value.Nodes[i];
                bounded[i]=new DiagnosticNode
                {
                    RendererId=n.RendererId,RootId=n.RootId,GraphicId=n.GraphicId,ChildRectId=n.ChildRectId,
                    ParentId=n.ParentId,RendererObjectId=n.RendererObjectId,IsText=n.CanonicalGraphic=="Text",
                    Panel=n.Panel,ConvertedPanel=n.ConvertedPanel,Child=n.Child,Clip=n.Clip,Cull=n.Cull,
                    Color=n.Color,Alpha=n.Alpha,InheritedAlpha=n.InheritedAlpha,Softness=n.Softness,
                    MaterialCount=n.Materials.Length,MaterialIds=n.MaterialIds,ShaderIds=n.ShaderIds,
                    PopMaterialIds=n.PopMaterialIds,PopMaterialCount=n.PopMaterials.Length,Pop=n.Pop
                };
            }
            observations[observationCount++]=new Observation {Phase=phase,RendererCount=value.Nodes.Length,Nodes=bounded};
        }
        public string DiagnosticJson()
        {
            var formatted=new List<string>(observationCount);
            int totalLength=0,extraDropped=0;
            for(int i=0;i<observationCount;++i)
            {
                string record=FormatObservation(observations[i]);
                if(totalLength+record.Length>MaximumDiagnosticCharacters){++extraDropped;continue;}
                totalLength+=record.Length;
                formatted.Add(record);
            }
            var text=new StringBuilder("{\"mode\":\"canonical-ugui-default-root-v1\",\"completeNativeStateRestored\":false,\"foreignRectangleReplacementDetectable\":false,\"originalClipFlag\":false,\"inheritedAlphaAvailable\":");
            text.Append(access.InheritedAlphaAvailable?"true":"false")
                .Append(",\"softnessAvailable\":").Append(access.SoftnessAvailable?"true":"false")
                .Append(",\"inheritedAlphaUnavailableReason\":").Append(access.InheritedAlphaAvailable?"null":"\"public_getter_unavailable\"")
                .Append(",\"softnessUnavailableReason\":").Append(access.SoftnessAvailable?"null":"\"public_getter_unavailable\"")
                .Append(",\"droppedObservations\":").Append(droppedObservations+extraDropped)
                .Append(",\"conflicts\":").Append(Conflicts)
                .Append(",\"error\":\"").Append(LastError)
                .Append("\",\"errors\":[");
            if(errors!=null)
            {
                for(int i=0;i<errors.Count;++i)
                {
                    if(i!=0) text.Append(',');
                    text.Append('"').Append(errors[i]).Append('"');
                }
            }
            text.Append("],\"observations\":[");
            for(int i=0;i<formatted.Count;++i)
            {
                if(i!=0) text.Append(',');
                text.Append(formatted[i]);
            }
            return text.Append("]}").ToString();
        }
    }
}
