using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // Experimental screen-space adapter. It borrows only explicitly selected
    // root overlay canvases during the existing synchronized eye pair.
    public sealed class OverlayCanvasScope : IDisposable
    {
        const int RootLimit=64,RectLimit=8192;
        readonly List<CanvasState> canvases;
        List<CanvasState> inactiveCanvases;
        List<Renderer> worldRenderers;
        readonly List<RectState> rects;
        readonly RectBuffer sampleBuffer;
        CameraLocalRestoration guardedCache;
        RectState guardedCameraRect,guardedParentRect;
        int guardedCameraWriteAttempts,guardedParentWriteAttempts,guardedFinalWriteAttempts,guardedCameraLayoutAttempts,guardedParentLayoutAttempts;
        int guardedCameraWritesReturned,guardedParentWritesReturned,guardedFinalWritesReturned,guardedCameraLayoutReturned,guardedParentLayoutReturned;
        internal void TrackGuardedCameraOverlap(CameraLocalRestoration cache)
        {
            if(guardedCache!=null)return;
            guardedCache=cache;
            foreach(var state in rects)
            {
                if(System.Object.ReferenceEquals(state.Rect,cache.CachedTransform))guardedCameraRect=state;
                if(System.Object.ReferenceEquals(state.Rect,cache.CachedParent))guardedParentRect=state;
            }
        }
        void NoteGuardedWrite(RectState state,bool final)
        {
            if(guardedCache==null)return;
            if(System.Object.ReferenceEquals(state,guardedCameraRect)) {if(final)++guardedFinalWriteAttempts;else ++guardedCameraWriteAttempts;}
            if(!final && System.Object.ReferenceEquals(state,guardedParentRect))++guardedParentWriteAttempts;
        }
        void NoteGuardedLayoutWrite(RectState state)
        {
            if(guardedCache==null)return;
            if(System.Object.ReferenceEquals(state,guardedCameraRect))++guardedCameraLayoutAttempts;
            if(System.Object.ReferenceEquals(state,guardedParentRect))++guardedParentLayoutAttempts;
        }
        void NoteGuardedWriteReturned(RectState state,bool final)
        {
            if(guardedCache==null)return;
            if(System.Object.ReferenceEquals(state,guardedCameraRect)) {if(final)++guardedFinalWritesReturned;else ++guardedCameraWritesReturned;}
            if(!final && System.Object.ReferenceEquals(state,guardedParentRect))++guardedParentWritesReturned;
        }
        void NoteGuardedLayoutReturned(RectState state)
        {
            if(guardedCache==null)return;
            if(System.Object.ReferenceEquals(state,guardedCameraRect))++guardedCameraLayoutReturned;
            if(System.Object.ReferenceEquals(state,guardedParentRect))++guardedParentLayoutReturned;
        }
        internal string CachedGuardedCameraHandover()
        {
            var b=new StringBuilder("overlay_handover:\n  source: cached_rect_inventory_and_attempted_writes\n  attempts_are_not_successes: true\n  higher_ancestor_overlap: unavailable\n");
            b.Append("  tracked: "+(guardedCache!=null).ToString().ToLowerInvariant()+"\n");
            b.Append("  camera_rect_id: "+(guardedCameraRect==null?"null":guardedCameraRect.Id.ToString(CultureInfo.InvariantCulture))+"\n");
            b.Append("  direct_parent_rect_id: "+(guardedParentRect==null?"null":guardedParentRect.Id.ToString(CultureInfo.InvariantCulture))+"\n");
            b.Append("  camera_dispose_pose_write_attempts: "+guardedCameraWriteAttempts+"\n  parent_dispose_pose_write_attempts: "+guardedParentWriteAttempts+"\n  camera_final_rebuild_write_attempts: "+guardedFinalWriteAttempts+"\n");
            b.Append("  camera_dispose_pose_setters_returned: "+guardedCameraWritesReturned+"\n  parent_dispose_pose_setters_returned: "+guardedParentWritesReturned+"\n  camera_final_rebuild_setters_returned: "+guardedFinalWritesReturned+"\n");
            b.Append("  dispose_pose_fields: localRotation_localScale_anchoredPosition3D\n  dispose_layout_fields: anchorMin_anchorMax_pivot_sizeDelta\n  camera_dispose_layout_write_attempts: "+guardedCameraLayoutAttempts+"\n  parent_dispose_layout_write_attempts: "+guardedParentLayoutAttempts+"\n");
            b.Append("  camera_dispose_layout_setters_returned: "+guardedCameraLayoutReturned+"\n  parent_dispose_layout_setters_returned: "+guardedParentLayoutReturned+"\n  setter_return_does_not_prove_retained_value: true\n");
            b.Append("  scope_dispose_entered: "+disposed.ToString().ToLowerInvariant()+"\n  restoration_conflicts_at_publication: "+RestorationConflicts+"\n  selected_camera_rect_restorations_at_publication: "+SelectedCameraRectRestorations+"\n");
            CachedRect(b,"camera",guardedCameraRect);CachedRect(b,"direct_parent",guardedParentRect);return b.ToString();
        }
        static void CachedRect(StringBuilder b,string label,RectState state)
        {
            b.Append("  "+label+"_original_rect_values:");
            if(state==null){b.Append(" null\n");return;}
            b.Append("\n");
            CachedArray(b,"anchor_min",Values(state.AnchorMin));CachedArray(b,"anchor_max",Values(state.AnchorMax));CachedArray(b,"pivot",Values(state.Pivot));CachedArray(b,"size_delta",Values(state.Size));
            CachedArray(b,"local_position",Values(state.LocalPosition));CachedArray(b,"local_rotation_xyzw",Values(state.LocalRotation));
            CachedArray(b,"local_scale",Values(state.LocalScale));CachedArray(b,"anchored_position",Values(state.AnchoredPosition));
        }
        static void CachedArray(StringBuilder b,string label,float[] values)
        {
            b.Append("    "+label+": [");
            for(int i=0;i<values.Length;++i){if(i>0)b.Append(", ");float v=values[i];string text=((double)v).ToString("R",CultureInfo.InvariantCulture);b.Append(Single.IsNaN(v)||Single.IsInfinity(v)?"'"+text+"'":text);}b.Append("]\n");
        }
        List<string> errors;
        List<string> rectMismatches;
        readonly bool portalPanel;
        Dictionary<RectState,Vector3> roundedAnchors;
        readonly UiLayoutDiagnostics layoutInputs;
        DesktopLayoutFlush desktopLayoutFlush;
        CameraCurrentScope currentCameraRestoration;
        List<int> layoutContextIds;
        string layoutDiagnosticError;
        CanvasSample[] appliedEye0,appliedEye1,afterRenderEye0,afterRenderEye1;
        List<string> geometryChanges;
        readonly List<GameObject> isolatedObjects;
        readonly Camera camera;
        readonly bool includeLayers;
        OverlayLayerLease layerLease;
        OverlayOpacityLease opacityLease;
        OverlayWallTiming wallTiming;
        internal OverlayWallTiming WallTiming {get {return wallTiming;}}
        readonly NativeUiStateDiagnostics nativeUiState;
        readonly UiPanelClipScope panelClip;
        readonly bool panelClippingRequested;
        int reportedPanelClipConflicts;
        Camera uiCamera;
        readonly double unitsPerMeter;
        readonly double panelWidthMeters;
        readonly ScreenUiCameraStack screenCameras;
        readonly int screenCameraCount;
        readonly double desktopAspect;
        readonly bool usesBorrowedScreenCamera;
        CanvasState fullViewRoot;
        double fullViewWidth;
        internal void CoverEye(string name,EyeFrustum bounds,Position offset,Orientation rotation)
        {
            if(applied || !DepthSlice) throw new InvalidOperationException("Full-view UI requires an unprepared depth slice.");
            foreach(var state in canvases)
            {
                if(state.Name!=name) continue;
                if(fullViewRoot!=null && fullViewRoot!=state)
                    throw new InvalidOperationException("Full-view canvas name is ambiguous.");
                fullViewRoot=state;
                fullViewWidth=Math.Max(fullViewWidth,OverlayPanelGeometry.CoverWidth(bounds,offset,rotation,PlaneDistance,state.Width/state.Height));
            }
        }
        RigidPose commonHead;
        bool commonHeadSet;
        bool disposed,applied;
        string verificationPhase="scope-dispose";
        public readonly float PlaneDistance;
        public readonly int OriginalMask;
        public int AppliedMask { get; private set; }
        public int OverlayLayerMask { get; private set; }
        public int DestroyedObjects { get; private set; }
        public int RestorationConflicts { get; private set; }
        int matchingCanvasSettings;
        public int DerivedPositionRoundoff { get; private set; }
        public int RotationRoundoff { get; private set; }
        public int UnexpectedGeometryChanges { get; private set; }
        public int SelectedCameraRectRestorations { get; private set; }
        public int InactiveCanvasValidationPasses {get;private set;}
        internal bool PortalWorldUi { get; private set; }
        public int SelectedCount { get { return canvases.Count; } }
        internal bool HasUi { get { return SelectedCount != 0 || screenCameraCount != 0; } }
        internal bool HasSeparateUi { get { return UiMask != 0 || (UsesScreenPanel && HasUi); } }
        internal bool UsesScreenPanel { get { return screenCameras != null; } }

        internal void RenderScreenCameras(RenderTexture scratch, RenderTexture target)
        {
            VerifyScreenRoots();
            screenCameras.Render(uiCamera, scratch, target, commonHead, PlaneDistance, panelWidthMeters * unitsPerMeter, desktopAspect);
            VerifyScreenRoots();
        }

        internal void VerifyScreenRoots()
        {
            foreach (var state in canvases)
            {
                var canvas=state.Canvas;
                if (canvas==null || !canvas.isActiveAndEnabled || canvas.renderMode!=RenderMode.WorldSpace || canvas.worldCamera!=uiCamera)
                    throw new ScreenUiChangedException();
                if (state.Mode!=RenderMode.ScreenSpaceCamera) continue;
                var source=state.WorldCamera;
                // The world camera's viewport and target already belong to the eye lease.
                if (source==null || (source!=camera && (!source.isActiveAndEnabled || source.targetTexture!=null ||
                    !UnityValue.Same(source.rect,state.Viewport))))
                    throw new ScreenUiChangedException();
            }
        }
        internal bool CanBorrowWithoutMovingCamera()
        {
            foreach (var state in canvases)
                for (Transform parent=camera.transform;parent!=null;parent=parent.parent)
                    if (parent==state.Root) return false;
            return true;
        }

        public void GetPanelCorners(int index,Vector3[] corners)
        {
            if(!applied || disposed || canvases[index].Root==null)
                throw new InvalidOperationException("UI panel is unavailable during the isolated pass.");
            canvases[index].Root.GetWorldCorners(corners);
        }
        public int IsolatedMask {get {return layerLease==null?0:layerLease.Mask;}}
        public bool DepthSlice {get;private set;}
        public int UiMask {get {return DepthSlice?OverlayLayerMask:IsolatedMask;}}
        public void UseDepthSlice(Camera ui)
        {
            if(applied || uiCamera!=null || ui==null || ui==camera || OverlayLayerMask==0 || panelClip!=null)
                throw new InvalidOperationException("Invalid UI depth slice selection.");
            DepthSlice=true;uiCamera=ui;
        }
        public Position SliceEye(RigidPose eye,bool allowOblique,out double depth,out Position normal)
        {
            depth=OverlayPanelGeometry.SliceDepth(commonHead,eye,PlaneDistance,allowOblique,out normal);
            return OverlayPanelGeometry.SlicePoint(commonHead,eye.Position,PlaneDistance);
        }
        public string RestorationError { get { return errors==null || errors.Count==0 ? "" : String.Join("; ",errors.ToArray()); } }
        public void EnableWallTiming() {if(applied || layerLease!=null) throw new InvalidOperationException("Enable timing before UI layer selection.");wallTiming=new OverlayWallTiming();}
        public void RenderGameEye(int eye)
        {try {if(wallTiming==null) camera.Render();else wallTiming.Render(camera,eye,false);} finally {if(nativeUiState!=null) nativeUiState.Capture(eye==0?1:3);}}
        public void RenderUiEye(int eye)
        {
            try
            {
                if(panelClip!=null)
                {
                    if(layerLease==null||uiCamera==null)throw new InvalidOperationException("panel_clip_requires_isolated_ui_pass");
                    panelClip.BeginEye(eye);
                }
                if(wallTiming==null) OverlayCameraPass.Render(uiCamera);else wallTiming.Render(uiCamera,eye,true);
            }
            finally
            {
                try {if(panelClip!=null)panelClip.ObserveAfterEye(eye);if(nativeUiState!=null) nativeUiState.Capture(eye==0?2:4);}
                finally {if(panelClip!=null){panelClip.EndEye(eye);ReportPanelClipConflicts();}}
            }
        }
        void ReportPanelClipConflicts()
        {if(panelClip!=null)while(reportedPanelClipConflicts<panelClip.Conflicts){++reportedPanelClipConflicts;Conflict(panelClip.LastError);}}

        internal sealed class CanvasState
        {
            public Canvas Canvas;
            public string Name;
            public int Id;
            public RenderMode Mode;
            public Camera WorldCamera;
            public float Distance,ScaleFactor,ReferencePixels;
            public int SortingOrder,SortingLayer,TargetDisplay;
            public bool OverrideSorting,PixelPerfect,OverridePixelPerfect;
#if !UGEVR_UNITY55
            public AdditionalCanvasShaderChannels ShaderChannels;
#endif
            public RectTransform Root;
            public float Width,Height,ParentScale;
            public Rect Viewport;
            public int HierarchyDepth;
            public Vector2 Pivot;
            public string OriginalUiContext;
        }
        // Owned by one injector. The lease outlives Dispose on the overlay:
        // restoration verification and failure evidence still read its snapshots.
        internal sealed class RectBuffer : IDisposable
        {
            internal readonly List<CanvasState> Canvases=new List<CanvasState>();
            internal readonly List<CanvasState> InactiveCanvases=new List<CanvasState>();
            internal readonly CanvasSample[][] SampleSlots=new CanvasSample[4][];
            internal readonly List<RectState> Active=new List<RectState>();
            internal readonly HashSet<int> Seen=new HashSet<int>();
            internal readonly HashSet<int> InactiveSeen=new HashSet<int>();
            internal readonly List<Renderer> WorldRenderers=new List<Renderer>();
            // Reuse only result storage. Every root is queried again each pair.
            internal readonly List<CanvasRenderer> Renderers=new List<CanvasRenderer>();
            internal readonly List<Canvas> Nested=new List<Canvas>();
            internal readonly List<RectTransform> Descendants=new List<RectTransform>();
            internal readonly List<GameObject> IsolatedObjects=new List<GameObject>();
            internal readonly List<Component> ContextComponents=new List<Component>();
            internal readonly StringBuilder ContextBuffer=new StringBuilder(512);
            internal ScreenUiCameraStack ScreenCameras;
            readonly Stack<RectState> free=new Stack<RectState>();
            readonly Stack<CanvasState> freeCanvases=new Stack<CanvasState>();
            bool leased;
            internal RectBuffer Begin()
            {
                if(leased) throw new InvalidOperationException("Overlay snapshot buffer already in use.");
                leased=true;
                return this;
            }
            internal CanvasState RentCanvas(List<CanvasState> target)
            {
                if(!leased) throw new InvalidOperationException("Overlay snapshot buffer is not leased.");
                var state=freeCanvases.Count==0?new CanvasState():freeCanvases.Pop();
                target.Add(state);
                return state;
            }
            internal CanvasSample[] RentSamples(int slot,int count)
            {
                if(!leased) throw new InvalidOperationException("Overlay snapshot buffer is not leased.");
                CanvasSample[] samples=SampleSlots[slot];
                if(samples==null || samples.Length!=count)
                    SampleSlots[slot]=samples=new CanvasSample[count];
                return samples;
            }
            internal RectState Rent()
            {
                if(!leased) throw new InvalidOperationException("Overlay snapshot buffer is not leased.");
                var state=free.Count==0?new RectState():free.Pop();
                Active.Add(state);
                return state;
            }
            static void Release<T>(List<T> results)
            {
                results.Clear();
                // A refused hierarchy must not set the retained capacity forever.
                if(results.Capacity>RectLimit) results.Capacity=0;
            }
            void ReleaseCanvases(List<CanvasState> list)
            {
                for(int i=0;i<list.Count;++i)
                {
                    var state=list[i];
                    state.Canvas=null;
                    state.Name=null;
                    state.WorldCamera=null;
                    state.Root=null;
                    state.OriginalUiContext=null;
                    freeCanvases.Push(state);
                }
                list.Clear();
            }
            public void Dispose()
            {
                for(int i=0;i<SampleSlots.Length;++i)
                    if(SampleSlots[i]!=null) Array.Clear(SampleSlots[i],0,SampleSlots[i].Length);
                ReleaseCanvases(Canvases);
                ReleaseCanvases(InactiveCanvases);
                Release(Renderers);
                Release(WorldRenderers);
                InactiveSeen.Clear();
                Release(Nested);
                Release(Descendants);
                Release(IsolatedObjects);
                Release(ContextComponents);
                ContextBuffer.Length=0;
                if (ScreenCameras != null) ScreenCameras.Clear();
                if(ContextBuffer.Capacity>4096) ContextBuffer.Capacity=512;
                foreach(var state in Active)
                {
                    state.Rect=null;
                    state.Name=null;
                    free.Push(state);
                }
                Active.Clear();
                Seen.Clear();
                leased=false;
            }
        }
        internal sealed class RectState
        {
            public RectTransform Rect;
            public string Name;
            public string DiagnosticName()
            {
                if(Name!=null) return Name;
                try {return Rect==null?"":Rect.name ?? "";}
                catch {return "";}
            }
            public int Id;
            public Vector2 AnchorMin,AnchorMax,Pivot,Size;
            public Vector3 AnchoredPosition,LocalPosition,LocalScale;
            public Quaternion LocalRotation;
        }

        public OverlayCanvasScope(Camera camera,double unitsPerMeter,double planeDistanceMeters,bool includeLayers,double panelWidthMeters=1.8,bool captureLayoutInputs=false,string layoutInputRootRectIds=null,bool captureNativeUiState=false,int nativeUiRendererLimit=NativeUiStateDiagnostics.DefaultRendererLimit,UiPanelClipping panelClipping=UiPanelClipping.None,bool captureUiGraphicDetails=false)
            : this(camera,unitsPerMeter,planeDistanceMeters,includeLayers,panelWidthMeters,captureLayoutInputs,layoutInputRootRectIds,captureNativeUiState,nativeUiRendererLimit,panelClipping,null,captureUiGraphicDetails) {}
        sealed class ParentFirst : IComparer<CanvasState>
        {
            internal static readonly ParentFirst Order = new ParentFirst();
            public int Compare(CanvasState a, CanvasState b)
            {
                return a.HierarchyDepth == b.HierarchyDepth ? a.Id.CompareTo(b.Id) : a.HierarchyDepth.CompareTo(b.HierarchyDepth);
            }
        }

        static bool IsScreenRoot(Canvas canvas, int display, bool includeScreenCamera)
        {
            return canvas.renderMode == RenderMode.ScreenSpaceOverlay ? canvas.targetDisplay == display :
                includeScreenCamera && ScreenCameraHudCapture.DesktopCanvas(canvas, display) &&
                ScreenUiCameraStack.ValidViewport(canvas.worldCamera.rect);
        }

        internal OverlayCanvasScope(Camera camera,double unitsPerMeter,double planeDistanceMeters,bool includeLayers,double panelWidthMeters,bool captureLayoutInputs,string layoutInputRootRectIds,bool captureNativeUiState,int nativeUiRendererLimit,UiPanelClipping panelClipping,Func<Canvas[],UiPanelClipScope> clipFactory,bool captureUiGraphicDetails=false,RectBuffer buffer=null,bool depthSliceOnly=false,bool screenCameraCanvases=false,Camera desktopCamera=null,double portalHeightMeters=0)
        {
            // A depth slice needs the renderer mask, but never borrows object layers.
            if(!depthSliceOnly) isolatedObjects=buffer==null?new List<GameObject>():buffer.IsolatedObjects;
            canvases=buffer==null?new List<CanvasState>():buffer.Canvases;
            rects=buffer==null?new List<RectState>():buffer.Active;
            sampleBuffer=buffer;
            if(captureLayoutInputs) layoutInputs=new UiLayoutDiagnostics(layoutInputRootRectIds);
            if(captureNativeUiState) nativeUiState=new NativeUiStateDiagnostics(camera,nativeUiRendererLimit,captureUiGraphicDetails);
            this.camera=camera; this.includeLayers=includeLayers;
            portalPanel=portalHeightMeters>0;
            desktopCamera=desktopCamera ?? camera;
            int display=desktopCamera.targetDisplay;
            if (portalHeightMeters > 0 && camera.orthographic)
            {
                // The portal displays an orthographic source as a single flat
                // image. Fit its existing world extents before compositing it.
                var projection = camera.projectionMatrix;
                double x = Math.Abs(projection[0,0]), y = Math.Abs(projection[1,1]);
                if (x > 0 && y > 0 && !Double.IsInfinity(x) && !Double.IsInfinity(y))
                {
                    panelWidthMeters = 2 / x / unitsPerMeter;
                    portalHeightMeters = 2 / y / unitsPerMeter;
                }
            }
            this.unitsPerMeter=unitsPerMeter;this.panelWidthMeters=panelWidthMeters;
            OriginalMask=camera.cullingMask; AppliedMask=OriginalMask;
            double near=camera.nearClipPlane,far=camera.farClipPlane;
            if (Double.IsNaN(planeDistanceMeters) || Double.IsInfinity(planeDistanceMeters) || planeDistanceMeters<=0 || far<=near)
                throw new ArgumentException("UI plane distance needs a finite positive distance and valid camera clipping.");
            double margin=Math.Min((far-near)*.1,Math.Max(.0001,unitsPerMeter*.01));
            PlaneDistance=(float)Math.Max(near+margin,Math.Min(far-margin,planeDistanceMeters*unitsPerMeter));
            OverlayPanelGeometry.PixelScale(panelWidthMeters,1,1);
            var seen=buffer==null?new HashSet<int>():buffer.Seen;
            var inactiveSeen=buffer?.InactiveSeen??new HashSet<int>();
            worldRenderers=buffer?.WorldRenderers;
            contextComponents=buffer?.ContextComponents;
            contextBuffer=buffer?.ContextBuffer;
            var renderers=buffer?.Renderers??new List<CanvasRenderer>();
            var nestedCanvases=buffer?.Nested??new List<Canvas>();
            var descendants=buffer?.Descendants??new List<RectTransform>();
            if (screenCameraCanvases)
            {
                var pixels=desktopCamera.pixelRect;
                var viewport=desktopCamera.rect;
                desktopAspect=ScreenUiCameraStack.ValidViewport(viewport) && pixels.width>0 && pixels.height>0
                    ? (double)pixels.width * viewport.height / (pixels.height * viewport.width)
                    : (double)Screen.width / Math.Max(1, Screen.height);
                screenCameras=buffer==null ? new ScreenUiCameraStack() :
                    buffer.ScreenCameras ?? (buffer.ScreenCameras=new ScreenUiCameraStack());
            }
            foreach (Canvas canvas in UnityEngine.Object.FindObjectsOfType(typeof(Canvas)))
            {
                if (canvas==null || !canvas.isActiveAndEnabled || !canvas.isRootCanvas) continue;
                if (portalPanel && screenCameraCanvases && canvas.renderMode==RenderMode.WorldSpace &&
                    canvas.gameObject.layer==PortalUiCamera.Layer) PortalWorldUi=true;
                if (!IsScreenRoot(canvas,display,screenCameraCanvases)) continue;
                if (canvases.Count==RootLimit) throw new InvalidOperationException("Overlay UI exceeds 64 active roots; an explicit profile selection is required.");
                RectTransform root=canvas.transform as RectTransform;
                if (root==null || root.rect.width<=0 || root.rect.height<=0) throw new InvalidOperationException("Overlay "+canvas.name+" has no usable desktop rectangle.");
                float parentScale=1;
                if (root.parent!=null)
                {
                    Vector3 scale=root.parent.lossyScale;
                    float tolerance=Math.Max(.000001f,Math.Abs(scale.x)*.00001f);
                    if (scale.x<=0 || Math.Abs(scale.x-scale.y)>tolerance || Math.Abs(scale.x-scale.z)>tolerance)
                        throw new InvalidOperationException("Overlay "+canvas.name+" needs an explicit parent adapter: only positive uniform parent scale is supported by the common panel.");
                    parentScale=scale.x;
                }
                var state=buffer==null?new CanvasState():buffer.RentCanvas(canvases);
                if(buffer==null) canvases.Add(state);
                state.Canvas=canvas;state.Name=canvas.name;state.Id=canvas.GetInstanceID();state.Mode=canvas.renderMode;
                state.WorldCamera=canvas.worldCamera;state.Distance=canvas.planeDistance;state.ScaleFactor=canvas.scaleFactor;state.ReferencePixels=canvas.referencePixelsPerUnit;
                state.SortingOrder=canvas.sortingOrder;state.SortingLayer=canvas.sortingLayerID;state.TargetDisplay=canvas.targetDisplay;
                state.OverrideSorting=canvas.overrideSorting;state.PixelPerfect=canvas.pixelPerfect;state.OverridePixelPerfect=canvas.overridePixelPerfect;
#if !UGEVR_UNITY55
                state.ShaderChannels=canvas.additionalShaderChannels;
#endif
                state.Root=root;state.Width=root.rect.width;state.Height=root.rect.height;state.Pivot=root.pivot;state.ParentScale=parentScale;state.OriginalUiContext=UiContext(canvas);
                if (screenCameraCanvases)
                {
                    state.Viewport=state.Mode==RenderMode.ScreenSpaceCamera ? state.WorldCamera.rect : new Rect(0,0,1,1);
                    if (state.Mode==RenderMode.ScreenSpaceCamera && state.WorldCamera==camera) usesBorrowedScreenCamera=true;
                    state.HierarchyDepth=0;
                    for (var parent=root.parent;parent!=null;parent=parent.parent) ++state.HierarchyDepth;
                }
                OverlayLayerMask|=1<<canvas.gameObject.layer;
                isolatedObjects?.Add(canvas.gameObject);
                if(nativeUiState!=null)nativeUiState.RegisterGraphicRoot(canvases[canvases.Count-1].Id,root);
                canvas.GetComponentsInChildren(true,renderers);
                foreach (CanvasRenderer renderer in renderers)
                    if (renderer!=null)
                    {
                        OverlayLayerMask|=1<<renderer.gameObject.layer;isolatedObjects?.Add(renderer.gameObject);
                        if(nativeUiState!=null) nativeUiState.Admit(renderer,canvases[canvases.Count-1].Id);
                    }
                canvas.GetComponentsInChildren(true,nestedCanvases);
                foreach(Canvas nested in nestedCanvases)
                {
                    if(nested==null) continue;
                    if(nested!=canvas && nested.isRootCanvas)
                    {
                        if(!nested.isActiveAndEnabled)
                        {
                            if(inactiveSeen.Add(nested.GetInstanceID()))
                            {
                                if(inactiveCanvases!=null && inactiveCanvases.Count==RootLimit) throw new InvalidOperationException("Overlay UI exceeds 64 protected inactive canvas boundaries; use an explicit UI adapter.");
                                if(HasActiveWorldRenderer(nested))
                                    throw new InvalidOperationException("Inactive canvas "+BoundedName(nested.name)+" contains an active world renderer; its hierarchy needs an explicit UI adapter.");
                                if(inactiveCanvases==null) inactiveCanvases=buffer==null?new List<CanvasState>():buffer.InactiveCanvases;
                                var inactiveState=buffer==null?new CanvasState():buffer.RentCanvas(inactiveCanvases);
                                if(buffer==null) inactiveCanvases.Add(inactiveState);
                                SnapshotInactiveCanvas(nested,inactiveState);
                            }
                        }
                        else if (!screenCameraCanvases || !IsScreenRoot(nested,display,true))
                        {
                            throw new InvalidOperationException("Overlay "+BoundedName(canvas.name)+" contains independent canvas "+BoundedName(nested.name)+
                                " id="+nested.GetInstanceID()+" mode="+nested.renderMode+" active="+nested.isActiveAndEnabled+" display="+nested.targetDisplay+
                                "; an explicit UI adapter is required before borrowing its hierarchy.");
                        }
                    }
                    isolatedObjects?.Add(nested.gameObject);
                }
                canvas.GetComponentsInChildren(true,descendants);
                foreach (RectTransform rect in descendants)
                {
                    if (rect==null) continue;
                    int id=rect.GetInstanceID();
                    if(!seen.Add(id)) continue;
                    if (rects.Count==RectLimit) throw new InvalidOperationException("Overlay UI exceeds 8192 RectTransforms; an explicit profile selection is required.");
                    var saved=buffer==null?new RectState():buffer.Rent();
                    if(buffer==null) rects.Add(saved);
                    saved.Rect=rect;saved.Id=id;
                    // Component.name copies a managed string for every descendant.
                    // Layout diagnostics need the admission name, ordinary failures
                    // can resolve the live label by reference and retain the saved ID.
                    saved.Name=depthSliceOnly && layoutInputs==null && !System.Object.ReferenceEquals(rect,root)?null:rect.name;
                    saved.AnchorMin=rect.anchorMin;saved.AnchorMax=rect.anchorMax;saved.Pivot=rect.pivot;saved.Size=rect.sizeDelta;
                    saved.AnchoredPosition=ReadPositions(rect,out saved.LocalPosition);
                    saved.LocalScale=rect.localScale;saved.LocalRotation=rect.localRotation;
                    if(layoutInputs!=null) layoutInputs.RegisterSnapshot(rect,canvas,saved.Id,saved.Name);
                }
                renderers.Clear();
                nestedCanvases.Clear();
                descendants.Clear();
            }
            if (screenCameraCanvases)
            {
                canvases.Sort(ParentFirst.Order);
                // A portal borrows Canvas roots directly into the game camera.
                // Dedicated camera-only UI belongs to the isolated stereo pass.
                if (portalHeightMeters == 0) screenCameras.Discover(desktopCamera);
                screenCameraCount=screenCameras.Count;
            }
            if (portalHeightMeters > 0)
            {
                // Fit one shared desktop inside the opening. Keep every root at
                // the same scale, including split-screen camera viewports.
                if (screenCameraCanvases)
                    this.panelWidthMeters = Math.Min(this.panelWidthMeters, portalHeightMeters * desktopAspect);
                foreach (var root in canvases)
                    if (root.Mode == RenderMode.ScreenSpaceOverlay)
                        this.panelWidthMeters = Math.Min(this.panelWidthMeters, portalHeightMeters * root.Width / root.Height);
            }
            if(layoutInputs!=null) layoutInputs.FinishAdmission();
            CaptureLayoutPhase(0);
            if(nativeUiState!=null) nativeUiState.Capture(0);
            if(panelClipping!=UiPanelClipping.None)
            {
                if(panelClipping!=UiPanelClipping.CanonicalUguiDefaultRootV1)throw new ArgumentException("Unknown panel clipping mode.");
                panelClippingRequested=true;
                if(canvases.Count>0)
                {
                    var roots=new Canvas[canvases.Count];for(int i=0;i<roots.Length;++i)roots[i]=canvases[i].Canvas;
                    panelClip=clipFactory==null?new UiPanelClipScope(roots):clipFactory(roots);
                }
            }
        }

        // Prepare shared hierarchy/layout before either camera eye pose is set.
        // A borrowed root may be an ancestor of the selected camera.
        public void PrepareForPair()
        {
            if (disposed) throw new ObjectDisposedException("OverlayCanvasScope");
            if (canvases.Count==0) return;
            if (!commonHeadSet) throw new InvalidOperationException("Common UI head pose must be set before rendering either eye.");
            if (!applied) PrepareCommonPanel();
        }
        public void ApplyEye(int eye=0)
        {
            // Retain lazy preparation for existing standalone callers. The
            // injector prepares explicitly before assigning the first eye.
            PrepareForPair();
            if (canvases.Count==0) return;
            if(panelClip!=null)panelClip.RecordPanelPlacement();
            if(eye>=0 && eye<2) CaptureLayoutPhase(eye==0?1:3);
            if (eye==0) appliedEye0=SampleCanvases(0);
            else if (eye==1) appliedEye1=SampleCanvases(1);
        }
        public void SetDesktopLayoutFlush(DesktopLayoutFlush evidence) {desktopLayoutFlush=evidence;}
        public void SetCommonHead(RigidPose head) {if (applied) throw new InvalidOperationException("Common panel pose cannot change between eyes.");commonHead=head;commonHeadSet=true;}
        internal void UseOpacity(float multiplier)
        {
            if (applied || disposed || opacityLease!=null) throw new InvalidOperationException("HUD opacity requires an unprepared overlay.");
            if (multiplier==1 || canvases.Count==0) return;
            var roots=new Canvas[canvases.Count];
            for (int i=0;i<roots.Length;i++) roots[i]=canvases[i].Canvas;
            opacityLease=new OverlayOpacityLease(roots,multiplier);
        }
        public void UseAfterEffectsCamera(Camera ui,int isolationLayer=-1,int sceneScanLimit=OverlayLayerInventory.DefaultScanLimit)
        {
            if(applied) throw new InvalidOperationException("UI pass selection cannot change between eyes.");
            if(canvases.Count==0)
            {
                if(UsesScreenPanel) uiCamera=ui;
                return;
            }
            if(isolatedObjects==null) throw new InvalidOperationException("Depth-only inventory cannot borrow UI layers.");
            layerLease=new OverlayLayerLease(isolatedObjects,isolationLayer,sceneScanLimit,wallTiming);uiCamera=ui;
        }
        public void ValidateLayerExclusive(string stage="validation") {if(layerLease!=null) layerLease.ValidateExclusive(stage);}
        public void CaptureNativeUiAfterRestoration() {if(nativeUiState!=null) nativeUiState.Capture(5);}
        public void SetCurrentCameraRestoration(CameraCurrentScope scope) {currentCameraRestoration=scope;}
        public void ValidateInactiveCanvases(string stage)
        {
            if (opacityLease!=null) opacityLease.VerifyApplied();
            if(inactiveCanvases!=null)
                foreach(CanvasState state in inactiveCanvases)
            {
                Canvas canvas=state.Canvas;
                if(canvas==null) continue;
                string reason;
                try {reason=canvas.isActiveAndEnabled?"became active":(!CanvasSettingsEqual(state)?"changed its protected settings":HasActiveWorldRenderer(canvas)?"contains an active world renderer":null);}
                catch(Exception queryError) {reason="could not be validated: "+BoundedName(queryError.Message);}
                if(reason==null) continue;
                string error="Protected inactive canvas "+BoundedName(state.Name)+" id="+state.Id+" mode="+state.Mode+" "+reason+" during "+stage+"; the eye pair cannot be submitted. Its current activity is preserved.";
                Conflict(error);
                throw new InvalidOperationException(error);
            }
            ++InactiveCanvasValidationPasses;
        }
        public void RecordAfterRender(int eye)
        {
            if (eye<0 || eye>1 || !applied) return;
            CaptureLayoutPhase(eye==0?2:4);
            var after=SampleCanvases(eye==0?2:3);
            var appliedEye=eye==0?appliedEye0:appliedEye1;
            if (eye==0) afterRenderEye0=after;
            else afterRenderEye1=after;
            if (!SameSamples(after,appliedEye))
            {
                ++UnexpectedGeometryChanges;
                if (geometryChanges==null) geometryChanges=new List<string>(2);
                if (geometryChanges.Count<2) geometryChanges.Add("eye "+eye+" canvas state changed during Camera.Render; compare appliedEyes and afterRenderEyes.");
            }
        }
        public void ApplyMaskTo(Camera target)
        {
            if (applied && target != null) target.cullingMask = AppliedMask;
        }
        void PrepareCommonPanel()
        {
            applied=true;
            ValidateInactiveCanvases("before UI borrowing");
            if(layerLease!=null) layerLease.Apply();
            AppliedMask=layerLease!=null?OriginalMask & ~layerLease.Mask:(includeLayers && !DepthSlice?OriginalMask | OverlayLayerMask:OriginalMask);
            camera.cullingMask=AppliedMask;
            foreach (CanvasState state in canvases)
            {
                if (state.Canvas==null) continue;
                state.Canvas.renderMode=RenderMode.WorldSpace;
                state.Canvas.worldCamera=uiCamera ?? camera;
                state.Canvas.planeDistance=PlaneDistance;
                if (UsesScreenPanel)
                {
                    if (state.Canvas.scaleFactor!=state.ScaleFactor) state.Canvas.scaleFactor=state.ScaleFactor;
                    if (state.Canvas.referencePixelsPerUnit!=state.ReferencePixels) state.Canvas.referencePixelsPerUnit=state.ReferencePixels;
                }
            }
            long rebuildStart=wallTiming==null?0:OverlayWallTiming.Timestamp();
            Canvas.ForceUpdateCanvases();
            if(wallTiming!=null) wallTiming.PanelRebuildTicks=OverlayWallTiming.Timestamp()-rebuildStart;
            foreach (CanvasState state in canvases)
            {
                if (state.Canvas==null || state.Root==null) continue;
                // Keep the desktop's logical aspect and dimensions. No eye viewport
                // participates in layout or physical placement.
                state.Root.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,state.Width);
                state.Root.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,state.Height);
                double width=panelWidthMeters*unitsPerMeter;
                if(state==fullViewRoot) width=Math.Max(width,fullViewWidth);
                var head=commonHead;
                double aspect=state.Width/state.Height;
                float parentScale=state.ParentScale;
                if (UsesScreenPanel)
                {
                    var viewport=state.Viewport;
                    head.Position+=head.Rotation.Rotate(new Position((viewport.x+viewport.width*.5-.5)*width,
                        (viewport.y+viewport.height*.5-.5)*width/desktopAspect,0));
                    width*=viewport.width;
                    // The root metrics already include the desktop CanvasScaler.
                    // Use the live parent scale after an independent ancestor was placed.
                    if (state.Root.parent!=null) parentScale=state.Root.parent.lossyScale.x;
                }
                RigidPose panel=OverlayPanelGeometry.Place(head,PlaneDistance,width,aspect,state.Pivot.x,state.Pivot.y);
                if(DepthSlice)
                {
                    panel.Position=OverlayPanelGeometry.SlicePoint(commonHead,panel.Position,PlaneDistance);
                    width*=OverlayPanelGeometry.SliceScale;
                }
                state.Root.position=new Vector3((float)panel.Position.X,(float)panel.Position.Y,(float)panel.Position.Z);
                state.Root.rotation=new Quaternion((float)panel.Rotation.X,(float)panel.Rotation.Y,(float)panel.Rotation.Z,(float)panel.Rotation.W);
                float scale=(float)OverlayPanelGeometry.PixelScale(width,state.Width,parentScale);
                state.Root.localScale=new Vector3(scale,scale,scale);
            }
            if (opacityLease!=null) opacityLease.Apply();
        }

        void Conflict(string text)
        {
            ++RestorationConflicts;
            if (errors==null) errors=new List<string>();
            if (errors.Count<64) errors.Add(text.Length>256?text.Substring(0,256):text);
        }
        public void Dispose()
        {
            if (disposed) return; disposed=true;
            if (screenCameras!=null) screenCameras.Clear();
            if(panelClip!=null){panelClip.Dispose();ReportPanelClipConflicts();}
            if (!applied) return;
            if (opacityLease!=null) opacityLease.Restore(Conflict);
            foreach (CanvasState state in canvases)
            {
                Canvas canvas=state.Canvas;
                if (canvas==null) { ++DestroyedObjects; continue; }
                SetCanvas(state," render mode",(c,s)=>c.renderMode=s.Mode);
                SetCanvas(state," world camera",(c,s)=>c.worldCamera=s.WorldCamera!=null?s.WorldCamera:null);
                SetCanvas(state," plane distance",(c,s)=>c.planeDistance=s.Distance);
                // Mode changes can run callbacks. Inspect the live settings only
                // after the borrowed fields are back, then verify again below.
                if(DepthSlice)
                {
                    try
                    {
                        if(SettingsMatch(canvas,state))
                        {
                            ++matchingCanvasSettings;
                            continue;
                        }
                    }
                    catch(Exception error) {Conflict(state.Name+" read before canvas restoration: "+error.Message);}
                }
                RestoreSettings(state);
            }
            if(layerLease!=null)
            {
                layerLease.Dispose();DestroyedObjects+=layerLease.DestroyedObjects;
                foreach(string error in layerLease.Errors) Conflict(error);
            }
            long rebuildStart=wallTiming==null?0:OverlayWallTiming.Timestamp();
            // A desktop screen-camera root must not rebuild against the eye
            // viewport. The final rebuild runs after CameraState is restored.
            if (!usesBorrowedScreenCamera || camera==null || camera.targetTexture==null)
            {
                try { Canvas.ForceUpdateCanvases(); }
                catch (Exception error) { Conflict("restore canvas geometry: "+error.Message); }
            }
            if(wallTiming!=null) wallTiming.RestoreRebuildTicks=OverlayWallTiming.Timestamp()-rebuildStart;
            long restoreStart=wallTiming==null?0:OverlayWallTiming.Timestamp();
            foreach (RectState state in rects)
            {
                RectTransform rect=state.Rect;
                if (rect==null) { ++DestroyedObjects; continue; }
                // In the opt-in slice pass many inactive descendants are unchanged.
                // Avoid dirtying their layout. The final post-rebuild check still
                // covers every rectangle, including these exact matches.
                if((DepthSlice || portalPanel) && state!=guardedCameraRect && state!=guardedParentRect)
                {
                    try {if(MatchesSnapshot(state,rect)) continue;}
                    catch(Exception error) {Conflict("Read before rect restoration: "+error.Message);}
                }
                RestoreRect(state,rect);
            }
            if(wallTiming!=null) wallTiming.RectRestoreTicks=OverlayWallTiming.Timestamp()-restoreStart;
            VerifyRestoredCanvases();
            if (camera!=null)
            {
                try { camera.cullingMask=OriginalMask; }
                catch (Exception error) { Conflict("restore camera UI layers: "+error.Message); }
            }
            CaptureLayoutPhase(5);
        }
        void VerifyRestoredCanvases()
        {
            foreach (CanvasState state in canvases)
            {
                if (state.Canvas==null) continue;
                try
                {
                    Canvas canvas=state.Canvas;
                    if (canvas.renderMode!=state.Mode || canvas.worldCamera!=state.WorldCamera || canvas.planeDistance!=state.Distance ||
                        !SettingsMatch(canvas,state))
                        Conflict(state.Name+" canvas did not retain its restored values.");
                }
                catch (Exception error) { Conflict(state.Name+" verify restoration: "+error.Message); }
            }
        }
        static bool SettingsMatch(Canvas canvas,CanvasState state)
        {
            return canvas.overrideSorting==state.OverrideSorting && canvas.sortingLayerID==state.SortingLayer && canvas.sortingOrder==state.SortingOrder &&
                canvas.targetDisplay==state.TargetDisplay && canvas.pixelPerfect==state.PixelPerfect && canvas.overridePixelPerfect==state.OverridePixelPerfect &&
#if !UGEVR_UNITY55
                canvas.additionalShaderChannels==state.ShaderChannels &&
#endif
                canvas.scaleFactor==state.ScaleFactor && canvas.referencePixelsPerUnit==state.ReferencePixels;
        }
        // Pass the saved state explicitly so the compiler can reuse each
        // setter delegate. Only format the diagnostic label on failure.
        void SetCanvas(CanvasState state,string field,Action<Canvas,CanvasState> setter)
        {
            try {setter(state.Canvas,state);}
            catch(Exception error) {Conflict(state.Name+field+": "+error.Message);}
        }
        void RestoreSettings(CanvasState state)
        {
            SetCanvas(state," sorting override",(c,s)=>c.overrideSorting=s.OverrideSorting);
            SetCanvas(state," sorting layer",(c,s)=>c.sortingLayerID=s.SortingLayer);
            SetCanvas(state," sorting order",(c,s)=>c.sortingOrder=s.SortingOrder);
            SetCanvas(state," display",(c,s)=>c.targetDisplay=s.TargetDisplay);
            SetCanvas(state," pixel perfect",(c,s)=>c.pixelPerfect=s.PixelPerfect);
            SetCanvas(state," pixel perfect override",(c,s)=>c.overridePixelPerfect=s.OverridePixelPerfect);
#if !UGEVR_UNITY55
            SetCanvas(state," shader channels",(c,s)=>c.additionalShaderChannels=s.ShaderChannels);
#endif
            SetCanvas(state," scale factor",(c,s)=>c.scaleFactor=s.ScaleFactor);
            SetCanvas(state," reference pixels",(c,s)=>c.referencePixelsPerUnit=s.ReferencePixels);
        }
        // Avoid delegate/closure allocations and diagnostic string formatting
        // on the happy path when restoring rectangles.
        void RestoreRect(RectState state,RectTransform rect)
        {
            try { NoteGuardedLayoutWrite(state); rect.anchorMin=state.AnchorMin; NoteGuardedLayoutReturned(state); }
            catch (Exception error) { Conflict("rect anchor min: "+error.Message); }
            try { NoteGuardedLayoutWrite(state); rect.anchorMax=state.AnchorMax; NoteGuardedLayoutReturned(state); }
            catch (Exception error) { Conflict("rect anchor max: "+error.Message); }
            try { NoteGuardedLayoutWrite(state); rect.pivot=state.Pivot; NoteGuardedLayoutReturned(state); }
            catch (Exception error) { Conflict("rect pivot: "+error.Message); }
            try { NoteGuardedLayoutWrite(state); rect.sizeDelta=state.Size; NoteGuardedLayoutReturned(state); }
            catch (Exception error) { Conflict("rect size: "+error.Message); }
            try { NoteGuardedWrite(state,false); rect.localRotation=state.LocalRotation; NoteGuardedWriteReturned(state,false); }
            catch (Exception error) { Conflict("rect rotation: "+error.Message); }
            try { NoteGuardedWrite(state,false); rect.localScale=state.LocalScale; NoteGuardedWriteReturned(state,false); }
            catch (Exception error) { Conflict("rect scale: "+error.Message); }
            try { NoteGuardedWrite(state,false); RestoreAnchored(rect,state.AnchoredPosition); NoteGuardedWriteReturned(state,false); }
            catch (Exception error) { Conflict("rect anchored position: "+error.Message); }
            try { VerifyRect(state,rect,true); }
            catch (Exception error) { Conflict("verify rect restoration "+state.DiagnosticName()+": "+error.Message); }
        }
        // The 3D setter can write localPosition after anchoredPosition. That
        // round trip subtracts the anchor reference and loses bits in XY.
        // Finish with canonical anchored XY and keep exact verification.
        static void RestoreAnchored(RectTransform rect,Vector3 anchored)
        {
            var local=rect.localPosition;
            if(local.z!=anchored.z)
                rect.localPosition=new Vector3(local.x,local.y,anchored.z);
            rect.anchoredPosition=new Vector2(anchored.x,anchored.y);
        }
        void RestoreCameraRect(RectState state,RectTransform cameraRect)
        {
            // CameraState writes world position/rotation after this scope
            // restored local UI values. World-to-local float cancellation
            // can lose a small anchored offset. Restore its saved canonical
            // local pose last; no changed local value is accepted as roundoff.
            try { NoteGuardedWrite(state,true); cameraRect.localRotation=state.LocalRotation; NoteGuardedWriteReturned(state,true); }
            catch (Exception error) { Conflict("final selected camera rect rotation "+state.DiagnosticName()+": "+error.Message); }
            try { NoteGuardedWrite(state,true); RestoreAnchored(cameraRect,state.AnchoredPosition); NoteGuardedWriteReturned(state,true); }
            catch (Exception error) { Conflict("final selected camera rect anchored position "+state.DiagnosticName()+": "+error.Message); }
            ++SelectedCameraRectRestorations;
        }
        void CaptureLayoutPhase(int phase)
        {
            if(layoutInputs==null) return;
            try {layoutInputs.Capture(phase);}
            catch(Exception diagnosticError) {layoutDiagnosticError=BoundedName(diagnosticError.Message);}
        }
        void NoteLayoutContext(int rectId)
        {
            if(layoutInputs!=null)
            {
                if(layoutContextIds==null) layoutContextIds=new List<int>();
                if(layoutContextIds.Count<64 && !layoutContextIds.Contains(rectId)) layoutContextIds.Add(rectId);
            }
        }
        static void SnapshotInactiveCanvas(Canvas canvas,CanvasState state)
        {
            state.Canvas=canvas;state.Name=canvas.name;state.Id=canvas.GetInstanceID();state.Mode=canvas.renderMode;
            state.WorldCamera=canvas.worldCamera;state.Distance=canvas.planeDistance;state.ScaleFactor=canvas.scaleFactor;state.ReferencePixels=canvas.referencePixelsPerUnit;
            state.SortingOrder=canvas.sortingOrder;state.SortingLayer=canvas.sortingLayerID;state.TargetDisplay=canvas.targetDisplay;
            state.OverrideSorting=canvas.overrideSorting;state.PixelPerfect=canvas.pixelPerfect;state.OverridePixelPerfect=canvas.overridePixelPerfect;
#if !UGEVR_UNITY55
            state.ShaderChannels=canvas.additionalShaderChannels;
#endif
            state.Root=null;state.Width=0;state.Height=0;state.ParentScale=0;state.Pivot=default(Vector2);state.OriginalUiContext=null;
        }
        bool HasActiveWorldRenderer(Canvas canvas)
        {
            // Game callbacks can replace descendants between either eye and
            // restoration. Reuse storage only, never the previous query result.
            if(worldRenderers==null) worldRenderers=new List<Renderer>();
            try
            {
                canvas.GetComponentsInChildren(true,worldRenderers);
                if(worldRenderers.Count>RectLimit) throw new InvalidOperationException("Inactive canvas renderer query exceeds 8192 objects; use an explicit UI adapter.");
                foreach(Renderer renderer in worldRenderers)
                    if(renderer!=null && renderer.enabled && renderer.gameObject.activeInHierarchy) return true;
                return false;
            }
            finally {worldRenderers.Clear();}
        }
        static bool CanvasSettingsEqual(CanvasState state)
        {
            Canvas canvas=state.Canvas;
            return canvas.renderMode==state.Mode && canvas.worldCamera==state.WorldCamera && canvas.planeDistance==state.Distance &&
                canvas.overrideSorting==state.OverrideSorting && canvas.sortingLayerID==state.SortingLayer && canvas.sortingOrder==state.SortingOrder &&
                canvas.targetDisplay==state.TargetDisplay && canvas.pixelPerfect==state.PixelPerfect && canvas.overridePixelPerfect==state.OverridePixelPerfect &&
#if !UGEVR_UNITY55
                canvas.additionalShaderChannels==state.ShaderChannels &&
#endif
                canvas.scaleFactor==state.ScaleFactor && canvas.referencePixelsPerUnit==state.ReferencePixels;
        }
        public void RebuildRestoredGeometry()
        {
            if(!disposed || !applied) return;
            // Called after the surrounding CameraState restored the desktop camera.
            verificationPhase="after-camera-restore";
            RectTransform cameraRect=camera==null?null:camera.transform as RectTransform;
            if(cameraRect!=null)
            {
                foreach(RectState state in rects)
                {
                    if(state.Rect==null || state.Rect!=cameraRect) continue;
                    RestoreCameraRect(state,cameraRect);
                    break;
                }
            }
            CaptureLayoutPhase(6);
            long rebuildStart=wallTiming==null?0:OverlayWallTiming.Timestamp();
            try { Canvas.ForceUpdateCanvases(); }
            catch (Exception error) { Conflict("final desktop canvas rebuild: "+error.Message); }
            if(wallTiming!=null) wallTiming.DesktopRebuildTicks=OverlayWallTiming.Timestamp()-rebuildStart;
            if (UsesScreenPanel) VerifyRestoredCanvases();
            CaptureLayoutPhase(7);
            if(layerLease!=null)
            {
                try { layerLease.ValidateExclusive("after desktop restoration"); }
                catch (Exception error) { Conflict("isolated UI layer exclusivity after desktop restoration: "+error.Message); }
            }
            long verifyStart=wallTiming==null?0:OverlayWallTiming.Timestamp();
            foreach(RectState state in rects)
            {
                if(state.Rect==null) continue;
                try { VerifyRect(state,state.Rect); }
                catch(Exception error) { Conflict("verify final desktop rectangle "+state.DiagnosticName()+": "+error.Message); }
            }
            if(wallTiming!=null) wallTiming.RectVerifyTicks=OverlayWallTiming.Timestamp()-verifyStart;
            if(panelClip!=null){panelClip.ObserveDesktop();ReportPanelClipConflicts();}
            if(opacityLease!=null)
            {
                try { opacityLease.VerifyRestored(); }
                catch (Exception error) { Conflict("final captured HUD opacity: "+error.Message); }
            }
        }
        static string Quote(string value)
        {
            if (value==null) return "null";
            var text=new StringBuilder();
            AppendQuoted(text,value);
            return text.ToString();
        }
        static void AppendQuoted(StringBuilder text,string value)
        {
            if(value==null) {text.Append("null");return;}
            text.Append('"');
            for(int i=0;i<value.Length && i<256;i++)
            {
                char c=value[i];
                if (c=='"' || c=='\\') text.Append('\\').Append(c);
                else if (c<32) text.Append("\\u").Append(((int)c).ToString("x4"));
                else text.Append(c);
            }
            text.Append('"');
        }
        static string BoundedName(string value) {return value==null?"<unnamed>":value.Substring(0,Math.Min(64,value.Length));}
        static string Number(float value) { return Single.IsNaN(value) || Single.IsInfinity(value)?"null":value.ToString("R",CultureInfo.InvariantCulture); }
        static readonly string[] ScalerFields={"enabled","uiScaleMode","referenceResolution","screenMatchMode","matchWidthOrHeight","scaleFactor","referencePixelsPerUnit","dynamicPixelsPerUnit"};
        static readonly string[] RaycasterFields={"enabled","ignoreReversedGraphics","blockingObjects","blockingMask","eventCamera"};
        sealed class CachedUiProperties
        {
            static readonly Action<object,StringBuilder> WriteNull=delegate(object unused,StringBuilder sb) {sb.Append("null");};
            static readonly MethodInfo BoolBinder=typeof(CachedUiProperties).GetMethod("BindBool",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo FloatBinder=typeof(CachedUiProperties).GetMethod("BindFloat",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo IntBinder=typeof(CachedUiProperties).GetMethod("BindInt",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo StringBinder=typeof(CachedUiProperties).GetMethod("BindString",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo UnityObjectBinder=typeof(CachedUiProperties).GetMethod("BindUnityObject",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo EnumBinder=typeof(CachedUiProperties).GetMethod("BindEnum",BindingFlags.Static|BindingFlags.NonPublic);
            static readonly MethodInfo Vector2Binder=typeof(CachedUiProperties).GetMethod("BindVector2",BindingFlags.Static|BindingFlags.NonPublic);

            public readonly Type Type;
            public readonly string FullName;
            public readonly string[] Prefixes;
            public readonly Action<object,StringBuilder>[] Writers;
            public CachedUiProperties(Type type,string fullName,string[] names)
            {
                Type=type;
                FullName=fullName;
                Prefixes=new string[names.Length];
                Writers=new Action<object,StringBuilder>[names.Length];
                for(int i=0;i<names.Length;++i)
                {
                    Prefixes[i]=",\""+names[i]+"\":";
                    try
                    {
                        PropertyInfo property=type.GetProperty(names[i],BindingFlags.Public|BindingFlags.Instance);
                        Writers[i]=BindWriter(property);
                    }
                    catch { Writers[i]=WriteNull; }
                }
            }

            static Action<object,StringBuilder> BindWriter(PropertyInfo property)
            {
                if(property==null) return WriteNull;
                MethodInfo getter=property.GetGetMethod(false);
                if(getter!=null && !getter.IsStatic && getter.GetParameters().Length==0 && !getter.DeclaringType.IsValueType)
                {
                    try
                    {
                        Type ret=getter.ReturnType;
                        if(ret==typeof(bool))
                            return (Action<object,StringBuilder>)BoolBinder.MakeGenericMethod(getter.DeclaringType).Invoke(null,new object[]{getter});
                        if(ret==typeof(float))
                            return (Action<object,StringBuilder>)FloatBinder.MakeGenericMethod(getter.DeclaringType).Invoke(null,new object[]{getter});
                        if(ret==typeof(int))
                            return (Action<object,StringBuilder>)IntBinder.MakeGenericMethod(getter.DeclaringType).Invoke(null,new object[]{getter});
                        if(ret==typeof(string))
                            return (Action<object,StringBuilder>)StringBinder.MakeGenericMethod(getter.DeclaringType).Invoke(null,new object[]{getter});
                        if(typeof(UnityEngine.Object).IsAssignableFrom(ret))
                            return (Action<object,StringBuilder>)UnityObjectBinder.MakeGenericMethod(getter.DeclaringType,ret).Invoke(null,new object[]{getter});
                        if(ret.IsEnum)
                            return (Action<object,StringBuilder>)EnumBinder.MakeGenericMethod(getter.DeclaringType,ret).Invoke(null,new object[]{getter});
                        if(ret==typeof(Vector2))
                            return (Action<object,StringBuilder>)Vector2Binder.MakeGenericMethod(getter.DeclaringType).Invoke(null,new object[]{getter});
                    }
                    catch { /* Fall back to PropertyInfo.GetValue below. */ }
                }
                return delegate(object component,StringBuilder sb)
                {
                    object value=property.GetValue(component,null);
                    var engineObject=value as UnityEngine.Object;
                    AppendQuoted(sb,value==null?null:engineObject!=null?engineObject.name:Convert.ToString(value,CultureInfo.InvariantCulture));
                };
            }

            static Action<object,StringBuilder> BindBool<TInstance>(MethodInfo getter)
            {
                var typed=(Func<TInstance,bool>)Delegate.CreateDelegate(typeof(Func<TInstance,bool>),getter);
                return delegate(object c,StringBuilder sb) { sb.Append(typed((TInstance)c)?"\"True\"":"\"False\""); };
            }
            static void AppendInt(StringBuilder sb,int value)
            {
                if(value==0) { sb.Append('0'); return; }
                uint mag;
                if(value<0) { sb.Append('-'); mag=(uint)(-(long)value); }
                else mag=(uint)value;
                int start=sb.Length;
                while(mag!=0)
                {
                    uint q=mag/10;
                    sb.Append((char)('0'+(mag-q*10)));
                    mag=q;
                }
                for(int lo=start,hi=sb.Length-1;lo<hi;++lo,--hi)
                {
                    char tmp=sb[lo];
                    sb[lo]=sb[hi];
                    sb[hi]=tmp;
                }
            }
            static Action<object,StringBuilder> BindFloat<TInstance>(MethodInfo getter)
            {
                var typed=(Func<TInstance,float>)Delegate.CreateDelegate(typeof(Func<TInstance,float>),getter);
                return delegate(object c,StringBuilder sb)
                {
                    float v=typed((TInstance)c);
                    if(v>=-999999f && v<=999999f)
                    {
                        int iv=(int)v;
                        if(v==iv && (iv!=0 || 1f/v>0f))
                        {
                            sb.Append('"');
                            AppendInt(sb,iv);
                            sb.Append('"');
                            return;
                        }
                        if(v==0.5f) { sb.Append("\"0.5\""); return; }
                    }
                    AppendQuoted(sb,v.ToString(CultureInfo.InvariantCulture));
                };
            }
            static Action<object,StringBuilder> BindInt<TInstance>(MethodInfo getter)
            {
                var typed=(Func<TInstance,int>)Delegate.CreateDelegate(typeof(Func<TInstance,int>),getter);
                return delegate(object c,StringBuilder sb) { sb.Append('"'); AppendInt(sb,typed((TInstance)c)); sb.Append('"'); };
            }
            static Action<object,StringBuilder> BindString<TInstance>(MethodInfo getter)
            {
                var typed=(Func<TInstance,string>)Delegate.CreateDelegate(typeof(Func<TInstance,string>),getter);
                return delegate(object c,StringBuilder sb) { AppendQuoted(sb,typed((TInstance)c)); };
            }
            static Action<object,StringBuilder> BindUnityObject<TInstance,TResult>(MethodInfo getter) where TResult : UnityEngine.Object
            {
                var typed=(Func<TInstance,TResult>)Delegate.CreateDelegate(typeof(Func<TInstance,TResult>),getter);
                return delegate(object c,StringBuilder sb)
                {
                    TResult obj=typed((TInstance)c);
                    AppendQuoted(sb,obj==null?null:obj.name);
                };
            }
            static Action<object,StringBuilder> BindEnum<TInstance,TEnum>(MethodInfo getter) where TEnum : struct
            {
                var typed=(Func<TInstance,TEnum>)Delegate.CreateDelegate(typeof(Func<TInstance,TEnum>),getter);
                var table=new Dictionary<TEnum,string>();
                foreach(TEnum val in Enum.GetValues(typeof(TEnum)))
                {
                    if(!table.ContainsKey(val))
                        table.Add(val,Quote(Convert.ToString(val,CultureInfo.InvariantCulture)));
                }
                return delegate(object c,StringBuilder sb)
                {
                    TEnum val=typed((TInstance)c);
                    string formatted;
                    if(table.TryGetValue(val,out formatted)) sb.Append(formatted);
                    else AppendQuoted(sb,Convert.ToString(val,CultureInfo.InvariantCulture));
                };
            }
            static Action<object,StringBuilder> BindVector2<TInstance>(MethodInfo getter)
            {
                var typed=(Func<TInstance,Vector2>)Delegate.CreateDelegate(typeof(Func<TInstance,Vector2>),getter);
                return delegate(object c,StringBuilder sb) { AppendQuoted(sb,typed((TInstance)c).ToString()); };
            }
        }
        static volatile CachedUiProperties cachedScalerProperties;
        static volatile CachedUiProperties cachedRaycasterProperties;
        static CachedUiProperties ResolveUiProperties(Type componentType,bool isScaler)
        {
            CachedUiProperties cached=isScaler?cachedScalerProperties:cachedRaycasterProperties;
            if(cached!=null && cached.Type==componentType) return cached;
            string fullName=isScaler?"UnityEngine.UI.CanvasScaler":"UnityEngine.UI.GraphicRaycaster";
            var created=new CachedUiProperties(componentType,fullName,isScaler?ScalerFields:RaycasterFields);
            if(isScaler) cachedScalerProperties=created;
            else cachedRaycasterProperties=created;
            return created;
        }
        static bool EqualsBuilder(StringBuilder sb,string value)
        {
            if(value==null || sb.Length!=value.Length) return false;
            for(int i=0;i<value.Length;++i) if(sb[i]!=value[i]) return false;
            return true;
        }
        StringBuilder contextBuffer;
        List<Component> contextComponents;
        string UiContext(Canvas canvas,string previous=null)
        {
            // Reuse scratch space within this pair, never observations. Detach
            // while calling engine getters so nested reads cannot overwrite it.
            var components=contextComponents??new List<Component>();
            contextComponents=null;
            StringBuilder text=null;
            try
            {
                canvas.GetComponents(components);
                int limit=Math.Min(components.Count,64);
                CachedUiProperties scalerCache=cachedScalerProperties;
                CachedUiProperties raycasterCache=cachedRaycasterProperties;
                for(int c=0;c<limit;++c)
                {
                    Component component=components[c];
                    if(component==null) continue;
                    Type componentType=component.GetType();
                    CachedUiProperties resolved;
                    if(scalerCache!=null && scalerCache.Type==componentType) resolved=scalerCache;
                    else if(raycasterCache!=null && raycasterCache.Type==componentType) resolved=raycasterCache;
                    else
                    {
                        string type=componentType.FullName;
                        if(type=="UnityEngine.UI.CanvasScaler") resolved=scalerCache=ResolveUiProperties(componentType,true);
                        else if(type=="UnityEngine.UI.GraphicRaycaster") resolved=raycasterCache=ResolveUiProperties(componentType,false);
                        else continue;
                    }
                    if(text==null)
                    {
                        text=contextBuffer??new StringBuilder(512);
                        contextBuffer=null;
                        text.Length=0;
                        text.Append('[');
                    }
                    else text.Append(',');
                    text.Append("{\"type\":\"").Append(resolved.FullName).Append('"');
                    string[] prefixes=resolved.Prefixes;
                    Action<object,StringBuilder>[] writers=resolved.Writers;
                    for(int i=0;i<writers.Length;++i)
                    {
                        text.Append(prefixes[i]);
                        try { writers[i](component,text); }
                        catch { text.Append("null"); }
                    }
                    text.Append('}');
                }
                if(text==null) return "[]";
                text.Append(']');
                string result=EqualsBuilder(text,previous)?previous:text.ToString();
                if(text.Capacity<=4096) contextBuffer=text;
                return result;
            }
            finally
            {
                components.Clear();
                if(components.Capacity<=256) contextComponents=components;
            }
        }
        static bool Exact(Vector2 a,Vector2 b) {return a.x==b.x && a.y==b.y;}
        static bool Exact(Vector3 a,Vector3 b) {return a.x==b.x && a.y==b.y && a.z==b.z;}
        static bool ExactUnit(Quaternion a,Quaternion b)
        {
            return a.x==b.x && a.y==b.y && a.z==b.z && a.w==b.w &&
                Math.Abs((double)a.x*a.x+(double)a.y*a.y+(double)a.z*a.z+(double)a.w*a.w-1)<=UnitTolerance;
        }
        // Unity's anchoredPosition3D getter reads anchored XY and local Z.
        // Share that local read within this observation only. Layout callbacks
        // can move the rectangle between snapshot, restoration and verification.
        static Vector3 ReadPositions(RectTransform rect,out Vector3 local)
        {
            Vector2 xy=rect.anchoredPosition;
            local=rect.localPosition;
            return new Vector3(xy.x,xy.y,local.z);
        }
        static bool MatchesSnapshot(RectState s,RectTransform r)
        {
            Vector3 local;
            return Exact(s.AnchorMin,r.anchorMin) && Exact(s.AnchorMax,r.anchorMax) &&
                Exact(s.Pivot,r.pivot) && Exact(s.Size,r.sizeDelta) &&
                Exact(s.AnchoredPosition,ReadPositions(r,out local)) && Exact(s.LocalPosition,local) &&
                Exact(s.LocalScale,r.localScale) && ExactUnit(s.LocalRotation,r.localRotation);
        }
        // A portal's layout conversion can quantize an anchored coordinate
        // even on the canonical write. Require corroborating local coordinates
        // and exactly the same readback after the desktop rebuild. Never grant
        // a tolerance to a change first observed during that rebuild.
        const double AnchorRoundoffLimit = .0001;
        static bool SameLayoutAxis(float anchor,float observed,float local,float actual)
        {
            double delta=(double)observed-anchor;
            // Subtracting a large anchor reference can lose many ULPs near
            // zero. Bound the absolute error in UI units instead. Local
            // position still has its independent four-ULP requirement.
            return Math.Abs(delta)<=AnchorRoundoffLimit &&
                (actual==local || ((double)actual-local==delta && Math.Abs(delta)<=4*Math.Max(Ulp(local),Ulp(actual))));
        }
        bool RoundedAnchor(RectState state,Vector3 observed,Vector3 local,bool immediate)
        {
            if(!portalPanel || state==guardedCameraRect || state==guardedParentRect ||
                state.Rect==camera.transform || observed.z!=state.AnchoredPosition.z ||
                !SameLayoutAxis(state.AnchoredPosition.x,observed.x,state.LocalPosition.x,local.x) ||
                !SameLayoutAxis(state.AnchoredPosition.y,observed.y,state.LocalPosition.y,local.y))
                return false;
            if(!immediate)
                return roundedAnchors!=null && roundedAnchors.TryGetValue(state,out var saved) && Exact(saved,observed);
            if(roundedAnchors==null) roundedAnchors=new Dictionary<RectState,Vector3>();
            roundedAnchors.Add(state,observed);
            return true;
        }
        // Two verification passes over thousands of rectangles. Allocate the
        // diagnostic arrays and compute ULP bounds only when components differ.
        void VerifyRect(RectState state,RectTransform rect,bool immediate=false)
        {
            Verify(state,"anchorMin",state.AnchorMin,rect.anchorMin);
            Verify(state,"anchorMax",state.AnchorMax,rect.anchorMax);
            Verify(state,"pivot",state.Pivot,rect.pivot);
            Verify(state,"sizeDelta",state.Size,rect.sizeDelta);
            Vector3 local;
            var anchored=ReadPositions(rect,out local);
            if(!Exact(anchored,state.AnchoredPosition))
                Verify(state,"anchoredPosition3D",Values(state.AnchoredPosition),Values(anchored),
                    absoluteTolerance:RoundedAnchor(state,anchored,local,immediate)?AnchorRoundoffLimit:0);
            Verify(state,"localPosition",state.LocalPosition,local,4);
            Verify(state,"localScale",state.LocalScale,rect.localScale);
            Quaternion a=state.LocalRotation,b=rect.localRotation;
            if(ExactUnit(a,b)) return;
            VerifyRotation(state,Values(a),Values(b));
        }
        const double UnitTolerance=.000002;
        void Verify(RectState state,string field,Vector2 a,Vector2 b)
        {
            if(!Exact(a,b)) Verify(state,field,Values(a),Values(b));
        }
        void Verify(RectState state,string field,Vector3 a,Vector3 b,int ulps=0)
        {
            if(!Exact(a,b)) Verify(state,field,Values(a),Values(b),ulps);
        }
        static float[] Values(Vector2 value) { return new[]{value.x,value.y}; }
        static float[] Values(Vector3 value) { return new[]{value.x,value.y,value.z}; }
        static float[] Values(Quaternion value) { return new[]{value.x,value.y,value.z,value.w}; }
        static string Numbers(float[] values)
        {
            var text=new StringBuilder("[");
            for (int i=0;i<values.Length;++i) {if (i>0) text.Append(',');text.Append(Number(values[i]));}
            return text.Append(']').ToString();
        }
        static double Ulp(float value)
        {
            int bits=BitConverter.ToInt32(BitConverter.GetBytes(Math.Abs(value)),0);
            int exponent=(bits>>23)&255;
            return exponent==0?Math.Pow(2,-149):Math.Pow(2,exponent-127-23);
        }
        void Verify(RectState state,string field,float[] expected,float[] observed,int ulps=0,double absoluteTolerance=0)
        {
            bool mismatch=false,finite=true,accepted=true;double maximum=0,tolerance=0;
            for (int i=0;i<expected.Length;++i)
            {
                mismatch|=expected[i]!=observed[i];
                finite&=!Single.IsNaN(expected[i]) && !Single.IsInfinity(expected[i]) && !Single.IsNaN(observed[i]) && !Single.IsInfinity(observed[i]);
                double componentDelta=Math.Abs((double)expected[i]-observed[i]);
                double componentTolerance=ulps>0?ulps*Math.Max(Ulp(expected[i]),Ulp(observed[i])):absoluteTolerance;
                maximum=Math.Max(maximum,componentDelta);tolerance=Math.Max(tolerance,componentTolerance);
                accepted&=componentDelta<=componentTolerance;
            }
            if (!mismatch) return;
            NoteLayoutContext(state.Id);
            string delta=finite?maximum.ToString("R",CultureInfo.InvariantCulture):"null";
            string name=state.DiagnosticName();
            if(name.Length>64) name=name.Substring(0,64);
            accepted&=finite;
            if (accepted) ++DerivedPositionRoundoff;
            else Conflict("Rect "+name+" id="+state.Id+" "+field+" expected="+Numbers(expected)+" observed="+Numbers(observed)+" maxDelta="+delta);
            if (rectMismatches==null) rectMismatches=new List<string>();
            if (rectMismatches.Count<64) rectMismatches.Add("{\"name\":"+Quote(name)+",\"instanceId\":"+state.Id+",\"field\":"+Quote(field)+
                ",\"verificationPhase\":"+Quote(verificationPhase)+",\"expected\":"+Numbers(expected)+",\"observed\":"+Numbers(observed)+",\"finite\":"+(finite?"true":"false")+
                ",\"maxAbsoluteDelta\":"+delta+",\"acceptedTolerance\":"+tolerance.ToString("R",CultureInfo.InvariantCulture)+",\"acceptedDerivedRoundoff\":"+(accepted?"true":"false")+"}");
        }
        void VerifyRotation(RectState state,float[] expected,float[] observed)
        {
            double expectedNorm=0,observedNorm=0,dot=0;bool finite=true,changed=false;
            for (int i=0;i<4;++i)
            {
                finite&=!Single.IsNaN(expected[i]) && !Single.IsInfinity(expected[i]) && !Single.IsNaN(observed[i]) && !Single.IsInfinity(observed[i]);
                expectedNorm+=(double)expected[i]*expected[i];observedNorm+=(double)observed[i]*observed[i];dot+=(double)expected[i]*observed[i];
                changed|=expected[i]!=observed[i];
            }
            bool unit=finite && Math.Abs(expectedNorm-1)<=UnitTolerance && Math.Abs(observedNorm-1)<=UnitTolerance;
            if (!changed && unit) return;
            NoteLayoutContext(state.Id);
            bool signAligned=dot<0,accepted=unit;double maximum=0,tolerance=0;
            for (int i=0;i<4;++i)
            {
                float aligned=signAligned?-observed[i]:observed[i];
                double componentDelta=Math.Abs((double)expected[i]-aligned);
                double componentTolerance=unit?4*Math.Max(Ulp(expected[i]),Ulp(aligned)):0;
                maximum=Math.Max(maximum,componentDelta);tolerance=Math.Max(tolerance,componentTolerance);
                accepted&=componentDelta<=componentTolerance;
            }
            string name=state.DiagnosticName();
            if(name.Length>64) name=name.Substring(0,64);
            string delta=finite?maximum.ToString("R",CultureInfo.InvariantCulture):"null";
            if (accepted) ++RotationRoundoff;
            else Conflict("Rect "+name+" id="+state.Id+" localRotation expected="+Numbers(expected)+" observed="+Numbers(observed)+" unit="+unit+" maxDelta="+delta);
            if (rectMismatches==null) rectMismatches=new List<string>();
            if (rectMismatches.Count<64) rectMismatches.Add("{\"name\":"+Quote(name)+",\"instanceId\":"+state.Id+",\"field\":\"localRotation\",\"expected\":"+Numbers(expected)+
                ",\"verificationPhase\":"+Quote(verificationPhase)+",\"observed\":"+Numbers(observed)+",\"finite\":"+(finite?"true":"false")+",\"unitQuaternion\":"+(unit?"true":"false")+
                ",\"expectedNormSquared\":"+(finite?expectedNorm.ToString("R",CultureInfo.InvariantCulture):"null")+
                ",\"observedNormSquared\":"+(finite?observedNorm.ToString("R",CultureInfo.InvariantCulture):"null")+
                ",\"unitNormSquaredTolerance\":0.000002,\"hemisphereAligned\":"+(signAligned?"true":"false")+",\"maxAbsoluteDelta\":"+delta+
                ",\"acceptedTolerance\":"+tolerance.ToString("R",CultureInfo.InvariantCulture)+",\"acceptedRotationRoundoff\":"+(accepted?"true":"false")+"}");
        }
        static string Vector(Vector3 v) { return "["+Number(v.x)+","+Number(v.y)+","+Number(v.z)+"]"; }
        // Freeze Unity values at each observation. Avoid formatting every float
        // on frames that never request a report, and never reread restored roots.
        internal struct CanvasSample
        {
            public bool Present,HasRoot;
            public RenderMode Mode;
            public string CameraName,Context;
            public float Distance,Scale;
            public Rect Pixel,Bounds;
            public Vector3 Position,LocalScale,WorldScale;
            public Quaternion Rotation;
            public Vector2 Size;

            public bool Same(CanvasSample other)
            {
                if(Present!=other.Present || HasRoot!=other.HasRoot || Mode!=other.Mode ||
                    CameraName!=other.CameraName || Context!=other.Context ||
                    Distance!=other.Distance || Scale!=other.Scale ||
                    Pixel.x!=other.Pixel.x || Pixel.y!=other.Pixel.y ||
                    Pixel.width!=other.Pixel.width || Pixel.height!=other.Pixel.height) return false;
                return !HasRoot || (Exact(Position,other.Position) && Exact(LocalScale,other.LocalScale) &&
                    Exact(WorldScale,other.WorldScale) && Exact(Size,other.Size) &&
                    Rotation.x==other.Rotation.x && Rotation.y==other.Rotation.y &&
                    Rotation.z==other.Rotation.z && Rotation.w==other.Rotation.w &&
                    Bounds.width==other.Bounds.width && Bounds.height==other.Bounds.height);
            }
        }
        static bool SameSamples(CanvasSample[] a,CanvasSample[] b)
        {
            if(a==null || b==null || a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;++i) if(!a[i].Same(b[i])) return false;
            return true;
        }
        CanvasSample[] SampleCanvases(int slot)
        {
            int count=canvases.Count;
            var samples=sampleBuffer==null?new CanvasSample[count]:sampleBuffer.RentSamples(slot,count);
            for(int i=0;i<count;++i)
            {
                Canvas canvas=canvases[i].Canvas;
                if(canvas==null) { samples[i]=default(CanvasSample); continue; }
                RectTransform root=canvas.transform as RectTransform;
                Camera world=canvas.worldCamera;
                var sample=new CanvasSample {Present=true,Mode=canvas.renderMode,CameraName=world==null?null:world.name,
                    Distance=canvas.planeDistance,Scale=canvas.scaleFactor,Context=UiContext(canvas,canvases[i].OriginalUiContext),Pixel=canvas.pixelRect};
                if(root!=null)
                {
                    sample.HasRoot=true;
                    sample.Position=root.position;
                    sample.Rotation=root.rotation;
                    sample.LocalScale=root.localScale;
                    sample.WorldScale=root.lossyScale;
                    sample.Size=root.sizeDelta;
                    sample.Bounds=root.rect;
                }
                samples[i]=sample;
            }
            return samples;
        }
        string AppliedCanvasJson(CanvasSample[] samples)
        {
            if(samples==null) return "null";
            var text=new StringBuilder("[");
            for(int i=0;i<samples.Length;++i)
            {
                if(i>0) text.Append(',');
                var sample=samples[i];
                if(!sample.Present) {text.Append("null");continue;}
                text.Append("{\"name\":").Append(Quote(canvases[i].Name)).Append(",\"mode\":").Append(Quote(sample.Mode.ToString()))
                    .Append(",\"worldCamera\":").Append(sample.CameraName==null?"null":Quote(sample.CameraName))
                    .Append(",\"planeDistance\":").Append(Number(sample.Distance)).Append(",\"scaleFactor\":").Append(Number(sample.Scale))
                    .Append(",\"engineUiContext\":").Append(sample.Context)
                    .Append(",\"pixelRect\":[").Append(Number(sample.Pixel.x)).Append(',').Append(Number(sample.Pixel.y)).Append(',')
                    .Append(Number(sample.Pixel.width)).Append(',').Append(Number(sample.Pixel.height)).Append(']');
                if (sample.HasRoot) text.Append(",\"rootPosition\":").Append(Vector(sample.Position)).Append(",\"rootRotation\":[")
                    .Append(Number(sample.Rotation.x)).Append(',').Append(Number(sample.Rotation.y)).Append(',').Append(Number(sample.Rotation.z)).Append(',').Append(Number(sample.Rotation.w))
                    .Append("],\"rootLocalScale\":").Append(Vector(sample.LocalScale)).Append(",\"rootWorldScale\":").Append(Vector(sample.WorldScale))
                    .Append(",\"rootSize\":[").Append(Number(sample.Size.x)).Append(',').Append(Number(sample.Size.y)).Append(']')
                    .Append(",\"rootRectSize\":[").Append(Number(sample.Bounds.width)).Append(',').Append(Number(sample.Bounds.height)).Append(']');
                text.Append('}');
            }
            return text.Append(']').ToString();
        }
        public string DiagnosticJson()
        {
            var text=new StringBuilder("{\"adapter\":\"experimental-overlay-common-panel\",\"panelWidthMeters\":").Append(panelWidthMeters.ToString("R",CultureInfo.InvariantCulture))
                .Append(",\"planeDistance\":").Append(PlaneDistance.ToString("R",CultureInfo.InvariantCulture))
                .Append(",\"commonHeadPosition\":").Append(Vector(new Vector3((float)commonHead.Position.X,(float)commonHead.Position.Y,(float)commonHead.Position.Z)))
                .Append(",\"layout\":\"original desktop logical dimensions and aspect\"")
                .Append(",\"afterImageEffects\":").Append(uiCamera==null?"false":"true")
                .Append(",\"depthSlice\":").Append(DepthSlice?"true":"false")
                .Append(",\"matchingCanvasSettings\":").Append(matchingCanvasSettings)
                .Append(",\"isolatedLayer\":").Append(layerLease==null?-1:layerLease.Layer)
                .Append(",\"isolatedObjectCount\":").Append(layerLease==null?0:layerLease.ObjectCount)
                .Append(",\"protectedInactiveCanvasCount\":").Append(inactiveCanvases==null?0:inactiveCanvases.Count)
                .Append(",\"inactiveCanvasValidationPasses\":").Append(InactiveCanvasValidationPasses)
                .Append(",\"originalMask\":").Append(OriginalMask).Append(",\"appliedMask\":").Append(AppliedMask)
                .Append(",\"overlayLayerMask\":").Append(OverlayLayerMask).Append(",\"excludedOverlayLayers\":").Append(OverlayLayerMask & ~AppliedMask)
                .Append(",\"includeOverlayLayers\":").Append(includeLayers?"true":"false").Append(",\"selectedCount\":").Append(canvases.Count)
                .Append(",\"screenUiCameraCount\":").Append(screenCameraCount)
                .Append(",\"rectCount\":").Append(rects.Count).Append(",\"destroyedObjects\":").Append(DestroyedObjects)
                .Append(",\"restorationConflicts\":").Append(RestorationConflicts).Append(",\"derivedPositionRoundoff\":").Append(DerivedPositionRoundoff)
                .Append(",\"selectedCameraRectRestorations\":").Append(SelectedCameraRectRestorations)
                .Append(",\"rotationRoundoff\":").Append(RotationRoundoff).Append(",\"unexpectedGeometryChanges\":").Append(UnexpectedGeometryChanges).Append(",\"geometryChangeNotes\":[");
            if(geometryChanges!=null)
                for(int i=0;i<geometryChanges.Count;++i) {if(i>0)text.Append(',');text.Append(Quote(geometryChanges[i]));}
            text.Append("],\"errors\":[");
            if(errors!=null)
                for (int i=0;i<errors.Count;++i) { if (i>0) text.Append(','); text.Append(Quote(errors[i])); }
            text.Append("],\"rectMismatches\":[").Append(rectMismatches==null?"":String.Join(",",rectMismatches.ToArray())).Append("],\"selectedRoots\":[");
            for (int i=0;i<canvases.Count;++i)
            {
                if (i>0) text.Append(','); var state=canvases[i];
                text.Append("{\"name\":").Append(Quote(state.Name)).Append(",\"instanceId\":").Append(state.Id)
                    .Append(",\"originalMode\":").Append(Quote(state.Mode.ToString())).Append(",\"originalPlaneDistance\":").Append(Number(state.Distance))
                    .Append(",\"sortingOrder\":").Append(state.SortingOrder).Append(",\"originalEngineUiContext\":").Append(state.OriginalUiContext)
                    .Append(",\"restoredEngineUiContext\":").Append(state.Canvas==null?"null":UiContext(state.Canvas)).Append('}');
            }
            text.Append("],\"wallTiming\":").Append(wallTiming==null?"null":wallTiming.DiagnosticJson());
            text.Append(",\"nativeUiState\":").Append(nativeUiState==null?"null":nativeUiState.DiagnosticJson());
            if(panelClip!=null)text.Append(",\"panelClipping\":").Append(panelClip.DiagnosticJson());
            else if(panelClippingRequested&&canvases.Count==0)text.Append(",\"panelClipping\":{\"mode\":\"canonical-ugui-default-root-v1\",\"status\":\"not_applicable_no_selected_roots\",\"admitted\":false,\"selectedRootCount\":0,\"clipSpecificQueriesPerformed\":false,\"clipSettersPerformed\":false,\"uiCoverageClaimed\":false}");
            text.Append(",\"currentCameraRestoration\":").Append(currentCameraRestoration==null?"null":currentCameraRestoration.DiagnosticJson());
            text.Append(",\"desktopLayoutFlush\":").Append(desktopLayoutFlush==null?"null":desktopLayoutFlush.DiagnosticJson());
            text.Append(",\"layoutInputDiagnostic\":");
            if(layoutInputs==null) text.Append("null");
            else
            {
                text.Append("{\"summary\":").Append(layoutInputs.Summary()).Append(",\"selection\":").Append(layoutInputs.Selection())
                    .Append(",\"selectedContexts\":").Append(layoutInputs.SelectedContexts()).Append(",\"error\":").Append(Quote(layoutDiagnosticError)).Append(",\"mismatchContexts\":[");
                if(layoutContextIds!=null)
                    for(int i=0;i<layoutContextIds.Count;++i) {if(i>0) text.Append(',');text.Append(layoutInputs.Context(layoutContextIds[i]));}
                text.Append("]}");
            }
            text.Append(",\"protectedInactiveCanvases\":[");
            if(inactiveCanvases!=null)
                for(int i=0;i<inactiveCanvases.Count;++i)
            {
                if(i>0) text.Append(',');var state=inactiveCanvases[i];var canvas=state.Canvas;
                text.Append("{\"name\":").Append(Quote(state.Name)).Append(",\"instanceId\":").Append(state.Id)
                    .Append(",\"originalMode\":").Append(Quote(state.Mode.ToString())).Append(",\"activityPolicy\":\"must remain inactive; never toggled\"")
                    .Append(",\"destroyed\":").Append(canvas==null?"true":"false")
                    .Append(",\"activeAfterRestore\":").Append(canvas!=null && canvas.isActiveAndEnabled?"true":"false")
                    .Append(",\"settingsRetained\":").Append(canvas==null?"null":CanvasSettingsEqual(state)?"true":"false").Append('}');
            }
            return text.Append("],\"appliedEyes\":[").Append(AppliedCanvasJson(appliedEye0)).Append(',').Append(AppliedCanvasJson(appliedEye1))
                .Append("],\"afterRenderEyes\":[").Append(AppliedCanvasJson(afterRenderEye0)).Append(',').Append(AppliedCanvasJson(afterRenderEye1)).Append("]}").ToString();
        }
    }
}
