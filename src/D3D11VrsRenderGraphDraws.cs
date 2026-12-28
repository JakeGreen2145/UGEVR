using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // HDRP 12-17 and Unity 6 URP 17 submit opaque RenderGraph geometry via
    // ScriptableRenderContext.CreateRendererList + CommandBuffer.DrawRendererList
    // (and optional HDRP pixel deferred lighting) instead of DrawRenderers.
    // All Unity 2021+/Unity 6 types are discovered via reflection so this
    // compiles cleanly against Unity 2019.4 GameManaged with zero regression.
    internal sealed class D3D11VrsRenderGraphDraws : IDisposable
    {
        const string Owner = "dev.codex.unityvrinjector.vrs.d3d11.rendergraph";
        const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const int MaxTrackedRendererLists = 64;

        internal static readonly string[] OpaqueShaderPassNames = {
            "UniversalForward",
            "UniversalForwardOnly",
            "UniversalGBuffer",
            "LightweightForward",
            "Forward",
            "ForwardOnly",
            "GBuffer",
            "GBufferWithPrepass"
        };

        internal struct RendererListKey : IEquatable<RendererListKey>
        {
            public UIntPtr Context;
            public uint Index;
            public uint Frame;
            public uint Type;
            public uint ContextId;

            internal RendererListKey(UIntPtr context, uint index, uint frame, uint type, uint contextId)
            {
                Context = context;
                Index = index;
                Frame = frame;
                Type = type;
                ContextId = contextId;
            }

            internal bool IsInvalid
            {
                get
                {
                    return Context == UIntPtr.Zero &&
                        (Index == 0 || Index == uint.MaxValue) &&
                        Frame == 0 && Type == 0 && ContextId == 0;
                }
            }

            public bool Equals(RendererListKey other)
            {
                return Context == other.Context && Index == other.Index &&
                    Frame == other.Frame && Type == other.Type && ContextId == other.ContextId;
            }

            public override bool Equals(object obj)
            {
                return obj is RendererListKey && Equals((RendererListKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Context.GetHashCode();
                    h = (h * 397) ^ (int)Index;
                    h = (h * 397) ^ (int)Frame;
                    h = (h * 397) ^ (int)Type;
                    h = (h * 397) ^ (int)ContextId;
                    return h;
                }
            }
        }

        internal sealed class Targets
        {
            internal MethodInfo CreateFromParams;
            internal MethodInfo CreateFromDesc;
            internal MethodInfo CommandBufferDraw;
            internal MethodInfo CoreUtilsDraw3;
            internal MethodInfo CoreUtilsDraw2;
            internal MethodInfo RasterDraw;
            internal MethodInfo HdrpOpaqueDraw;
            internal MethodInfo ContextDraw;
            internal MethodInfo IssuePluginEvent;
            internal MethodInfo HdrpPixelDeferred;
            internal MethodInfo HdrpComputeAsPixelDeferred;
            internal Type RendererListType;
        }

        delegate RendererListKey KeyReader<TRendererList>(ref TRendererList value) where TRendererList : struct;
        delegate bool ParamsOpaqueChecker<TParams>(ref TParams value, ShaderTagId[] opaqueTags) where TParams : struct;
        delegate bool DescOpaqueChecker<TDesc>(ref TDesc value, ShaderTagId[] opaqueTags, Camera expectedCamera) where TDesc : struct;
        delegate CommandBuffer RasterUnwrapper<TRaster>(TRaster value) where TRaster : class;

        static class RendererListAccessor<TRendererList> where TRendererList : struct
        {
            internal static KeyReader<TRendererList> ReadKey;
        }

        static class ParamsAccessor<TParams> where TParams : struct
        {
            internal static ParamsOpaqueChecker<TParams> IsOpaque;
        }

        static class DescAccessor<TDesc> where TDesc : struct
        {
            internal static DescOpaqueChecker<TDesc> IsOpaque;
        }

        static class RasterAccessor<TRaster> where TRaster : class
        {
            internal static RasterUnwrapper<TRaster> Unwrap;
        }

        [ThreadStatic] static D3D11VrsRenderGraphDraws active;
        [ThreadStatic] static D3D11VrsRenderGraphDraws registered;

        readonly ISrpHookBackend hookBackend;
        readonly List<MethodInfo> patched = new List<MethodInfo>();
        readonly ShaderTagId[] opaque;
        readonly RendererListKey[] eligible = new RendererListKey[MaxTrackedRendererLists];
        D3D11VrsRenderGraphDraws previousRegistered;

        Camera expectedCamera;
        CommandBuffer beginBuffer, endBuffer;
        CommandBuffer trackedBegin, trackedEnd;
        IntPtr capturedCallback, capturedEndCallback;
        int capturedBeginEvent, capturedEndEvent;
        IntPtr activeCallback;
        int activeBeginEvent, activeEndEvent;
        int eligibleCount;
        bool matching, inside;
        bool disposed;

        internal int PatchedMethodCount { get { return patched.Count; } }

        internal static D3D11VrsRenderGraphDraws TryCreate()
        {
            var targets = DiscoverTargets();
            if (targets == null) return null;
            try { return new D3D11VrsRenderGraphDraws(targets, null); }
            catch (Exception) { return null; }
        }

        internal D3D11VrsRenderGraphDraws(Targets targets, ISrpHookBackend backend = null)
        {
            if (targets == null || targets.RendererListType == null || !targets.RendererListType.IsValueType)
                throw new NotSupportedException("No compatible RenderGraph RendererList type.");

            hookBackend = backend ?? new HarmonySrpHookBackend(Owner);
            opaque = BuildOpaqueTags();
            previousRegistered = registered;
            registered = this;

            try
            {
                EnsureKeyReader(targets.RendererListType);

                int createCount = 0;
                if (targets.CreateFromParams != null)
                {
                    var p = targets.CreateFromParams.GetParameters();
                    if (p.Length == 1 && p[0].ParameterType.IsByRef)
                    {
                        var paramsType = p[0].ParameterType.GetElementType();
                        if (paramsType != null && paramsType.IsValueType && EnsureParamsChecker(paramsType))
                        {
                            var postfix = typeof(D3D11VrsRenderGraphDraws)
                                .GetMethod("AfterCreateParams", AnyStatic)
                                .MakeGenericMethod(paramsType, targets.RendererListType);
                            PatchMethod(targets.CreateFromParams, postfix: postfix);
                            ++createCount;
                        }
                    }
                }
                if (createCount == 0 && targets.CreateFromDesc != null)
                {
                    var p = targets.CreateFromDesc.GetParameters();
                    if (p.Length == 1)
                    {
                        var descType = p[0].ParameterType.IsByRef
                            ? p[0].ParameterType.GetElementType()
                            : p[0].ParameterType;
                        if (descType != null && descType.IsValueType && EnsureDescChecker(descType))
                        {
                            var postfix = typeof(D3D11VrsRenderGraphDraws)
                                .GetMethod("AfterCreateDesc", AnyStatic)
                                .MakeGenericMethod(descType, targets.RendererListType);
                            PatchMethod(targets.CreateFromDesc, postfix: postfix);
                            ++createCount;
                        }
                    }
                }
                if (createCount == 0)
                    throw new NotSupportedException("No compatible CreateRendererList overload.");

                int drawCount = 0;
                if (targets.CommandBufferDraw != null)
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeCmdDraw", AnyStatic)
                        .MakeGenericMethod(targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterCmdDraw", AnyStatic);
                    PatchMethod(targets.CommandBufferDraw, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (targets.CoreUtilsDraw3 != null)
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeCoreUtils3", AnyStatic)
                        .MakeGenericMethod(targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterCoreUtils3", AnyStatic);
                    PatchMethod(targets.CoreUtilsDraw3, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (targets.CoreUtilsDraw2 != null)
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeCoreUtils2", AnyStatic)
                        .MakeGenericMethod(targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterCoreUtils2", AnyStatic);
                    PatchMethod(targets.CoreUtilsDraw2, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (targets.RasterDraw != null && targets.RasterDraw.DeclaringType != null &&
                    !targets.RasterDraw.DeclaringType.IsValueType &&
                    EnsureRasterUnwrapper(targets.RasterDraw.DeclaringType))
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeRasterDraw", AnyStatic)
                        .MakeGenericMethod(targets.RasterDraw.DeclaringType, targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterRasterDraw", AnyStatic);
                    PatchMethod(targets.RasterDraw, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (targets.HdrpOpaqueDraw != null)
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeHdrpOpaqueDraw", AnyStatic)
                        .MakeGenericMethod(targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterHdrpOpaqueDraw", AnyStatic);
                    PatchMethod(targets.HdrpOpaqueDraw, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (targets.ContextDraw != null)
                {
                    var prefix = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("BeforeCtxDraw", AnyStatic)
                        .MakeGenericMethod(targets.RendererListType);
                    var finalizer = typeof(D3D11VrsRenderGraphDraws)
                        .GetMethod("AfterCtxDraw", AnyStatic);
                    PatchMethod(targets.ContextDraw, prefix: prefix, finalizer: finalizer);
                    ++drawCount;
                }
                if (drawCount == 0)
                    throw new NotSupportedException("No compatible DrawRendererList overload.");

                if (targets.IssuePluginEvent != null)
                {
                    PatchMethod(targets.IssuePluginEvent,
                        prefix: typeof(D3D11VrsRenderGraphDraws).GetMethod("ObserveIssuePluginEvent", AnyStatic));
                }

                if (targets.HdrpPixelDeferred != null)
                {
                    PatchMethod(targets.HdrpPixelDeferred,
                        prefix: typeof(D3D11VrsRenderGraphDraws).GetMethod("BeforeDeferredLighting", AnyStatic),
                        finalizer: typeof(D3D11VrsRenderGraphDraws).GetMethod("AfterDeferredLighting", AnyStatic));
                }
                if (targets.HdrpComputeAsPixelDeferred != null)
                {
                    PatchMethod(targets.HdrpComputeAsPixelDeferred,
                        prefix: typeof(D3D11VrsRenderGraphDraws).GetMethod("BeforeDeferredLighting", AnyStatic),
                        finalizer: typeof(D3D11VrsRenderGraphDraws).GetMethod("AfterDeferredLighting", AnyStatic));
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static ShaderTagId[] BuildOpaqueTags()
        {
            var result = new ShaderTagId[OpaqueShaderPassNames.Length];
            for (int i = 0; i < OpaqueShaderPassNames.Length; ++i)
                result[i] = new ShaderTagId(OpaqueShaderPassNames[i]);
            return result;
        }

        internal void Begin(Camera scene, CommandBuffer enable, CommandBuffer restore)
        {
            IntPtr callback = IntPtr.Zero;
            int beginEvent = 0;
            int endEvent = 0;
            if (enable != null && restore != null &&
                ReferenceEquals(enable, trackedBegin) && ReferenceEquals(restore, trackedEnd) &&
                capturedCallback != IntPtr.Zero && capturedCallback == capturedEndCallback &&
                capturedBeginEvent > 0 && capturedEndEvent == capturedBeginEvent + 1)
            {
                callback = capturedCallback;
                beginEvent = capturedBeginEvent;
                endEvent = capturedEndEvent;
            }
            trackedBegin = enable;
            trackedEnd = restore;
            ClearCapturedEvents();
            BeginInternal(scene, enable, restore, callback, beginEvent, endEvent);
        }

        internal void Begin(Camera scene, CommandBuffer enable, CommandBuffer restore, IntPtr callback, int ticket)
        {
            trackedBegin = enable;
            trackedEnd = restore;
            ClearCapturedEvents();
            int beginEvent = (callback != IntPtr.Zero && ticket > 0) ? ticket : 0;
            int endEvent = beginEvent > 0 ? ticket + 1 : 0;
            BeginInternal(scene, enable, restore, callback, beginEvent, endEvent);
        }

        void BeginInternal(Camera scene, CommandBuffer enable, CommandBuffer restore,
            IntPtr callback, int beginEvent, int endEvent)
        {
            expectedCamera = scene;
            beginBuffer = enable;
            endBuffer = restore;
            activeCallback = callback;
            activeBeginEvent = beginEvent;
            activeEndEvent = endEvent;
            eligibleCount = 0;
            matching = false;
            inside = false;
            active = this;
        }

        internal void SetMatching(bool value)
        {
            matching = active == this && value;
        }

        internal void End()
        {
            if (active == this) active = null;
            expectedCamera = null;
            beginBuffer = null;
            endBuffer = null;
            activeCallback = IntPtr.Zero;
            activeBeginEvent = 0;
            activeEndEvent = 0;
            eligibleCount = 0;
            matching = false;
            inside = false;
            ClearCapturedEvents();
        }

        void ClearCapturedEvents()
        {
            capturedCallback = IntPtr.Zero;
            capturedEndCallback = IntPtr.Zero;
            capturedBeginEvent = 0;
            capturedEndEvent = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            End();
            if (ReferenceEquals(registered, this))
                registered = previousRegistered;
            previousRegistered = null;
            trackedBegin = null;
            trackedEnd = null;
            for (int i = patched.Count - 1; i >= 0; --i)
            {
                try { hookBackend.Unpatch(patched[i]); }
                catch (Exception) { }
            }
            patched.Clear();
        }

        void PatchMethod(MethodInfo target, MethodInfo prefix = null, MethodInfo postfix = null, MethodInfo finalizer = null)
        {
            hookBackend.Patch(target, prefix, postfix, null, finalizer);
            patched.Add(target);
        }

        void TrackEligible(RendererListKey key)
        {
            if (key.IsInvalid) return;
            for (int i = 0; i < eligibleCount; ++i)
                if (eligible[i].Equals(key)) return;
            if (eligibleCount < eligible.Length)
                eligible[eligibleCount++] = key;
        }

        bool IsEligible(RendererListKey key)
        {
            if (key.IsInvalid) return false;
            for (int i = 0; i < eligibleCount; ++i)
                if (eligible[i].Equals(key)) return true;
            return false;
        }

        bool TryBeginCmd(CommandBuffer cmd)
        {
            if (cmd == null || !matching || inside ||
                activeCallback == IntPtr.Zero || activeBeginEvent <= 0 || activeEndEvent <= 0)
                return false;
            cmd.IssuePluginEvent(activeCallback, activeBeginEvent);
            inside = true;
            return true;
        }

        void EndCmd(CommandBuffer cmd)
        {
            inside = false;
            if (cmd != null && activeCallback != IntPtr.Zero && activeEndEvent > 0)
                cmd.IssuePluginEvent(activeCallback, activeEndEvent);
        }

        internal static bool IsOpaqueSettings(
            ref DrawingSettings drawSettings,
            ref FilteringSettings filteringSettings,
            ShaderTagId[] opaqueTags)
        {
            var range = filteringSettings.renderQueueRange;
            if (range.upperBound > RenderQueueRange.opaque.upperBound || range.upperBound < range.lowerBound)
                return false;
            for (int i = 0; i < DrawingSettings.maxShaderPasses; ++i)
            {
                var tag = drawSettings.GetShaderPassName(i);
                for (int j = 0; j < opaqueTags.Length; ++j)
                    if (opaqueTags[j].Equals(tag))
                        return true;
            }
            return false;
        }

        internal static bool IsOpaqueDesc(
            RenderQueueRange range,
            ShaderTagId passName,
            ShaderTagId[] passNames,
            Camera descCamera,
            ShaderTagId[] opaqueTags,
            Camera expectedCamera)
        {
            if (range.upperBound > RenderQueueRange.opaque.upperBound || range.upperBound < range.lowerBound)
                return false;
            if (expectedCamera != null && descCamera != null && !ReferenceEquals(descCamera, expectedCamera))
                return false;
            for (int j = 0; j < opaqueTags.Length; ++j)
                if (opaqueTags[j].Equals(passName))
                    return true;
            if (passNames != null)
            {
                for (int i = 0; i < passNames.Length; ++i)
                {
                    var tag = passNames[i];
                    for (int j = 0; j < opaqueTags.Length; ++j)
                        if (opaqueTags[j].Equals(tag))
                            return true;
                }
            }
            return false;
        }

        static void ObserveIssuePluginEvent(CommandBuffer __instance, IntPtr __0, int __1)
        {
            var inst = registered;
            if (inst == null || __instance == null) return;
            if (ReferenceEquals(__instance, inst.trackedBegin))
            {
                inst.capturedCallback = __0;
                inst.capturedBeginEvent = __1;
            }
            else if (ReferenceEquals(__instance, inst.trackedEnd))
            {
                inst.capturedEndCallback = __0;
                inst.capturedEndEvent = __1;
            }
        }

        static void AfterCreateParams<TParams, TRendererList>(ref TParams __0, ref TRendererList __result)
            where TParams : struct
            where TRendererList : struct
        {
            var self = active;
            if (self == null || !self.matching) return;
            var check = ParamsAccessor<TParams>.IsOpaque;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (check == null || read == null || !check(ref __0, self.opaque)) return;
            self.TrackEligible(read(ref __result));
        }

        static void AfterCreateDesc<TDesc, TRendererList>(ref TDesc __0, ref TRendererList __result)
            where TDesc : struct
            where TRendererList : struct
        {
            var self = active;
            if (self == null || !self.matching) return;
            var check = DescAccessor<TDesc>.IsOpaque;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (check == null || read == null || !check(ref __0, self.opaque, self.expectedCamera)) return;
            self.TrackEligible(read(ref __result));
        }

        static void BeforeCmdDraw<TRendererList>(CommandBuffer __instance, ref TRendererList __0, out bool __state)
            where TRendererList : struct
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (read == null || !self.IsEligible(read(ref __0))) return;
            __state = self.TryBeginCmd(__instance);
        }

        static void AfterCmdDraw(CommandBuffer __instance, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__instance);
        }

        static void BeforeCoreUtils3<TRendererList>(CommandBuffer __1, ref TRendererList __2, out bool __state)
            where TRendererList : struct
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (read == null || !self.IsEligible(read(ref __2))) return;
            __state = self.TryBeginCmd(__1);
        }

        static void AfterCoreUtils3(CommandBuffer __1, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__1);
        }

        static void BeforeCoreUtils2<TRendererList>(CommandBuffer __0, ref TRendererList __1, out bool __state)
            where TRendererList : struct
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (read == null || !self.IsEligible(read(ref __1))) return;
            __state = self.TryBeginCmd(__0);
        }

        static void AfterCoreUtils2(CommandBuffer __0, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__0);
        }

        static void BeforeRasterDraw<TRaster, TRendererList>(TRaster __instance, ref TRendererList __0, out CommandBuffer __state)
            where TRaster : class
            where TRendererList : struct
        {
            __state = null;
            var self = active;
            if (self == null || !self.matching || self.inside || __instance == null) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            var unwrap = RasterAccessor<TRaster>.Unwrap;
            if (read == null || unwrap == null || !self.IsEligible(read(ref __0))) return;
            var cmd = unwrap(__instance);
            if (self.TryBeginCmd(cmd)) __state = cmd;
        }

        static void AfterRasterDraw(CommandBuffer __state)
        {
            if (__state == null) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__state);
        }

        static void BeforeHdrpOpaqueDraw<TRendererList>(CommandBuffer __1, ref TRendererList __3, out bool __state)
            where TRendererList : struct
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (read == null || !self.IsEligible(read(ref __3))) return;
            __state = self.TryBeginCmd(__1);
        }

        static void AfterHdrpOpaqueDraw(CommandBuffer __1, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__1);
        }

        static void BeforeCtxDraw<TRendererList>(ref ScriptableRenderContext __instance, ref TRendererList __0, out bool __state)
            where TRendererList : struct
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside ||
                self.beginBuffer == null || self.endBuffer == null) return;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (read == null || !self.IsEligible(read(ref __0))) return;
            __instance.ExecuteCommandBuffer(self.beginBuffer);
            __state = self.inside = true;
        }

        static void AfterCtxDraw(ref ScriptableRenderContext __instance, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.inside = false;
            if (self.endBuffer != null) __instance.ExecuteCommandBuffer(self.endBuffer);
        }

        static void BeforeDeferredLighting(CommandBuffer __2, out bool __state)
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside) return;
            __state = self.TryBeginCmd(__2);
        }

        static void AfterDeferredLighting(CommandBuffer __2, bool __state)
        {
            if (!__state) return;
            var self = active;
            if (self == null) return;
            self.EndCmd(__2);
        }

        static Targets DiscoverTargets()
        {
            var cmdDraw = FindDrawMethod(typeof(CommandBuffer), "DrawRendererList", 1, 0);
            var ctxDraw = FindDrawMethod(typeof(ScriptableRenderContext), "DrawRendererList", 1, 0);
            Type rendererListType = null;
            if (cmdDraw != null) rendererListType = cmdDraw.GetParameters()[0].ParameterType;
            else if (ctxDraw != null) rendererListType = ctxDraw.GetParameters()[0].ParameterType;
            if (rendererListType == null || !rendererListType.IsValueType) return null;

            MethodInfo createParams = null;
            MethodInfo createDesc = null;
            foreach (var method in typeof(ScriptableRenderContext).GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (method.Name != "CreateRendererList" || method.ReturnType != rendererListType) continue;
                var p = method.GetParameters();
                if (p.Length != 1) continue;
                if (p[0].ParameterType.IsByRef)
                {
                    var elem = p[0].ParameterType.GetElementType();
                    if (elem != null && elem.IsValueType &&
                        elem.GetField("drawSettings", AnyInstance) != null &&
                        elem.GetField("filteringSettings", AnyInstance) != null)
                        createParams = method;
                }
                else if (p[0].ParameterType.IsValueType &&
                    p[0].ParameterType.GetField("renderQueueRange", AnyInstance) != null)
                {
                    createDesc = method;
                }
            }
            if (createParams == null && createDesc == null) return null;

            var targets = new Targets
            {
                CreateFromParams = createParams,
                CreateFromDesc = createDesc,
                CommandBufferDraw = cmdDraw,
                ContextDraw = ctxDraw,
                IssuePluginEvent = typeof(CommandBuffer).GetMethod(
                    "IssuePluginEvent",
                    BindingFlags.Instance | BindingFlags.Public,
                    null,
                    new[] { typeof(IntPtr), typeof(int) },
                    null),
                RendererListType = rendererListType
            };

            var coreUtils = FindType("UnityEngine.Rendering.CoreUtils");
            if (coreUtils != null)
            {
                foreach (var method in coreUtils.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    if (method.Name != "DrawRendererList") continue;
                    var p = method.GetParameters();
                    if (p.Length == 3 && p[0].ParameterType == typeof(ScriptableRenderContext) &&
                        p[1].ParameterType == typeof(CommandBuffer) && p[2].ParameterType == rendererListType)
                        targets.CoreUtilsDraw3 = method;
                    else if (p.Length == 2 && p[0].ParameterType == typeof(CommandBuffer) &&
                        p[1].ParameterType == rendererListType)
                        targets.CoreUtilsDraw2 = method;
                }
            }

            var rasterCmd = FindType("UnityEngine.Rendering.RasterCommandBuffer");
            if (rasterCmd != null)
            {
                var m = rasterCmd.GetMethod(
                    "DrawRendererList",
                    BindingFlags.Instance | BindingFlags.Public,
                    null,
                    new[] { rendererListType },
                    null);
                if (m != null) targets.RasterDraw = m;
            }

            var hdrp = FindType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline");
            if (hdrp != null)
            {
                foreach (var method in hdrp.GetMethods(AnyStatic))
                {
                    var p = method.GetParameters();
                    if (method.Name == "DrawOpaqueRendererList" && p.Length == 4 &&
                        p[0].ParameterType == typeof(ScriptableRenderContext).MakeByRefType() &&
                        p[1].ParameterType == typeof(CommandBuffer) &&
                        p[3].ParameterType == rendererListType)
                    {
                        targets.HdrpOpaqueDraw = method;
                    }
                    else if (method.Name == "RenderPixelDeferredLighting" && p.Length == 3 &&
                        p[2].ParameterType == typeof(CommandBuffer))
                    {
                        targets.HdrpPixelDeferred = method;
                    }
                    else if (method.Name == "RenderComputeAsPixelDeferredLighting" && p.Length == 3 &&
                        p[2].ParameterType == typeof(CommandBuffer))
                    {
                        targets.HdrpComputeAsPixelDeferred = method;
                    }
                }
            }

            return targets;
        }

        static MethodInfo FindDrawMethod(Type declaringType, string methodName, int paramCount, int rlIndex)
        {
            foreach (var method in declaringType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (method.Name != methodName) continue;
                var p = method.GetParameters();
                if (p.Length != paramCount) continue;
                var t = p[rlIndex].ParameterType;
                if (t.IsValueType && t.Name == "RendererList")
                    return method;
            }
            return null;
        }

        static Type FindType(string fullName)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; ++i)
            {
                try
                {
                    var found = assemblies[i].GetType(fullName, false);
                    if (found != null) return found;
                }
                catch (Exception) { }
            }
            return null;
        }

        static void EnsureKeyReader(Type rendererListType)
        {
            var helper = typeof(D3D11VrsRenderGraphDraws)
                .GetMethod("InitKeyReader", AnyStatic)
                .MakeGenericMethod(rendererListType);
            helper.Invoke(null, null);
        }

        static void InitKeyReader<TRendererList>() where TRendererList : struct
        {
            if (RendererListAccessor<TRendererList>.ReadKey != null) return;
            var t = typeof(TRendererList);
            var fContext = t.GetField("context", AnyInstance);
            var fIndex = t.GetField("index", AnyInstance);
            var fFrame = t.GetField("frame", AnyInstance);
            var fType = t.GetField("type", AnyInstance);
            var fContextId = t.GetField("contextID", AnyInstance);

            bool hasContext = fContext != null && fContext.FieldType == typeof(UIntPtr);
            bool hasIndex = fIndex != null && fIndex.FieldType == typeof(uint);
            bool hasFrame = fFrame != null && fFrame.FieldType == typeof(uint);
            bool hasType = fType != null && fType.FieldType == typeof(uint);
            bool hasContextId = fContextId != null && fContextId.FieldType == typeof(uint);

            if (!hasIndex || (!hasContext && !hasFrame && !hasType))
                throw new NotSupportedException("Unsupported RendererList field layout: " + t.FullName);

            var dm = new DynamicMethod(
                "UgevrReadRendererListKey",
                typeof(RendererListKey),
                new[] { t.MakeByRefType() },
                typeof(D3D11VrsRenderGraphDraws).Module,
                true);
            var il = dm.GetILGenerator();
            var local = il.DeclareLocal(typeof(RendererListKey));
            il.Emit(OpCodes.Ldloca_S, local);
            il.Emit(OpCodes.Initobj, typeof(RendererListKey));

            if (hasContext) EmitCopyField(il, local, fContext, typeof(RendererListKey).GetField("Context"));
            EmitCopyField(il, local, fIndex, typeof(RendererListKey).GetField("Index"));
            if (hasFrame) EmitCopyField(il, local, fFrame, typeof(RendererListKey).GetField("Frame"));
            if (hasType) EmitCopyField(il, local, fType, typeof(RendererListKey).GetField("Type"));
            if (hasContextId) EmitCopyField(il, local, fContextId, typeof(RendererListKey).GetField("ContextId"));

            il.Emit(OpCodes.Ldloc, local);
            il.Emit(OpCodes.Ret);

            RendererListAccessor<TRendererList>.ReadKey =
                (KeyReader<TRendererList>)dm.CreateDelegate(typeof(KeyReader<TRendererList>));
        }

        static void EmitCopyField(ILGenerator il, LocalBuilder dstLocal, FieldInfo srcField, FieldInfo dstField)
        {
            il.Emit(OpCodes.Ldloca_S, dstLocal);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, srcField);
            il.Emit(OpCodes.Stfld, dstField);
        }

        static bool EnsureParamsChecker(Type paramsType)
        {
            var helper = typeof(D3D11VrsRenderGraphDraws)
                .GetMethod("InitParamsChecker", AnyStatic)
                .MakeGenericMethod(paramsType);
            return (bool)helper.Invoke(null, null);
        }

        static bool InitParamsChecker<TParams>() where TParams : struct
        {
            if (ParamsAccessor<TParams>.IsOpaque != null) return true;
            var t = typeof(TParams);
            var fDraw = t.GetField("drawSettings", AnyInstance);
            var fFilter = t.GetField("filteringSettings", AnyInstance);
            if (fDraw == null || fDraw.FieldType != typeof(DrawingSettings) ||
                fFilter == null || fFilter.FieldType != typeof(FilteringSettings))
                return false;

            var dm = new DynamicMethod(
                "UgevrIsOpaqueParams",
                typeof(bool),
                new[] { t.MakeByRefType(), typeof(ShaderTagId[]) },
                typeof(D3D11VrsRenderGraphDraws).Module,
                true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, fDraw);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, fFilter);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(D3D11VrsRenderGraphDraws).GetMethod("IsOpaqueSettings", AnyStatic));
            il.Emit(OpCodes.Ret);

            ParamsAccessor<TParams>.IsOpaque =
                (ParamsOpaqueChecker<TParams>)dm.CreateDelegate(typeof(ParamsOpaqueChecker<TParams>));
            return true;
        }

        static bool EnsureDescChecker(Type descType)
        {
            var helper = typeof(D3D11VrsRenderGraphDraws)
                .GetMethod("InitDescChecker", AnyStatic)
                .MakeGenericMethod(descType);
            return (bool)helper.Invoke(null, null);
        }

        static bool InitDescChecker<TDesc>() where TDesc : struct
        {
            if (DescAccessor<TDesc>.IsOpaque != null) return true;
            var t = typeof(TDesc);
            var fRange = t.GetField("renderQueueRange", AnyInstance);
            if (fRange == null || fRange.FieldType != typeof(RenderQueueRange)) return false;

            var mPassName = t.GetMethod("get_passName", AnyInstance);
            var fPassName = mPassName == null ? t.GetField("passName", AnyInstance) ?? t.GetField("<passName>k__BackingField", AnyInstance) : null;
            var mPassNames = t.GetMethod("get_passNames", AnyInstance);
            var fPassNames = mPassNames == null ? t.GetField("passNames", AnyInstance) ?? t.GetField("<passNames>k__BackingField", AnyInstance) : null;
            if ((mPassName == null || mPassName.ReturnType != typeof(ShaderTagId)) &&
                (fPassName == null || fPassName.FieldType != typeof(ShaderTagId)) &&
                (mPassNames == null || mPassNames.ReturnType != typeof(ShaderTagId[])) &&
                (fPassNames == null || fPassNames.FieldType != typeof(ShaderTagId[])))
                return false;

            var mCam = t.GetMethod("get_camera", AnyInstance);
            var fCam = mCam == null ? t.GetField("camera", AnyInstance) ?? t.GetField("<camera>k__BackingField", AnyInstance) : null;

            var dm = new DynamicMethod(
                "UgevrIsOpaqueDesc",
                typeof(bool),
                new[] { t.MakeByRefType(), typeof(ShaderTagId[]), typeof(Camera) },
                typeof(D3D11VrsRenderGraphDraws).Module,
                true);
            var il = dm.GetILGenerator();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fRange);

            if (mPassName != null && mPassName.ReturnType == typeof(ShaderTagId))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, mPassName);
            }
            else if (fPassName != null && fPassName.FieldType == typeof(ShaderTagId))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fPassName);
            }
            else
            {
                var emptyTag = il.DeclareLocal(typeof(ShaderTagId));
                il.Emit(OpCodes.Ldloca_S, emptyTag);
                il.Emit(OpCodes.Initobj, typeof(ShaderTagId));
                il.Emit(OpCodes.Ldloc, emptyTag);
            }

            if (mPassNames != null && mPassNames.ReturnType == typeof(ShaderTagId[]))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, mPassNames);
            }
            else if (fPassNames != null && fPassNames.FieldType == typeof(ShaderTagId[]))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fPassNames);
            }
            else
            {
                il.Emit(OpCodes.Ldnull);
            }

            if (mCam != null && mCam.ReturnType == typeof(Camera))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, mCam);
            }
            else if (fCam != null && fCam.FieldType == typeof(Camera))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fCam);
            }
            else
            {
                il.Emit(OpCodes.Ldnull);
            }

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, typeof(D3D11VrsRenderGraphDraws).GetMethod("IsOpaqueDesc", AnyStatic));
            il.Emit(OpCodes.Ret);

            DescAccessor<TDesc>.IsOpaque =
                (DescOpaqueChecker<TDesc>)dm.CreateDelegate(typeof(DescOpaqueChecker<TDesc>));
            return true;
        }

        static bool EnsureRasterUnwrapper(Type rasterType)
        {
            var helper = typeof(D3D11VrsRenderGraphDraws)
                .GetMethod("InitRasterUnwrapper", AnyStatic)
                .MakeGenericMethod(rasterType);
            return (bool)helper.Invoke(null, null);
        }

        static bool InitRasterUnwrapper<TRaster>() where TRaster : class
        {
            if (RasterAccessor<TRaster>.Unwrap != null) return true;
            FieldInfo wrapped = null;
            for (var t = typeof(TRaster); t != null && wrapped == null; t = t.BaseType)
            {
                var f = t.GetField("m_WrappedCommandBuffer", AnyInstance);
                if (f != null && f.FieldType == typeof(CommandBuffer)) wrapped = f;
            }
            if (wrapped == null) return false;

            var dm = new DynamicMethod(
                "UgevrUnwrapRasterCommandBuffer",
                typeof(CommandBuffer),
                new[] { typeof(TRaster) },
                typeof(D3D11VrsRenderGraphDraws).Module,
                true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, wrapped);
            il.Emit(OpCodes.Ret);

            RasterAccessor<TRaster>.Unwrap =
                (RasterUnwrapper<TRaster>)dm.CreateDelegate(typeof(RasterUnwrapper<TRaster>));
            return true;
        }
    }
}
