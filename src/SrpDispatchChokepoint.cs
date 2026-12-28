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
        readonly Func<object> getCurrentPipeline;
        readonly SrpEventPair cameras, context, frame, builtIn;
        readonly Action addPipelineTypeChanged, removePipelineTypeChanged;

        Action<SrpDispatchEvent> listener;
        Action<Exception> faultListener;

        object cachedAsset;
        bool hasCachedAsset;
        SrpPipelineDescriptor currentDescriptor;
        bool attached;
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
        public bool HasPipelineTypeChangedEvent => addPipelineTypeChanged != null;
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

            getCurrentPipeline = SrpReflection.BindPipelineGetter(targets.GraphicsSettingsType, allowLegacy: true);

            var manager = targets.RenderPipelineManagerType;
            if (manager != null)
            {
                cameras = SrpEventPair.Bind(manager, "CameraRendering", BindCamera);
                context = SrpEventPair.Bind(manager, "ContextRendering", BindContext);
                if (context == null)
                    frame = SrpEventPair.Bind(manager, "FrameRendering", BindFrame);
                BindPipelineTypeChanged(manager, out addPipelineTypeChanged, out removePipelineTypeChanged);
            }
            if (targets.CameraType != null) builtIn = BindBuiltIn(targets.CameraType);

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
                (isSrp ? cameras : builtIn) != null,
                isSrp && context != null,
                isSrp && frame != null,
                HasPipelineTypeChangedEvent);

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
            try { addPipelineTypeChanged?.Invoke(); }
            catch { Detach(); throw; }
            ReconcileAttachedHooks();
        }

        public void Detach()
        {
            if (!attached) return;
            attached = false;
            activeDepth = 0;
            try { DetachSrpHooks(); }
            finally
            {
                try { builtIn?.Dispose(); }
                finally { removePipelineTypeChanged?.Invoke(); }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            listener = null;
            faultListener = null;
            Detach();
        }

        void ReconcileAttachedHooks()
        {
            try
            {
                if (currentDescriptor.UsesScriptableRenderContext)
                {
                    builtIn?.Dispose();
                    (context ?? frame)?.Attach();
                    cameras?.Attach();
                }
                else
                {
                    DetachSrpHooks();
                    builtIn?.Attach();
                }
            }
            catch
            {
                // Do not leave the frame handlers live after a camera failure.
                Detach();
                throw;
            }
        }

        void DetachSrpHooks()
        {
            try { cameras?.Dispose(); }
            finally { (context ?? frame)?.Dispose(); }
        }

        void OnPipelineTypeChanged()
        {
            if (!attached || disposed) return;
            try { RefreshDescriptor(); }
            catch (Exception ex) { ReportFault(ex); }
        }

        void ReportFault(Exception ex)
        {
            ++faultCount;
            lastException = ex;
            try { faultListener?.Invoke(ex); }
            catch { }
        }

        void Dispatch(SrpRenderStage stage, object camera, int cameraCount)
        {
            if (!attached || disposed) return;
            // A quality-tier change can force event rebinding during a callback.
            try { RefreshDescriptor(); }
            catch (Exception ex) { ReportFault(ex); return; }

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

            try { handler(evt); }
            catch (Exception ex) { ReportFault(ex); }
        }

        // The signatures differ only in the second argument (camera, list or
        // array). Close each method once at registration, without boxing context.
        Delegate BindCamera(EventInfo ev, bool begin) =>
            BindRenderEvent(ev, begin ? nameof(CameraBegin) : nameof(CameraEnd), null);

        Delegate BindContext(EventInfo ev, bool begin) =>
            BindRenderEvent(ev, begin ? nameof(ContextBegin) : nameof(ContextEnd), typeof(List<>));

        Delegate BindFrame(EventInfo ev, bool begin) =>
            BindRenderEvent(ev, begin ? nameof(FrameBegin) : nameof(FrameEnd), typeof(Array));

        Delegate BindRenderEvent(EventInfo ev, string method, Type collection)
        {
            var parameters = ev.EventHandlerType.GetMethod("Invoke").GetParameters();
            if (parameters.Length != 2) return null;
            var camera = parameters[1].ParameterType;
            if (collection == typeof(Array))
            {
                if (!camera.IsArray || camera.GetArrayRank() != 1) return null;
                camera = camera.GetElementType();
            }
            else if (collection != null)
            {
                if (!camera.IsGenericType || camera.GetGenericTypeDefinition() != collection) return null;
                camera = camera.GetGenericArguments()[0];
            }
            if (camera.IsValueType || camera.IsByRef || camera.IsPointer) return null;
            var callback = GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            return Delegate.CreateDelegate(ev.EventHandlerType, this,
                callback.MakeGenericMethod(parameters[0].ParameterType, camera));
        }

        void CameraBegin<TContext, TCamera>(TContext context, TCamera camera) where TCamera : class =>
            Dispatch(SrpRenderStage.CameraBegin, camera, 1);
        void CameraEnd<TContext, TCamera>(TContext context, TCamera camera) where TCamera : class =>
            Dispatch(SrpRenderStage.CameraEnd, camera, 1);
        void ContextBegin<TContext, TCamera>(TContext context, List<TCamera> cameras) =>
            Dispatch(SrpRenderStage.FrameBegin, null, cameras?.Count ?? 0);
        void ContextEnd<TContext, TCamera>(TContext context, List<TCamera> cameras) =>
            Dispatch(SrpRenderStage.FrameEnd, null, cameras?.Count ?? 0);
        void FrameBegin<TContext, TCamera>(TContext context, TCamera[] cameras) =>
            Dispatch(SrpRenderStage.FrameBegin, null, cameras?.Length ?? 0);
        void FrameEnd<TContext, TCamera>(TContext context, TCamera[] cameras) =>
            Dispatch(SrpRenderStage.FrameEnd, null, cameras?.Length ?? 0);

        void BindPipelineTypeChanged(Type managerType, out Action add, out Action remove)
        {
            add = remove = null;
            var ev = managerType.GetEvent("activeRenderPipelineTypeChanged", BindingFlags.Static | BindingFlags.Public);
            if (ev == null || ev.EventHandlerType.GetMethod("Invoke").GetParameters().Length != 0) return;
            var typed = Delegate.CreateDelegate(ev.EventHandlerType, this, nameof(OnPipelineTypeChanged));
            SrpReflection.BindStaticEvent(ev, typed, out add, out remove);
        }

        SrpEventPair BindBuiltIn(Type camera)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            var pre = camera.GetField("onPreRender", flags);
            var post = camera.GetField("onPostRender", flags);
            if (pre == null || post == null) return null;
            var begin = BindField(pre, nameof(BuiltInBegin));
            var end = BindField(post, nameof(BuiltInEnd));
            if (begin == null || end == null) return null;
            return new SrpEventPair(
                () => pre.SetValue(null, Delegate.Combine((Delegate)pre.GetValue(null), begin)),
                () => pre.SetValue(null, Delegate.Remove((Delegate)pre.GetValue(null), begin)),
                () => post.SetValue(null, Delegate.Combine((Delegate)post.GetValue(null), end)),
                () => post.SetValue(null, Delegate.Remove((Delegate)post.GetValue(null), end)));
        }

        Delegate BindField(FieldInfo field, string method)
        {
            var args = field.FieldType.GetMethod("Invoke")?.GetParameters();
            if (args == null || args.Length != 1 || args[0].ParameterType.IsValueType) return null;
            var callback = GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            return Delegate.CreateDelegate(field.FieldType, this, callback.MakeGenericMethod(args[0].ParameterType));
        }

        void BuiltInBegin<TCamera>(TCamera camera) where TCamera : class =>
            Dispatch(SrpRenderStage.CameraBegin, camera, 1);
        void BuiltInEnd<TCamera>(TCamera camera) where TCamera : class =>
            Dispatch(SrpRenderStage.CameraEnd, camera, 1);

        static Type ResolveUnityType(string fullName)
        {
            return Type.GetType(fullName + ", UnityEngine.CoreModule", false)
                ?? Type.GetType(fullName + ", UnityEngine", false);
        }
    }
}
