using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Harmony passes this value from prefix to finalizer. The eye may change
    // during a draw, and another hook may see the same draw inside a wrapper.
    internal readonly struct D3D11VrsDrawScope
    {
        [ThreadStatic] static int nextId;
        [ThreadStatic] static D3D11VrsDrawScope current;
        readonly int id;
        readonly CommandBuffer buffer;
        readonly IntPtr callback;
        readonly int restoreEvent;
        readonly IntPtr restoreData;

        D3D11VrsDrawScope(CommandBuffer buffer, IntPtr callback, int restoreEvent, IntPtr restoreData = default)
        {
            id = unchecked(++nextId);
            this.buffer = buffer;
            this.callback = callback;
            this.restoreEvent = restoreEvent;
            this.restoreData = restoreData;
        }

        internal static bool Inside => current.buffer != null;

        internal static D3D11VrsDrawScope Begin(CommandBuffer cmd, IntPtr callback, int ticket, IntPtr data = default)
        {
            if (Inside || cmd == null || callback == IntPtr.Zero || ticket <= 0 ||
                (data == IntPtr.Zero && ticket == int.MaxValue)) return default;
            current = data == IntPtr.Zero
                ? new D3D11VrsDrawScope(cmd, callback, ticket + 1)
                : new D3D11VrsDrawScope(cmd, callback, ticket, new IntPtr(data.ToInt64() + 1));
            try { Issue(cmd, callback, ticket, data); }
            catch { current = default; throw; }
            return current;
        }

        static void Issue(CommandBuffer cmd, IntPtr callback, int id, IntPtr data)
        {
            if (data == IntPtr.Zero) cmd.IssuePluginEvent(callback, id);
            else cmd.IssuePluginEventAndData(callback, id, data);
        }

        internal static D3D11VrsDrawScope Begin(ref ScriptableRenderContext context, CommandBuffer enable, CommandBuffer restore)
        {
            if (Inside || enable == null || restore == null) return default;
            current = new D3D11VrsDrawScope(restore, IntPtr.Zero, 0);
            try { context.ExecuteCommandBuffer(enable); }
            catch { current = default; throw; }
            return current;
        }

        // A nested camera can start before Harmony runs the outer finalizer.
        // Consume its restore here. The old finalizer cannot close a later draw.
        internal static void RestoreBeforeCamera(ref ScriptableRenderContext context)
        {
            if (!Inside) return;
            if (current.callback == IntPtr.Zero) current.Restore(ref context);
            else current.Restore();
        }

        internal void Restore()
        {
            if (buffer == null || !Inside || current.id != id) return;
            try { Issue(buffer, callback, restoreEvent, restoreData); }
            finally { current = default; }
        }

        internal void Restore(ref ScriptableRenderContext context)
        {
            if (buffer == null || !Inside || current.id != id) return;
            try { context.ExecuteCommandBuffer(buffer); }
            finally { current = default; }
        }
    }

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
            internal MethodInfo HdrpPixelDeferred;
            internal MethodInfo HdrpComputeAsPixelDeferred;
            internal Type RendererListType;
        }

        delegate RendererListKey KeyReader<TRendererList>(ref TRendererList value) where TRendererList : struct;
        delegate bool ParamsPassChecker<TParams>(ref TParams value, PassTags passes) where TParams : struct;
        delegate bool DescPassChecker<TDesc>(ref TDesc value, PassTags passes, Camera expectedCamera) where TDesc : struct;
        delegate CommandBuffer RasterUnwrapper<TRaster>(TRaster value) where TRaster : class;

        static class RendererListAccessor<TRendererList> where TRendererList : struct
        {
            internal static KeyReader<TRendererList> ReadKey;
        }

        static class ParamsAccessor<TParams> where TParams : struct
        {
            internal static ParamsPassChecker<TParams> IsEligible;
        }

        static class DescAccessor<TDesc> where TDesc : struct
        {
            internal static DescPassChecker<TDesc> IsEligible;
        }

        static class RasterAccessor<TRaster> where TRaster : class
        {
            internal static RasterUnwrapper<TRaster> Unwrap;
        }

        [ThreadStatic] static D3D11VrsRenderGraphDraws active;

        readonly ISrpHookBackend hookBackend;
        readonly List<MethodInfo> patched = new List<MethodInfo>();
        readonly PassTags passes;
        readonly RendererListKey[] eligible = new RendererListKey[MaxTrackedRendererLists];

        Camera expectedCamera;
        CommandBuffer beginBuffer, endBuffer;
        Shader[] fullscreenShaders;
        IntPtr activeCallback, activeData;
        int activeBeginEvent;
        int eligibleCount;
        bool matching;
        bool disposed;

        internal int PatchedMethodCount { get { return patched.Count; } }

        internal static D3D11VrsRenderGraphDraws TryCreate(PassTags passes)
        {
            try
            {
                var targets = DiscoverTargets(passes.Extended);
                return targets == null ? null : new D3D11VrsRenderGraphDraws(targets, null, passes);
            }
            catch (Exception) { return null; }
        }

        internal D3D11VrsRenderGraphDraws(Targets targets, ISrpHookBackend backend = null, PassTags tags = null)
        {
            if (targets == null || (targets.RendererListType != null && !targets.RendererListType.IsValueType))
                throw new NotSupportedException("No compatible RenderGraph RendererList type.");

            hookBackend = backend ?? new HarmonySrpHookBackend(Owner);
            passes = tags ?? new PassTags(false);

            try
            {
                if (targets.RendererListType != null) PatchRendererLists(targets);
                if (passes.Extended)
                {
                    PatchDraw(targets.HdrpPixelDeferred, nameof(BeforeDeferredLighting));
                    PatchDraw(targets.HdrpComputeAsPixelDeferred, nameof(BeforeDeferredLighting));
                    PatchFullscreenDraws();
                }
                if (patched.Count == 0) throw new NotSupportedException("No compatible SRP draws.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void PatchRendererLists(Targets targets)
        {
            var list = targets.RendererListType;
            EnsureKeyReader(list);
            if (!PatchCreate(targets.CreateFromParams, list, true) &&
                !PatchCreate(targets.CreateFromDesc, list, false))
                throw new NotSupportedException("No compatible CreateRendererList overload.");

            int count = PatchDraw(targets.CommandBufferDraw, nameof(BeforeCmdDraw), list)
                      + PatchDraw(targets.CoreUtilsDraw3, nameof(BeforeCoreUtils3), list)
                      + PatchDraw(targets.CoreUtilsDraw2, nameof(BeforeCoreUtils2), list)
                      + PatchDraw(targets.HdrpOpaqueDraw, nameof(BeforeHdrpOpaqueDraw), list)
                      + PatchDraw(targets.ContextDraw, nameof(BeforeCtxDraw), list);
            var raster = targets.RasterDraw?.DeclaringType;
            if (raster != null && !raster.IsValueType && EnsureRasterUnwrapper(raster))
                count += PatchDraw(targets.RasterDraw, nameof(BeforeRasterDraw), raster, list);
            if (count == 0) throw new NotSupportedException("No compatible DrawRendererList overload.");
        }

        // Shared by legacy DrawRenderers, RendererListParams and RendererListDesc.
        // Forward tags alone cannot distinguish transparent from opaque geometry.
        internal sealed class PassTags
        {
            readonly ShaderTagId[] opaque = Build(OpaqueShaderPassNames);
            readonly ShaderTagId[] transparent;
            internal bool Extended => transparent != null;

            internal PassTags(bool extended)
            {
                if (extended)
                    transparent = Build(new[] { "UniversalForward", "UniversalForwardOnly", "LightweightForward",
                        "Forward", "ForwardOnly", "TransparentBackface" });
            }

            static ShaderTagId[] Build(string[] names)
            {
                var tags = new ShaderTagId[names.Length];
                for (int i = 0; i < tags.Length; ++i) tags[i] = new ShaderTagId(names[i]);
                return tags;
            }

            internal ShaderTagId[] ForQueue(RenderQueueRange range)
            {
                if (range.lowerBound < 0 || range.upperBound < range.lowerBound) return null;
                if (range.upperBound <= RenderQueueRange.opaque.upperBound) return opaque;
                // URP uses the entire transparent range. Reject mixed and overlay-only lists.
                return range.lowerBound >= RenderQueueRange.transparent.lowerBound &&
                    range.lowerBound < 4000 && range.upperBound <= RenderQueueRange.transparent.upperBound
                    ? transparent : null;
            }
        }

        bool PatchCreate(MethodInfo target, Type list, bool fromParams)
        {
            if (target == null) return false;
            var args = target.GetParameters();
            if (args.Length != 1) return false;
            var input = args[0].ParameterType;
            if (input.IsByRef) input = input.GetElementType();
            else if (fromParams) return false;
            if (input == null || !input.IsValueType ||
                !(fromParams ? EnsureParamsChecker(input) : EnsureDescChecker(input))) return false;
            string name = fromParams ? nameof(AfterCreateParams) : nameof(AfterCreateDesc);
            PatchMethod(target, postfix: typeof(D3D11VrsRenderGraphDraws).GetMethod(name, AnyStatic)
                .MakeGenericMethod(input, list));
            return true;
        }

        int PatchDraw(MethodInfo target, string name, params Type[] types)
        {
            if (target == null) return 0;
            var hooks = typeof(D3D11VrsRenderGraphDraws);
            var prefix = hooks.GetMethod(name, AnyStatic);
            if (types.Length > 0) prefix = prefix.MakeGenericMethod(types);
            string after = name == nameof(BeforeCtxDraw) ? nameof(AfterCtxDraw) : nameof(AfterDraw);
            PatchMethod(target, prefix: prefix, finalizer: hooks.GetMethod(after, AnyStatic));
            return 1;
        }

        internal void Begin(Camera scene, CommandBuffer enable, CommandBuffer restore, IntPtr callback, int ticket, IntPtr data = default)
        {
            expectedCamera = scene;
            beginBuffer = enable;
            endBuffer = restore;
            activeCallback = callback;
            activeData = data;
            activeBeginEvent = ticket;
            eligibleCount = 0;
            matching = false;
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
            activeCallback = activeData = IntPtr.Zero;
            activeBeginEvent = 0;
            eligibleCount = 0;
            matching = false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            End();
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

        internal static bool IsEligibleSettings(
            ref DrawingSettings drawSettings,
            ref FilteringSettings filteringSettings,
            PassTags passes)
        {
            var range = filteringSettings.renderQueueRange;
            var tags = passes.ForQueue(range);
            if (tags == null) return false;
            for (int i = 0; i < DrawingSettings.maxShaderPasses; ++i)
            {
                var tag = drawSettings.GetShaderPassName(i);
                for (int j = 0; j < tags.Length; ++j)
                    if (tags[j].Equals(tag))
                        return true;
            }
            return false;
        }

        internal static bool IsEligibleDesc(
            RenderQueueRange range,
            ShaderTagId passName,
            ShaderTagId[] passNames,
            Camera descCamera,
            PassTags passes,
            Camera expectedCamera)
        {
            var tags = passes.ForQueue(range);
            if (tags == null) return false;
            if (expectedCamera != null && descCamera != null && !ReferenceEquals(descCamera, expectedCamera))
                return false;
            for (int j = 0; j < tags.Length; ++j)
                if (tags[j].Equals(passName))
                    return true;
            if (passNames != null)
            {
                for (int i = 0; i < passNames.Length; ++i)
                {
                    var tag = passNames[i];
                    for (int j = 0; j < tags.Length; ++j)
                        if (tags[j].Equals(tag))
                            return true;
                }
            }
            return false;
        }

        static void AfterCreateParams<TParams, TRendererList>(ref TParams __0, ref TRendererList __result)
            where TParams : struct
            where TRendererList : struct
        {
            var self = active;
            if (self == null || !self.matching) return;
            var check = ParamsAccessor<TParams>.IsEligible;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (check == null || read == null || !check(ref __0, self.passes)) return;
            self.TrackEligible(read(ref __result));
        }

        static void AfterCreateDesc<TDesc, TRendererList>(ref TDesc __0, ref TRendererList __result)
            where TDesc : struct
            where TRendererList : struct
        {
            var self = active;
            if (self == null || !self.matching) return;
            var check = DescAccessor<TDesc>.IsEligible;
            var read = RendererListAccessor<TRendererList>.ReadKey;
            if (check == null || read == null || !check(ref __0, self.passes, self.expectedCamera)) return;
            self.TrackEligible(read(ref __result));
        }

        static D3D11VrsRenderGraphDraws Eligible<T>(ref T list) where T : struct
        {
            var self = active;
            if (self == null || !self.matching || D3D11VrsDrawScope.Inside) return null;
            var read = RendererListAccessor<T>.ReadKey;
            return read != null && self.IsEligible(read(ref list)) ? self : null;
        }

        D3D11VrsDrawScope BeginDraw(CommandBuffer cmd) =>
            D3D11VrsDrawScope.Begin(cmd, activeCallback, activeBeginEvent, activeData);

        // Harmony argument indices vary across Unity and HDRP wrappers.
        static void BeforeCmdDraw<T>(CommandBuffer __instance, ref T __0, out D3D11VrsDrawScope __state) where T : struct
            => __state = Eligible(ref __0)?.BeginDraw(__instance) ?? default;

        static void BeforeCoreUtils3<T>(CommandBuffer __1, ref T __2, out D3D11VrsDrawScope __state) where T : struct
            => __state = Eligible(ref __2)?.BeginDraw(__1) ?? default;

        static void BeforeCoreUtils2<T>(CommandBuffer __0, ref T __1, out D3D11VrsDrawScope __state) where T : struct
            => __state = Eligible(ref __1)?.BeginDraw(__0) ?? default;

        static void BeforeHdrpOpaqueDraw<T>(CommandBuffer __1, ref T __3, out D3D11VrsDrawScope __state) where T : struct
            => __state = Eligible(ref __3)?.BeginDraw(__1) ?? default;

        static void BeforeRasterDraw<TRaster, T>(TRaster __instance, ref T __0, out D3D11VrsDrawScope __state)
            where TRaster : class where T : struct
        {
            var self = Eligible(ref __0);
            var unwrap = RasterAccessor<TRaster>.Unwrap;
            __state = self != null && __instance != null && unwrap != null
                ? self.BeginDraw(unwrap(__instance)) : default;
        }

        static void BeforeCtxDraw<T>(ref ScriptableRenderContext __instance, ref T __0, out D3D11VrsDrawScope __state)
            where T : struct
        {
            var self = Eligible(ref __0);
            __state = self == null ? default : D3D11VrsDrawScope.Begin(ref __instance, self.beginBuffer, self.endBuffer);
        }

        static void AfterCtxDraw(ref ScriptableRenderContext __instance, D3D11VrsDrawScope __state)
            => __state.Restore(ref __instance);

        static void BeforeDeferredLighting(CommandBuffer __2, out D3D11VrsDrawScope __state)
            => __state = active != null && active.matching ? active.BeginDraw(__2) : default;

        // CoreUtils, HDUtils and URP Blitter eventually record these commands.
        // Cache shader identities once. Reading shader.name on every draw allocates,
        // and a blanket blit hook would also shade UI, depth copies and final resolves.
        void PatchFullscreenDraws()
        {
            var names = new[] {
                "Hidden/Universal Render Pipeline/UberPost", "Hidden/Universal Render Pipeline/FinalPost",
                "Hidden/Universal Render Pipeline/Bloom", "Hidden/Universal Render Pipeline/TemporalAA",
                "Hidden/Universal Render Pipeline/GaussianDepthOfField",
                "Hidden/Universal Render Pipeline/BokehDepthOfField",
                "Hidden/Universal Render Pipeline/CameraMotionBlur",
                "Hidden/Universal Render Pipeline/PaniniProjection",
                "Hidden/Universal Render Pipeline/SubpixelMorphologicalAntialiasing",
                "Hidden/HDRP/TemporalAntialiasing", "Hidden/HDRP/FinalPass",
                "Hidden/HDRP/Deferred", "Hidden/HDRP/DeferredTile",
                "Hidden/PostProcessing/SubpixelMorphologicalAntialiasing"
            };
            fullscreenShaders = new Shader[names.Length];
            for (int i = 0; i < names.Length; ++i) fullscreenShaders[i] = Shader.Find(names[i]);
            foreach (var method in typeof(CommandBuffer).GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                int index = method.Name == "DrawProcedural" ? 1 :
                    method.Name == "DrawMesh" || method.Name == "Blit" ? 2 : -1;
                if (index < 0 || method.GetMethodBody() == null) continue;
                var args = method.GetParameters();
                if (args.Length <= index || args[index].ParameterType != typeof(Material)) continue;
                PatchDraw(method, index == 1 ? nameof(BeforeProcedural) : nameof(BeforeMeshOrBlit));
            }
        }

        static void BeforeProcedural(CommandBuffer __instance, Material __1, out D3D11VrsDrawScope __state)
            => __state = BeginFullscreen(__instance, __1);

        static void BeforeMeshOrBlit(CommandBuffer __instance, Material __2, out D3D11VrsDrawScope __state)
            => __state = BeginFullscreen(__instance, __2);

        static D3D11VrsDrawScope BeginFullscreen(CommandBuffer cmd, Material material)
        {
            var self = active;
            if (self == null || !self.matching || self.fullscreenShaders == null ||
                D3D11VrsDrawScope.Inside || !material) return default;
            var shader = material.shader;
            if (shader)
                for (int i = 0; i < self.fullscreenShaders.Length; ++i)
                    if (ReferenceEquals(shader, self.fullscreenShaders[i])) return self.BeginDraw(cmd);
            return default;
        }

        static void AfterDraw(D3D11VrsDrawScope __state) => __state.Restore();

        static Targets DiscoverTargets(bool extended)
        {
            var cmdDraw = FindDrawMethod(typeof(CommandBuffer), "DrawRendererList", 1, 0);
            var ctxDraw = FindDrawMethod(typeof(ScriptableRenderContext), "DrawRendererList", 1, 0);
            Type rendererListType = null;
            if (cmdDraw != null) rendererListType = cmdDraw.GetParameters()[0].ParameterType;
            else if (ctxDraw != null) rendererListType = ctxDraw.GetParameters()[0].ParameterType;
            if (rendererListType == null && !extended) return null;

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
            if (createParams == null && createDesc == null) rendererListType = null;

            var targets = new Targets
            {
                CreateFromParams = createParams,
                CreateFromDesc = createDesc,
                CommandBufferDraw = cmdDraw,
                ContextDraw = ctxDraw,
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
            if (rasterCmd != null && rendererListType != null)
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

            var dm = SrpReflection.NewMethod(typeof(KeyReader<TRendererList>), "UgevrReadRendererListKey");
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
            if (ParamsAccessor<TParams>.IsEligible != null) return true;
            var t = typeof(TParams);
            var fDraw = t.GetField("drawSettings", AnyInstance);
            var fFilter = t.GetField("filteringSettings", AnyInstance);
            if (fDraw == null || fDraw.FieldType != typeof(DrawingSettings) ||
                fFilter == null || fFilter.FieldType != typeof(FilteringSettings))
                return false;

            var dm = SrpReflection.NewMethod(typeof(ParamsPassChecker<TParams>), "UgevrIsEligibleParams");
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, fDraw);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, fFilter);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(D3D11VrsRenderGraphDraws).GetMethod("IsEligibleSettings", AnyStatic));
            il.Emit(OpCodes.Ret);

            ParamsAccessor<TParams>.IsEligible =
                (ParamsPassChecker<TParams>)dm.CreateDelegate(typeof(ParamsPassChecker<TParams>));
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
            if (DescAccessor<TDesc>.IsEligible != null) return true;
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

            var dm = SrpReflection.NewMethod(typeof(DescPassChecker<TDesc>), "UgevrIsEligibleDesc");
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
            il.Emit(OpCodes.Call, typeof(D3D11VrsRenderGraphDraws).GetMethod("IsEligibleDesc", AnyStatic));
            il.Emit(OpCodes.Ret);

            DescAccessor<TDesc>.IsEligible =
                (DescPassChecker<TDesc>)dm.CreateDelegate(typeof(DescPassChecker<TDesc>));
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

            var dm = SrpReflection.NewMethod(typeof(RasterUnwrapper<TRaster>), "UgevrUnwrapRasterCommandBuffer");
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
