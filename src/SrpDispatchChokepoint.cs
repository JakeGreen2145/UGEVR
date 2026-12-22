using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ugevr
{
    public enum RenderPipelineKind
    {
        BuiltIn = 0,
        Universal = 1,
        HighDefinition = 2,
        CustomSrp = 3
    }

    public enum SrpRenderStage
    {
        FrameBegin = 0,
        CameraBegin = 1,
        CameraEnd = 2,
        FrameEnd = 3
    }

    public readonly struct SrpDispatchEvent
    {
        public RenderPipelineKind PipelineKind { get; }
        public SrpRenderStage Stage { get; }
        public object Camera { get; }
        public int CameraCount { get; }
        public object PipelineAsset { get; }
        public long Sequence { get; }
        public int Depth { get; }

        public SrpDispatchEvent(
            RenderPipelineKind pipelineKind,
            SrpRenderStage stage,
            object camera,
            int cameraCount,
            object pipelineAsset,
            long sequence,
            int depth)
        {
            PipelineKind = pipelineKind;
            Stage = stage;
            Camera = camera;
            CameraCount = cameraCount;
            PipelineAsset = pipelineAsset;
            Sequence = sequence;
            Depth = depth;
        }
    }

    public sealed class SrpPipelineDescriptor
    {
        public RenderPipelineKind Kind { get; }
        public string AssetTypeName { get; }
        public string AssemblyName { get; }
        public bool UsesScriptableRenderContext { get; }
        public bool HasCameraCallbacks { get; }
        public bool HasContextCallbacks { get; }
        public bool HasFrameCallbacks { get; }
        public bool HasPipelineTypeChangedEvent { get; }

        public SrpPipelineDescriptor(
            RenderPipelineKind kind,
            string assetTypeName,
            string assemblyName,
            bool usesScriptableRenderContext,
            bool hasCameraCallbacks,
            bool hasContextCallbacks,
            bool hasFrameCallbacks,
            bool hasPipelineTypeChangedEvent = false)
        {
            Kind = kind;
            AssetTypeName = assetTypeName;
            AssemblyName = assemblyName;
            UsesScriptableRenderContext = usesScriptableRenderContext;
            HasCameraCallbacks = hasCameraCallbacks;
            HasContextCallbacks = hasContextCallbacks;
            HasFrameCallbacks = hasFrameCallbacks;
            HasPipelineTypeChangedEvent = hasPipelineTypeChangedEvent;
        }
    }

    public sealed class SrpBindingTargets
    {
        public Type GraphicsSettingsType { get; set; }
        public Type RenderPipelineManagerType { get; set; }
        public Type CameraType { get; set; }
    }

    // Classifies Unity render pipelines across Built-in, URP (all versions including LWRP),
    // HDRP (all versions), and arbitrary Custom SRPs (e.g., PineDraw, MoonSRP) without
    // pinning Unity version strings or studio-specific types.
    public static class SrpPipelineClassifier
    {
        public static RenderPipelineKind ClassifyAsset(object pipelineAsset)
        {
            if (pipelineAsset == null) return RenderPipelineKind.BuiltIn;
            var type = pipelineAsset.GetType();
            var asmName = type.Assembly != null ? type.Assembly.GetName().Name : null;
            return ClassifyTypeName(type.FullName, asmName);
        }

        public static RenderPipelineKind ClassifyTypeName(string fullTypeName, string assemblyName)
        {
            if (string.IsNullOrEmpty(fullTypeName))
                return RenderPipelineKind.BuiltIn;

            if (ContainsOrdinalIgnoreCase(fullTypeName, "UniversalRenderPipeline") ||
                ContainsOrdinalIgnoreCase(fullTypeName, "LightweightRenderPipeline") ||
                ContainsOrdinalIgnoreCase(fullTypeName, "UnityEngine.Rendering.Universal.") ||
                ContainsOrdinalIgnoreCase(fullTypeName, "UnityEngine.Rendering.LWRP.") ||
                ContainsOrdinalIgnoreCase(assemblyName, "Unity.RenderPipelines.Universal") ||
                ContainsOrdinalIgnoreCase(assemblyName, "Unity.RenderPipelines.Lightweight"))
            {
                return RenderPipelineKind.Universal;
            }

            if (ContainsOrdinalIgnoreCase(fullTypeName, "HDRenderPipeline") ||
                ContainsOrdinalIgnoreCase(fullTypeName, "UnityEngine.Rendering.HighDefinition.") ||
                ContainsOrdinalIgnoreCase(assemblyName, "Unity.RenderPipelines.HighDefinition"))
            {
                return RenderPipelineKind.HighDefinition;
            }

            return RenderPipelineKind.CustomSrp;
        }

        static bool ContainsOrdinalIgnoreCase(string haystack, string needle)
        {
            return !string.IsNullOrEmpty(haystack) &&
                   haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    // Unified, zero-allocation hot-path render dispatch choke point across Built-in,
    // URP, HDRP, and Custom SRPs (PineDraw, MoonSRP, etc.).
    // Binds runtime-discovered Unity events to closed generic delegates once at startup
    // so per-frame/per-eye callbacks never box ScriptableRenderContext or invoke reflection.
    public sealed class SrpDispatchChokepoint : IDisposable
    {
        static readonly MethodInfo BindSrpCameraMethod =
            typeof(SrpDispatchChokepoint).GetMethod("BindSrpCameraGeneric", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo BindSrpContextMethod =
            typeof(SrpDispatchChokepoint).GetMethod("BindSrpContextGeneric", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo BindSrpFrameMethod =
            typeof(SrpDispatchChokepoint).GetMethod("BindSrpFrameGeneric", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo BindBuiltInCameraMethod =
            typeof(SrpDispatchChokepoint).GetMethod("BindBuiltInCameraGeneric", BindingFlags.Instance | BindingFlags.NonPublic);

        readonly Func<object> getCurrentPipeline;
        readonly Action addSrpCameraBegin, removeSrpCameraBegin;
        readonly Action addSrpCameraEnd, removeSrpCameraEnd;
        readonly Action addSrpContextBegin, removeSrpContextBegin;
        readonly Action addSrpContextEnd, removeSrpContextEnd;
        readonly Action addSrpFrameBegin, removeSrpFrameBegin;
        readonly Action addSrpFrameEnd, removeSrpFrameEnd;
        readonly Action addBuiltInPreRender, removeBuiltInPreRender;
        readonly Action addBuiltInPostRender, removeBuiltInPostRender;
        readonly Action addPipelineTypeChanged, removePipelineTypeChanged;

        readonly bool hasSrpCameraHooks;
        readonly bool hasSrpContextHooks;
        readonly bool hasSrpFrameHooks;
        readonly bool hasBuiltInHooks;
        readonly bool hasPipelineTypeChangedHook;

        Action<SrpDispatchEvent> listener;
        Action<Exception> faultListener;

        object cachedAsset;
        bool hasCachedAsset;
        SrpPipelineDescriptor currentDescriptor;
        bool attached;
        bool attachedSrp;
        bool attachedBuiltIn;
        bool attachedPipelineTypeChanged;
        bool disposed;

        long sequence;
        int activeDepth;
        int maxObservedDepth;
        int faultCount;
        int pipelineChangeCount;
        bool sawCameraCallbackInCurrentFrame;
        bool lastFrameUsedFrameFallbackOnly;
        Exception lastException;

        public SrpPipelineDescriptor Descriptor
        {
            get
            {
                RefreshDescriptor();
                return currentDescriptor;
            }
        }

        // Returns the most recently refreshed pipeline descriptor without re-querying
        // GraphicsSettings.currentRenderPipeline. Use immediately after PollPipelineChange().
        public SrpPipelineDescriptor CachedDescriptor => currentDescriptor;

        public bool IsAttached => attached;
        public bool HasPipelineTypeChangedEvent => hasPipelineTypeChangedHook;
        public long EventCount => sequence;
        public int ActiveDepth => activeDepth;
        public int MaxObservedDepth => maxObservedDepth;
        public int FaultCount => faultCount;
        public int PipelineChangeCount => pipelineChangeCount;
        public bool LastFrameUsedFrameFallbackOnly => lastFrameUsedFrameFallbackOnly;
        public Exception LastException => lastException;

        public static SrpDispatchChokepoint CreateForUnity()
        {
            var cameraType = ResolveUnityType("UnityEngine.Camera");
            var graphicsSettingsType = ResolveUnityType("UnityEngine.Rendering.GraphicsSettings");
            var managerType = ResolveUnityType("UnityEngine.Rendering.RenderPipelineManager");
            return new SrpDispatchChokepoint(new SrpBindingTargets
            {
                GraphicsSettingsType = graphicsSettingsType,
                RenderPipelineManagerType = managerType,
                CameraType = cameraType
            });
        }

        public SrpDispatchChokepoint(SrpBindingTargets targets)
        {
            if (targets == null) throw new ArgumentNullException("targets");

            getCurrentPipeline = BindPipelineGetter(targets.GraphicsSettingsType);

            if (targets.RenderPipelineManagerType != null)
            {
                hasSrpCameraHooks = TryBindSrpCameraPair(
                    targets.RenderPipelineManagerType,
                    "beginCameraRendering",
                    "endCameraRendering",
                    out addSrpCameraBegin,
                    out removeSrpCameraBegin,
                    out addSrpCameraEnd,
                    out removeSrpCameraEnd);

                hasSrpContextHooks = TryBindSrpContextPair(
                    targets.RenderPipelineManagerType,
                    "beginContextRendering",
                    "endContextRendering",
                    out addSrpContextBegin,
                    out removeSrpContextBegin,
                    out addSrpContextEnd,
                    out removeSrpContextEnd);

                if (!hasSrpContextHooks)
                {
                    hasSrpFrameHooks = TryBindSrpFramePair(
                        targets.RenderPipelineManagerType,
                        "beginFrameRendering",
                        "endFrameRendering",
                        out addSrpFrameBegin,
                        out removeSrpFrameBegin,
                        out addSrpFrameEnd,
                        out removeSrpFrameEnd);
                }

                hasPipelineTypeChangedHook = TryBindPipelineTypeChanged(
                    targets.RenderPipelineManagerType,
                    out addPipelineTypeChanged,
                    out removePipelineTypeChanged);
            }

            if (targets.CameraType != null)
            {
                hasBuiltInHooks = TryBindBuiltInCameraPair(
                    targets.CameraType,
                    out addBuiltInPreRender,
                    out removeBuiltInPreRender,
                    out addBuiltInPostRender,
                    out removeBuiltInPostRender);
            }

            RefreshDescriptor();
        }

        public void SetListener(Action<SrpDispatchEvent> onEvent, Action<Exception> onFault = null)
        {
            listener = onEvent;
            faultListener = onFault;
        }

        public bool RefreshDescriptor()
        {
            object asset = getCurrentPipeline != null ? getCurrentPipeline() : null;
            if (hasCachedAsset && ReferenceEquals(asset, cachedAsset))
                return false;

            bool changed = hasCachedAsset;
            cachedAsset = asset;
            hasCachedAsset = true;
            var kind = SrpPipelineClassifier.ClassifyAsset(asset);
            var assetType = asset != null ? asset.GetType() : null;
            bool isSrp = kind != RenderPipelineKind.BuiltIn;
            currentDescriptor = new SrpPipelineDescriptor(
                kind,
                assetType != null ? assetType.FullName : null,
                assetType != null && assetType.Assembly != null ? assetType.Assembly.GetName().Name : null,
                isSrp,
                isSrp ? hasSrpCameraHooks : hasBuiltInHooks,
                isSrp && hasSrpContextHooks,
                isSrp && hasSrpFrameHooks,
                hasPipelineTypeChangedHook);

            if (changed)
            {
                ++pipelineChangeCount;
                if (attached)
                    ReconcileAttachedHooks();
            }

            return changed;
        }

        // Per-frame zero-allocation poll for Unity versions prior to 2021.2 that do not
        // expose RenderPipelineManager.activeRenderPipelineTypeChanged. Safe to call every
        // frame regardless of version; returns true if a Built-in <-> SRP or asset swap
        // occurred and hooks were reconciled.
        public bool PollPipelineChange()
        {
            if (disposed) return false;
            return RefreshDescriptor();
        }

        public void Attach()
        {
            if (disposed) throw new ObjectDisposedException("SrpDispatchChokepoint");
            RefreshDescriptor();
            if (attached) return;
            attached = true;
            AttachPipelineTypeChangedHook();
            ReconcileAttachedHooks();
        }

        public void Detach()
        {
            if (!attached) return;
            attached = false;
            DetachPipelineTypeChangedHook();
            DetachSrpHooks();
            DetachBuiltInHooks();
            activeDepth = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Detach();
            listener = null;
            faultListener = null;
        }

        void ReconcileAttachedHooks()
        {
            bool isSrp = currentDescriptor != null && currentDescriptor.UsesScriptableRenderContext;
            if (isSrp)
            {
                DetachBuiltInHooks();
                AttachSrpHooks();
            }
            else
            {
                DetachSrpHooks();
                AttachBuiltInHooks();
            }
        }

        void AttachSrpHooks()
        {
            if (attachedSrp) return;
            if (hasSrpContextHooks)
            {
                addSrpContextBegin();
                addSrpContextEnd();
            }
            else if (hasSrpFrameHooks)
            {
                addSrpFrameBegin();
                addSrpFrameEnd();
            }
            if (hasSrpCameraHooks)
            {
                addSrpCameraBegin();
                addSrpCameraEnd();
            }
            attachedSrp = true;
        }

        void DetachSrpHooks()
        {
            if (!attachedSrp) return;
            attachedSrp = false;
            if (hasSrpCameraHooks)
            {
                removeSrpCameraEnd();
                removeSrpCameraBegin();
            }
            if (hasSrpContextHooks)
            {
                removeSrpContextEnd();
                removeSrpContextBegin();
            }
            else if (hasSrpFrameHooks)
            {
                removeSrpFrameEnd();
                removeSrpFrameBegin();
            }
        }

        void AttachPipelineTypeChangedHook()
        {
            if (attachedPipelineTypeChanged || !hasPipelineTypeChangedHook) return;
            addPipelineTypeChanged();
            attachedPipelineTypeChanged = true;
        }

        void DetachPipelineTypeChangedHook()
        {
            if (!attachedPipelineTypeChanged) return;
            attachedPipelineTypeChanged = false;
            removePipelineTypeChanged();
        }

        void OnPipelineTypeChanged()
        {
            if (!attached || disposed) return;
            try
            {
                RefreshDescriptor();
            }
            catch (Exception ex)
            {
                ++faultCount;
                lastException = ex;
                var onFault = faultListener;
                if (onFault != null)
                {
                    try { onFault(ex); }
                    catch { }
                }
            }
        }

        void AttachBuiltInHooks()
        {
            if (attachedBuiltIn || !hasBuiltInHooks) return;
            addBuiltInPreRender();
            addBuiltInPostRender();
            attachedBuiltIn = true;
        }

        void DetachBuiltInHooks()
        {
            if (!attachedBuiltIn) return;
            attachedBuiltIn = false;
            removeBuiltInPostRender();
            removeBuiltInPreRender();
        }

        void Dispatch(SrpRenderStage stage, object camera, int cameraCount)
        {
            if (!attached || disposed) return;

            // Keep descriptor synchronized if a quality-tier change swapped the pipeline.
            object asset = getCurrentPipeline != null ? getCurrentPipeline() : null;
            if (!hasCachedAsset || !ReferenceEquals(asset, cachedAsset))
                RefreshDescriptor();

            int depth;
            if (stage == SrpRenderStage.FrameBegin)
            {
                sawCameraCallbackInCurrentFrame = false;
                depth = ++activeDepth;
            }
            else if (stage == SrpRenderStage.CameraBegin)
            {
                sawCameraCallbackInCurrentFrame = true;
                depth = ++activeDepth;
            }
            else
            {
                if (stage == SrpRenderStage.FrameEnd)
                    lastFrameUsedFrameFallbackOnly = !sawCameraCallbackInCurrentFrame;
                depth = activeDepth;
                if (activeDepth > 0) --activeDepth;
            }

            if (depth > maxObservedDepth)
                maxObservedDepth = depth;

            var handler = listener;
            var evt = new SrpDispatchEvent(
                currentDescriptor.Kind,
                stage,
                camera,
                cameraCount,
                cachedAsset,
                ++sequence,
                depth);

            if (handler == null) return;

            // Never propagate managed exceptions into Unity's native render loop.
            try
            {
                handler(evt);
            }
            catch (Exception ex)
            {
                ++faultCount;
                lastException = ex;
                var onFault = faultListener;
                if (onFault != null)
                {
                    try { onFault(ex); }
                    catch { }
                }
            }
        }

        static Func<object> BindPipelineGetter(Type graphicsSettingsType)
        {
            if (graphicsSettingsType == null) return null;
            var prop = graphicsSettingsType.GetProperty("currentRenderPipeline", BindingFlags.Static | BindingFlags.Public)
                    ?? graphicsSettingsType.GetProperty("renderPipelineAsset", BindingFlags.Static | BindingFlags.Public);
            if (prop == null) return null;
            var getter = prop.GetGetMethod(false);
            if (getter == null || !getter.IsStatic || getter.ReturnType.IsValueType) return null;
            return SrpReflection.BindStaticObjectGetter(prop);
        }

        bool TryBindSrpCameraPair(
            Type managerType,
            string beginName,
            string endName,
            out Action addBegin,
            out Action removeBegin,
            out Action addEnd,
            out Action removeEnd)
        {
            addBegin = removeBegin = addEnd = removeEnd = null;
            var beginEv = managerType.GetEvent(beginName, BindingFlags.Static | BindingFlags.Public);
            var endEv = managerType.GetEvent(endName, BindingFlags.Static | BindingFlags.Public);
            if (beginEv == null || endEv == null) return false;

            var beginDelegate = CreateSrpCameraDelegate(beginEv, SrpRenderStage.CameraBegin);
            var endDelegate = CreateSrpCameraDelegate(endEv, SrpRenderStage.CameraEnd);
            if (beginDelegate == null || endDelegate == null) return false;

            SrpReflection.BindStaticEvent(beginEv, beginDelegate, out addBegin, out removeBegin);
            SrpReflection.BindStaticEvent(endEv, endDelegate, out addEnd, out removeEnd);
            return true;
        }

        Delegate CreateSrpCameraDelegate(EventInfo ev, SrpRenderStage stage)
        {
            var invoke = ev.EventHandlerType.GetMethod("Invoke");
            if (invoke == null) return null;
            var parameters = invoke.GetParameters();
            if (parameters.Length != 2) return null;
            var binder = BindSrpCameraMethod.MakeGenericMethod(parameters[0].ParameterType, parameters[1].ParameterType);
            return (Delegate)binder.Invoke(this, new object[] { ev.EventHandlerType, stage });
        }

        Delegate BindSrpCameraGeneric<TContext, TCamera>(Type handlerType, SrpRenderStage stage)
            where TCamera : class
        {
            Action<TContext, TCamera> callback = stage == SrpRenderStage.CameraBegin
                ? (Action<TContext, TCamera>)((TContext _, TCamera cam) => Dispatch(SrpRenderStage.CameraBegin, cam, 1))
                : (Action<TContext, TCamera>)((TContext _, TCamera cam) => Dispatch(SrpRenderStage.CameraEnd, cam, 1));
            if (handlerType == typeof(Action<TContext, TCamera>))
                return callback;
            return Delegate.CreateDelegate(handlerType, callback.Target, callback.Method);
        }

        bool TryBindSrpContextPair(
            Type managerType,
            string beginName,
            string endName,
            out Action addBegin,
            out Action removeBegin,
            out Action addEnd,
            out Action removeEnd)
        {
            addBegin = removeBegin = addEnd = removeEnd = null;
            var beginEv = managerType.GetEvent(beginName, BindingFlags.Static | BindingFlags.Public);
            var endEv = managerType.GetEvent(endName, BindingFlags.Static | BindingFlags.Public);
            if (beginEv == null || endEv == null) return false;

            var beginDelegate = CreateSrpContextDelegate(beginEv, SrpRenderStage.FrameBegin);
            var endDelegate = CreateSrpContextDelegate(endEv, SrpRenderStage.FrameEnd);
            if (beginDelegate == null || endDelegate == null) return false;

            SrpReflection.BindStaticEvent(beginEv, beginDelegate, out addBegin, out removeBegin);
            SrpReflection.BindStaticEvent(endEv, endDelegate, out addEnd, out removeEnd);
            return true;
        }

        Delegate CreateSrpContextDelegate(EventInfo ev, SrpRenderStage stage)
        {
            var invoke = ev.EventHandlerType.GetMethod("Invoke");
            if (invoke == null) return null;
            var parameters = invoke.GetParameters();
            if (parameters.Length != 2) return null;
            var listType = parameters[1].ParameterType;
            if (!listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
                return null;
            var camType = listType.GetGenericArguments()[0];
            var binder = BindSrpContextMethod.MakeGenericMethod(parameters[0].ParameterType, camType);
            return (Delegate)binder.Invoke(this, new object[] { ev.EventHandlerType, stage });
        }

        Delegate BindSrpContextGeneric<TContext, TCamera>(Type handlerType, SrpRenderStage stage)
            where TCamera : class
        {
            Action<TContext, List<TCamera>> callback = stage == SrpRenderStage.FrameBegin
                ? (Action<TContext, List<TCamera>>)((TContext _, List<TCamera> cams) =>
                    Dispatch(SrpRenderStage.FrameBegin, null, cams != null ? cams.Count : 0))
                : (Action<TContext, List<TCamera>>)((TContext _, List<TCamera> cams) =>
                    Dispatch(SrpRenderStage.FrameEnd, null, cams != null ? cams.Count : 0));
            if (handlerType == typeof(Action<TContext, List<TCamera>>))
                return callback;
            return Delegate.CreateDelegate(handlerType, callback.Target, callback.Method);
        }

        bool TryBindSrpFramePair(
            Type managerType,
            string beginName,
            string endName,
            out Action addBegin,
            out Action removeBegin,
            out Action addEnd,
            out Action removeEnd)
        {
            addBegin = removeBegin = addEnd = removeEnd = null;
            var beginEv = managerType.GetEvent(beginName, BindingFlags.Static | BindingFlags.Public);
            var endEv = managerType.GetEvent(endName, BindingFlags.Static | BindingFlags.Public);
            if (beginEv == null || endEv == null) return false;

            var beginDelegate = CreateSrpFrameDelegate(beginEv, SrpRenderStage.FrameBegin);
            var endDelegate = CreateSrpFrameDelegate(endEv, SrpRenderStage.FrameEnd);
            if (beginDelegate == null || endDelegate == null) return false;

            SrpReflection.BindStaticEvent(beginEv, beginDelegate, out addBegin, out removeBegin);
            SrpReflection.BindStaticEvent(endEv, endDelegate, out addEnd, out removeEnd);
            return true;
        }

        Delegate CreateSrpFrameDelegate(EventInfo ev, SrpRenderStage stage)
        {
            var invoke = ev.EventHandlerType.GetMethod("Invoke");
            if (invoke == null) return null;
            var parameters = invoke.GetParameters();
            if (parameters.Length != 2) return null;
            var arrayType = parameters[1].ParameterType;
            if (!arrayType.IsArray || arrayType.GetArrayRank() != 1)
                return null;
            var camType = arrayType.GetElementType();
            var binder = BindSrpFrameMethod.MakeGenericMethod(parameters[0].ParameterType, camType);
            return (Delegate)binder.Invoke(this, new object[] { ev.EventHandlerType, stage });
        }

        Delegate BindSrpFrameGeneric<TContext, TCamera>(Type handlerType, SrpRenderStage stage)
            where TCamera : class
        {
            Action<TContext, TCamera[]> callback = stage == SrpRenderStage.FrameBegin
                ? (Action<TContext, TCamera[]>)((TContext _, TCamera[] cams) =>
                    Dispatch(SrpRenderStage.FrameBegin, null, cams != null ? cams.Length : 0))
                : (Action<TContext, TCamera[]>)((TContext _, TCamera[] cams) =>
                    Dispatch(SrpRenderStage.FrameEnd, null, cams != null ? cams.Length : 0));
            if (handlerType == typeof(Action<TContext, TCamera[]>))
                return callback;
            return Delegate.CreateDelegate(handlerType, callback.Target, callback.Method);
        }

        bool TryBindPipelineTypeChanged(
            Type managerType,
            out Action add,
            out Action remove)
        {
            add = remove = null;
            var ev = managerType.GetEvent("activeRenderPipelineTypeChanged", BindingFlags.Static | BindingFlags.Public);
            if (ev == null) return false;
            var invoke = ev.EventHandlerType.GetMethod("Invoke");
            if (invoke == null || invoke.GetParameters().Length != 0) return false;

            Action handler = OnPipelineTypeChanged;
            Delegate typed = ev.EventHandlerType == typeof(Action)
                ? (Delegate)handler
                : Delegate.CreateDelegate(ev.EventHandlerType, handler.Target, handler.Method);
            SrpReflection.BindStaticEvent(ev, typed, out add, out remove);
            return true;
        }

        bool TryBindBuiltInCameraPair(
            Type cameraType,
            out Action addPre,
            out Action removePre,
            out Action addPost,
            out Action removePost)
        {
            addPre = removePre = addPost = removePost = null;
            var preField = cameraType.GetField("onPreRender", BindingFlags.Static | BindingFlags.Public);
            var postField = cameraType.GetField("onPostRender", BindingFlags.Static | BindingFlags.Public);
            if (preField == null || postField == null) return false;

            var preInvoke = preField.FieldType.GetMethod("Invoke");
            var postInvoke = postField.FieldType.GetMethod("Invoke");
            if (preInvoke == null || postInvoke == null) return false;
            var preParams = preInvoke.GetParameters();
            var postParams = postInvoke.GetParameters();
            if (preParams.Length != 1 || postParams.Length != 1) return false;

            var binder = BindBuiltInCameraMethod.MakeGenericMethod(preParams[0].ParameterType);
            var preDel = (Delegate)binder.Invoke(this, new object[] { preField.FieldType, SrpRenderStage.CameraBegin });
            var postDel = (Delegate)binder.Invoke(this, new object[] { postField.FieldType, SrpRenderStage.CameraEnd });

            addPre = () => preField.SetValue(null, Delegate.Combine((Delegate)preField.GetValue(null), preDel));
            removePre = () => preField.SetValue(null, Delegate.Remove((Delegate)preField.GetValue(null), preDel));
            addPost = () => postField.SetValue(null, Delegate.Combine((Delegate)postField.GetValue(null), postDel));
            removePost = () => postField.SetValue(null, Delegate.Remove((Delegate)postField.GetValue(null), postDel));
            return true;
        }

        Delegate BindBuiltInCameraGeneric<TCamera>(Type delegateType, SrpRenderStage stage)
            where TCamera : class
        {
            Action<TCamera> callback = stage == SrpRenderStage.CameraBegin
                ? (Action<TCamera>)((TCamera cam) => Dispatch(SrpRenderStage.CameraBegin, cam, 1))
                : (Action<TCamera>)((TCamera cam) => Dispatch(SrpRenderStage.CameraEnd, cam, 1));
            if (delegateType == typeof(Action<TCamera>))
                return callback;
            return Delegate.CreateDelegate(delegateType, callback.Target, callback.Method);
        }

        static Type ResolveUnityType(string fullName)
        {
            return Type.GetType(fullName + ", UnityEngine.CoreModule", false)
                ?? Type.GetType(fullName + ", UnityEngine", false);
        }
    }
}
