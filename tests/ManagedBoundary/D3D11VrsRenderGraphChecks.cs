using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering
{
    public struct ShaderTagId : IEquatable<ShaderTagId>
    {
        public static readonly ShaderTagId none = default(ShaderTagId);
        readonly int id;

        public ShaderTagId(string name)
        {
            id = string.IsNullOrEmpty(name) ? 0 : StringComparer.Ordinal.GetHashCode(name);
        }

        public bool Equals(ShaderTagId other) { return id == other.id; }
        public override bool Equals(object obj) { return obj is ShaderTagId && Equals((ShaderTagId)obj); }
        public override int GetHashCode() { return id; }
    }

    public struct RenderQueueRange
    {
        public int lowerBound;
        public int upperBound;
        public static RenderQueueRange opaque { get { return new RenderQueueRange { lowerBound = 0, upperBound = 2500 }; } }
        public static RenderQueueRange transparent { get { return new RenderQueueRange { lowerBound = 2501, upperBound = 5000 }; } }
        public static RenderQueueRange all { get { return new RenderQueueRange { lowerBound = 0, upperBound = 5000 }; } }
    }

    public struct DrawingSettings
    {
        public static readonly int maxShaderPasses = 4;
        ShaderTagId pass0, pass1, pass2, pass3;

        public ShaderTagId GetShaderPassName(int index)
        {
            switch (index)
            {
                case 0: return pass0;
                case 1: return pass1;
                case 2: return pass2;
                case 3: return pass3;
                default: return ShaderTagId.none;
            }
        }

        public void SetShaderPassName(int index, ShaderTagId shaderPassName)
        {
            switch (index)
            {
                case 0: pass0 = shaderPassName; break;
                case 1: pass1 = shaderPassName; break;
                case 2: pass2 = shaderPassName; break;
                case 3: pass3 = shaderPassName; break;
            }
        }
    }

    public struct FilteringSettings
    {
        public RenderQueueRange renderQueueRange;
    }

    public struct ScriptableRenderContext
    {
        internal int ExecutedBuffers;
        public void ExecuteCommandBuffer(CommandBuffer buffer) { ++ExecutedBuffers; }
    }

    public partial class CommandBuffer
    {
        internal const int EventDraw = -100;
        internal const int EventDeferred = -200;

        internal int[] RecordedEvents;
        internal IntPtr[] RecordedCallbacks;
        internal int RecordedCount;
        internal static Action<CommandBuffer, IntPtr, int> IssueObserver;

        internal void ResetTrace(int capacity)
        {
            if (RecordedEvents == null || RecordedEvents.Length < capacity)
            {
                RecordedEvents = new int[capacity];
                RecordedCallbacks = new IntPtr[capacity];
            }
            RecordedCount = 0;
        }

        internal void RecordMarker(int marker)
        {
            if (RecordedEvents != null && RecordedCount < RecordedEvents.Length)
            {
                RecordedCallbacks[RecordedCount] = IntPtr.Zero;
                RecordedEvents[RecordedCount] = marker;
                ++RecordedCount;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void IssuePluginEvent(IntPtr callback, int eventID)
        {
            Callback = callback;
            EventId = eventID;
            var observer = IssueObserver;
            if (observer != null) observer(this, callback, eventID);
            if (RecordedEvents != null && RecordedCount < RecordedEvents.Length)
            {
                RecordedCallbacks[RecordedCount] = callback;
                RecordedEvents[RecordedCount] = eventID;
                ++RecordedCount;
            }
        }
    }
}

static class D3D11VrsRenderGraphChecks
{
    struct RendererList2022
    {
        internal UIntPtr context;
        internal uint index;
        internal uint frame;
        internal uint type;
    }

    struct RendererListParams2022
    {
        public DrawingSettings drawSettings;
        public FilteringSettings filteringSettings;
    }

    struct FakeFrameSettings { public bool OpaqueEnabled; }

    struct RendererListUnity6
    {
        internal UIntPtr context;
        internal uint index;
        internal uint frame;
        internal uint type;
        internal uint contextID;
    }

    struct RendererListDescLegacy
    {
        public RenderQueueRange renderQueueRange;
        internal ShaderTagId passName;
        internal ShaderTagId[] passNames;
        internal Camera camera;
    }

    class FakeBaseCommandBuffer
    {
        internal CommandBuffer m_WrappedCommandBuffer;
    }

    sealed class FakeRasterCommandBuffer : FakeBaseCommandBuffer
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void DrawRendererList(RendererListUnity6 list)
        {
            m_WrappedCommandBuffer.RecordMarker(CommandBuffer.EventDraw);
        }
    }

    sealed class FakeRenderGraphHost2022
    {
        uint nextIndex;
        internal static bool ThrowOnNextDraw;
        internal static bool ThrowOnNextDeferred;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public RendererList2022 CreateRendererList(ref RendererListParams2022 parameters)
        {
            return new RendererList2022
            {
                context = new UIntPtr(0x1234),
                index = ++nextIndex,
                frame = 7,
                type = 1
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void CmdDrawRendererList(CommandBuffer cmd, RendererList2022 list)
        {
            cmd.RecordMarker(CommandBuffer.EventDraw);
            if (ThrowOnNextDraw)
            {
                ThrowOnNextDraw = false;
                throw new InvalidOperationException("simulated mid-draw failure");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void CoreUtilsDraw3(ScriptableRenderContext ctx, CommandBuffer cmd, RendererList2022 list)
        {
            CmdDrawRendererList(cmd, list);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void HdrpDrawOpaque(ref ScriptableRenderContext ctx, CommandBuffer cmd,
            ref FakeFrameSettings settings, RendererList2022 list)
        {
            if (!settings.OpaqueEnabled) return;
            CoreUtilsDraw3(ctx, cmd, list);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RenderPixelDeferredLighting(object passData, object targets, CommandBuffer cmd)
        {
            cmd.RecordMarker(CommandBuffer.EventDeferred);
            if (ThrowOnNextDeferred)
            {
                ThrowOnNextDeferred = false;
                throw new InvalidOperationException("simulated deferred failure");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RenderComputeAsPixelDeferredLighting(object passData, object targets, CommandBuffer cmd)
        {
            cmd.RecordMarker(CommandBuffer.EventDeferred);
        }
    }

    sealed class FakeUnity6Host
    {
        uint nextIndex;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public RendererListUnity6 CreateRendererList(ref RendererListParams2022 parameters)
        {
            return new RendererListUnity6
            {
                context = new UIntPtr(0x5678),
                index = ++nextIndex,
                frame = 11,
                type = 2,
                contextID = 99
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public RendererListUnity6 CreateRendererListDesc(RendererListDescLegacy desc)
        {
            return new RendererListUnity6
            {
                context = new UIntPtr(0x9abc),
                index = ++nextIndex,
                frame = 12,
                type = 3,
                contextID = 100
            };
        }
    }

    // Zero-allocation test ISrpHookBackend for .NET 10 ManagedBoundary:
    // Validates every Harmony parameter binding (__instance, __0..__3, __result, __state)
    // against the target MethodInfo and binds strongly-typed delegates to the exact production
    // closed-generic Prefix, Postfix, and Finalizer methods without invoking MonoMod 21.x.
    delegate void PostfixCreateParams<TParams, TRl>(ref TParams p, ref TRl result);
    delegate void PrefixDrawCmd<TRl>(CommandBuffer cmd, ref TRl rl, out bool state);
    delegate void FinalizerDrawCmd(CommandBuffer cmd, bool state);
    delegate void PrefixRasterDraw<TRaster, TRl>(TRaster raster, ref TRl rl, out CommandBuffer state);
    delegate void FinalizerRasterDraw(CommandBuffer state);
    delegate void PrefixDeferred(CommandBuffer cmd, out bool state);

    sealed class TestHookBackend : ISrpHookBackend
    {
        internal sealed class Hook
        {
            public MethodInfo Target, Prefix, Postfix, Finalizer;
            public Delegate PrefixDel, PostfixDel, FinalizerDel;
        }

        readonly Dictionary<MethodInfo, Hook> hooks = new Dictionary<MethodInfo, Hook>();
        public int ActiveCount { get { return hooks.Count; } }

        public bool IsPatched(MethodInfo target) { return target != null && hooks.ContainsKey(target); }

        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            if (target == null) throw new ArgumentNullException("target");
            ValidateHarmonyBindings(target, prefix, false);
            ValidateHarmonyBindings(target, postfix, false);
            ValidateHarmonyBindings(target, finalizer, true);

            var hook = new Hook { Target = target, Prefix = prefix, Postfix = postfix, Finalizer = finalizer };
            if (prefix != null) hook.PrefixDel = BindDelegate(prefix);
            if (postfix != null) hook.PostfixDel = BindDelegate(postfix);
            if (finalizer != null) hook.FinalizerDel = BindDelegate(finalizer);
            hooks[target] = hook;

            if (target == typeof(CommandBuffer).GetMethod("IssuePluginEvent", new[] { typeof(IntPtr), typeof(int) }) &&
                hook.PrefixDel is Action<CommandBuffer, IntPtr, int> obs)
            {
                CommandBuffer.IssueObserver = obs;
            }
        }

        public void Unpatch(MethodInfo target)
        {
            if (target == null) return;
            hooks.Remove(target);
            if (target == typeof(CommandBuffer).GetMethod("IssuePluginEvent", new[] { typeof(IntPtr), typeof(int) }))
                CommandBuffer.IssueObserver = null;
        }

        static void ValidateHarmonyBindings(MethodInfo target, MethodInfo patch, bool isFinalizer)
        {
            if (patch == null) return;
            var targetParams = target.GetParameters();
            foreach (var p in patch.GetParameters())
            {
                if (p.Name == "__instance")
                {
                    if (target.IsStatic) throw new InvalidOperationException("Static target cannot bind __instance: " + target.Name);
                    var expected = target.DeclaringType.IsValueType ? target.DeclaringType.MakeByRefType() : target.DeclaringType;
                    if (p.ParameterType != expected && p.ParameterType != target.DeclaringType)
                        throw new InvalidOperationException("__instance type mismatch on " + target.Name);
                }
                else if (p.Name == "__result")
                {
                    var expected = target.ReturnType.MakeByRefType();
                    if (p.ParameterType != expected && p.ParameterType != target.ReturnType)
                        throw new InvalidOperationException("__result type mismatch on " + target.Name);
                }
                else if (p.Name == "__state")
                {
                    if (isFinalizer && p.IsOut)
                        throw new InvalidOperationException("Finalizer __state must not be out on " + target.Name);
                }
                else if (p.Name.StartsWith("__", StringComparison.Ordinal))
                {
                    int idx = int.Parse(p.Name.Substring(2));
                    if (idx < 0 || idx >= targetParams.Length)
                        throw new InvalidOperationException("Out-of-range param " + p.Name + " on " + target.Name);
                    var tp = targetParams[idx].ParameterType;
                    var tpElem = tp.IsByRef ? tp.GetElementType() : tp;
                    var ppElem = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                    if (tpElem != ppElem)
                        throw new InvalidOperationException("Param " + p.Name + " mismatch on " + target.Name + ": " + tp + " vs " + p.ParameterType);
                }
            }
        }

        static Delegate BindDelegate(MethodInfo method)
        {
            var ps = method.GetParameters();
            if (ps.Length == 3 && ps[0].ParameterType == typeof(CommandBuffer) &&
                ps[1].ParameterType == typeof(IntPtr) && ps[2].ParameterType == typeof(int))
                return Delegate.CreateDelegate(typeof(Action<CommandBuffer, IntPtr, int>), method);

            if (ps.Length == 2 && ps[0].ParameterType.IsByRef && ps[1].ParameterType.IsByRef)
            {
                var delType = typeof(PostfixCreateParams<,>).MakeGenericType(
                    ps[0].ParameterType.GetElementType(), ps[1].ParameterType.GetElementType());
                return Delegate.CreateDelegate(delType, method);
            }
            if (ps.Length == 3 && ps[0].ParameterType == typeof(CommandBuffer) &&
                ps[1].ParameterType.IsByRef && ps[2].ParameterType == typeof(bool).MakeByRefType())
            {
                var delType = typeof(PrefixDrawCmd<>).MakeGenericType(ps[1].ParameterType.GetElementType());
                return Delegate.CreateDelegate(delType, method);
            }
            if (ps.Length == 2 && ps[0].ParameterType == typeof(CommandBuffer) && ps[1].ParameterType == typeof(bool))
                return Delegate.CreateDelegate(typeof(FinalizerDrawCmd), method);

            if (ps.Length == 2 && ps[0].ParameterType == typeof(CommandBuffer) && ps[1].ParameterType == typeof(bool).MakeByRefType())
                return Delegate.CreateDelegate(typeof(PrefixDeferred), method);

            if (ps.Length == 3 && !ps[0].ParameterType.IsValueType &&
                ps[1].ParameterType.IsByRef && ps[2].ParameterType == typeof(CommandBuffer).MakeByRefType())
            {
                var delType = typeof(PrefixRasterDraw<,>).MakeGenericType(
                    ps[0].ParameterType, ps[1].ParameterType.GetElementType());
                return Delegate.CreateDelegate(delType, method);
            }
            if (ps.Length == 1 && ps[0].ParameterType == typeof(CommandBuffer))
                return Delegate.CreateDelegate(typeof(FinalizerRasterDraw), method);

            throw new NotSupportedException("Unsupported test delegate binding: " + method);
        }

        public TRl InvokeCreate<TParams, TRl>(MethodInfo target, ref TParams p, Func<TParams, TRl> body)
        {
            var result = body(p);
            Hook h;
            if (hooks.TryGetValue(target, out h) && h.PostfixDel is PostfixCreateParams<TParams, TRl> post)
                post(ref p, ref result);
            return result;
        }

        public void InvokeCmdDraw<TRl>(MethodInfo target, CommandBuffer cmd, TRl rl, Action body)
        {
            Hook h;
            hooks.TryGetValue(target, out h);
            bool state = false;
            var pre = h != null ? h.PrefixDel as PrefixDrawCmd<TRl> : null;
            var fin = h != null ? h.FinalizerDel as FinalizerDrawCmd : null;
            if (pre != null) pre(cmd, ref rl, out state);
            try { body(); }
            finally { if (fin != null) fin(cmd, state); }
        }

        public void InvokeCmdDrawZeroAlloc(MethodInfo target, CommandBuffer cmd, RendererList2022 rl,
            Action<CommandBuffer, RendererList2022> body)
        {
            Hook h;
            hooks.TryGetValue(target, out h);
            bool state = false;
            var pre = h != null ? h.PrefixDel as PrefixDrawCmd<RendererList2022> : null;
            var fin = h != null ? h.FinalizerDel as FinalizerDrawCmd : null;
            if (pre != null) pre(cmd, ref rl, out state);
            try { body(cmd, rl); }
            finally { if (fin != null) fin(cmd, state); }
        }

        public void InvokeDeferredZeroAlloc(MethodInfo target, CommandBuffer cmd, Action<CommandBuffer> body)
        {
            Hook h;
            hooks.TryGetValue(target, out h);
            bool state = false;
            var pre = h != null ? h.PrefixDel as PrefixDeferred : null;
            var fin = h != null ? h.FinalizerDel as FinalizerDrawCmd : null;
            if (pre != null) pre(cmd, out state);
            try { body(cmd); }
            finally { if (fin != null) fin(cmd, state); }
        }

        public void InvokeRasterDraw<TRaster, TRl>(MethodInfo target, TRaster raster, TRl rl, Action<TRaster, TRl> body)
        {
            Hook h;
            hooks.TryGetValue(target, out h);
            CommandBuffer state = null;
            var pre = h != null ? h.PrefixDel as PrefixRasterDraw<TRaster, TRl> : null;
            var fin = h != null ? h.FinalizerDel as FinalizerRasterDraw : null;
            if (pre != null) pre(raster, ref rl, out state);
            try { body(raster, rl); }
            finally { if (fin != null) fin(state); }
        }
    }

    static RendererListParams2022 MakeParams(RenderQueueRange range, params string[] tags)
    {
        var draw = new DrawingSettings();
        for (int i = 0; i < tags.Length && i < DrawingSettings.maxShaderPasses; ++i)
            draw.SetShaderPassName(i, new ShaderTagId(tags[i]));
        return new RendererListParams2022
        {
            drawSettings = draw,
            filteringSettings = new FilteringSettings { renderQueueRange = range }
        };
    }

    static bool SequenceEquals(CommandBuffer cmd, params int[] expected)
    {
        if (cmd.RecordedCount != expected.Length) return false;
        for (int i = 0; i < expected.Length; ++i)
            if (cmd.RecordedEvents[i] != expected[i]) return false;
        return true;
    }

    static D3D11VrsRenderGraphDraws.Targets BuildHdrp14Targets()
    {
        return new D3D11VrsRenderGraphDraws.Targets
        {
            CreateFromParams = typeof(FakeRenderGraphHost2022).GetMethod("CreateRendererList"),
            CoreUtilsDraw2 = typeof(FakeRenderGraphHost2022).GetMethod("CmdDrawRendererList"),
            CoreUtilsDraw3 = typeof(FakeRenderGraphHost2022).GetMethod("CoreUtilsDraw3"),
            HdrpOpaqueDraw = typeof(FakeRenderGraphHost2022).GetMethod("HdrpDrawOpaque"),
            IssuePluginEvent = typeof(CommandBuffer).GetMethod("IssuePluginEvent", new[] { typeof(IntPtr), typeof(int) }),
            HdrpPixelDeferred = typeof(FakeRenderGraphHost2022).GetMethod("RenderPixelDeferredLighting"),
            HdrpComputeAsPixelDeferred = typeof(FakeRenderGraphHost2022).GetMethod("RenderComputeAsPixelDeferredLighting"),
            RendererListType = typeof(RendererList2022)
        };
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Fail-closed on Unity 2019.4 / environments without DrawRendererList.
        check(D3D11VrsRenderGraphDraws.TryCreate() == null,
            "TryCreate fails closed with null when DrawRendererList is absent (Unity 2019.4 safety)");

        // 2. HDRP 14 (Unity 2022.3) GBuffer + ForwardOpaque + DeferredLighting + exclusions + exceptions + ticket observer.
        var backend = new TestHookBackend();
        var host2022 = new FakeRenderGraphHost2022();
        var targets2022 = BuildHdrp14Targets();
        var sceneCam = new Camera();
        var beginBuf = new CommandBuffer { name = "UGEVR VRS opaque" };
        var endBuf = new CommandBuffer { name = "UGEVR VRS restore" };
        var rgCmd = new CommandBuffer { name = "RenderGraph" };
        var ctx = new ScriptableRenderContext();
        var frameSettings = new FakeFrameSettings { OpaqueEnabled = true };
        var cbPtr = new IntPtr(0x7001);

        // Pre-bound zero-alloc actions simulating nested HdrpDrawOpaque -> CoreUtilsDraw3 -> CmdDrawRendererList.
        Action<CommandBuffer, RendererList2022> cmdDrawBody = FakeRenderGraphHost2022.CmdDrawRendererList;
        Action<CommandBuffer, RendererList2022> core3Body = (c, rl) =>
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw2, c, rl, cmdDrawBody);
        Action<CommandBuffer, RendererList2022> hdrpOpaqueBody = (c, rl) =>
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, c, rl, core3Body);
        Action<CommandBuffer> pixelDeferredBody = c => FakeRenderGraphHost2022.RenderPixelDeferredLighting(null, null, c);
        Action<CommandBuffer> computeAsPixelDeferredBody = c => FakeRenderGraphHost2022.RenderComputeAsPixelDeferredLighting(null, null, c);
        Func<RendererListParams2022, RendererList2022> createBody2022 = p => host2022.CreateRendererList(ref p);

        var draws = new D3D11VrsRenderGraphDraws(targets2022, backend);
        try
        {
            check(draws.PatchedMethodCount == 7 && backend.ActiveCount == 7,
                "All HDRP 14 RenderGraph targets patched");

            // Eye 0 via 5-arg Begin (direct callback + ticket from D3D11VrsCamera -> D3D11VrsSrpDraws):
            // brackets immediately on Eye 0 without skipping the first eye.
            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 6);
            draws.SetMatching(true);
            var pGbuf = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "GBuffer");
            var rlGbuf0 = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf0, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, 6, CommandBuffer.EventDraw, 7),
                "Eye 0 with direct callback + ticket brackets immediately without skipping first eye");
            draws.End();

            // 3-arg Begin without an observed IssuePluginEvent still stays a safe no-op (never emits bad ticket).
            draws.Begin(sceneCam, beginBuf, endBuf);
            draws.SetMatching(true);
            var rlGbufNoTicket = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, rlGbufNoTicket, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw),
                "3-arg Begin without observed ticket safely skips bracketing");
            draws.End();

            // Eye 1: simulate D3D11VrsCamera emitting IssuePluginEvent(cb, 8) and (cb, 9) before Begin.
            beginBuf.IssuePluginEvent(cbPtr, 8);
            endBuf.IssuePluginEvent(cbPtr, 9);
            draws.Begin(sceneCam, beginBuf, endBuf);
            draws.SetMatching(true);

            var rlGbuf = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            var pFwd = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "SRPDefaultUnlit", "ForwardOnly");
            var rlFwd = backend.InvokeCreate(targets2022.CreateFromParams, ref pFwd, createBody2022);
            var pDepth = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "DepthOnly", "DepthForwardOnly");
            var rlDepth = backend.InvokeCreate(targets2022.CreateFromParams, ref pDepth, createBody2022);
            var pMotion = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "MotionVectors");
            var rlMotion = backend.InvokeCreate(targets2022.CreateFromParams, ref pMotion, createBody2022);
            var pShadow = MakeParams(new RenderQueueRange { lowerBound = 0, upperBound = 2500 }, "ShadowCaster");
            var rlShadow = backend.InvokeCreate(targets2022.CreateFromParams, ref pShadow, createBody2022);
            var pDecal = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "DBufferMesh");
            var rlDecal = backend.InvokeCreate(targets2022.CreateFromParams, ref pDecal, createBody2022);
            var pTrans = MakeParams(new RenderQueueRange { lowerBound = 2900, upperBound = 3100 }, "Forward");
            var rlTrans = backend.InvokeCreate(targets2022.CreateFromParams, ref pTrans, createBody2022);
            var pAfterPost = MakeParams(new RenderQueueRange { lowerBound = 2501, upperBound = 2510 }, "Forward");
            var rlAfterPost = backend.InvokeCreate(targets2022.CreateFromParams, ref pAfterPost, createBody2022);
            var pUi = MakeParams(new RenderQueueRange { lowerBound = 4000, upperBound = 5000 }, "UniversalForward");
            var rlUi = backend.InvokeCreate(targets2022.CreateFromParams, ref pUi, createBody2022);
            var rlUnregisteredShadow = new RendererList2022 { context = new UIntPtr(0x1234), index = 999, frame = 7, type = 2 };

            // Opaque GBuffer via stacked HdrpDrawOpaque -> CoreUtilsDraw3 -> CmdDrawRendererList: single bracket!
            rgCmd.ResetTrace(64);
            backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9) &&
                rgCmd.RecordedCallbacks[0] == cbPtr && rgCmd.RecordedCallbacks[2] == cbPtr,
                "Opaque GBuffer draw is bracketed once across nested HDRP/CoreUtils/CommandBuffer hooks");

            // ForwardOpaque + PixelDeferredLighting + ComputeAsPixelDeferredLighting in the same eye.
            rgCmd.ResetTrace(64);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlFwd, core3Body);
            backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            backend.InvokeDeferredZeroAlloc(targets2022.HdrpComputeAsPixelDeferred, rgCmd, computeAsPixelDeferredBody);
            check(SequenceEquals(rgCmd,
                8, CommandBuffer.EventDraw, 9,
                8, CommandBuffer.EventDeferred, 9,
                8, CommandBuffer.EventDeferred, 9),
                "ForwardOpaque and pixel DeferredLighting passes are each bracketed with enable/restore");

            // Excluded passes: depth, motion vectors, shadow, decal, transparent, after-post, UI, unregistered shadow.
            rgCmd.ResetTrace(64);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlDepth, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlMotion, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlShadow, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlDecal, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlTrans, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlAfterPost, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlUi, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw2, rgCmd, rlUnregisteredShadow, cmdDrawBody);
            check(SequenceEquals(rgCmd,
                CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDraw,
                CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDraw),
                "Shadow, depth, motion vectors, decals, transparent, after-post, and UI passes are never bracketed");

            // Nested foreign camera: creation and draw suppressed, then main camera resumes.
            draws.SetMatching(false);
            var rlForeignOpaque = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlForeignOpaque, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlGbuf, core3Body);
            backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDeferred),
                "Nested foreign camera never registers or brackets opaque or deferred passes");

            draws.SetMatching(true);
            rgCmd.ResetTrace(32);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlForeignOpaque, core3Body);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlGbuf, core3Body);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw, 8, CommandBuffer.EventDraw, 9),
                "Foreign camera RendererList stays ineligible after returning to scene camera while scene list resumes");

            // Mid-draw exception still emits restore via Finalizer and keeps subsequent draws working.
            rgCmd.ResetTrace(32);
            FakeRenderGraphHost2022.ThrowOnNextDraw = true;
            bool threwDraw = false;
            try { backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf, hdrpOpaqueBody); }
            catch (InvalidOperationException) { threwDraw = true; }
            check(threwDraw && SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9),
                "Mid-draw exception still emits restore via Finalizer");

            // Mid-deferred-lighting exception still emits restore via Finalizer.
            rgCmd.ResetTrace(32);
            FakeRenderGraphHost2022.ThrowOnNextDeferred = true;
            bool threwDeferred = false;
            try { backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody); }
            catch (InvalidOperationException) { threwDeferred = true; }
            check(threwDeferred && SequenceEquals(rgCmd, 8, CommandBuffer.EventDeferred, 9),
                "Mid-deferred exception still emits restore via Finalizer");

            // Subsequent draw after exceptions still brackets cleanly (inside flag was cleared).
            rgCmd.ResetTrace(32);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlFwd, core3Body);
            check(SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9),
                "State recovers cleanly after mid-draw exceptions");

            draws.End();

            // Stale ticket cannot replay if IssuePluginEvent is not called before next Begin.
            draws.Begin(sceneCam, beginBuf, endBuf);
            draws.SetMatching(true);
            var rlStale = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(16);
            backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, rlStale, core3Body);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw),
                "Stale ticket from previous eye is never replayed");
            draws.End();

            // 3. Steady-state 0 B allocation check across 1000 eye cycles.
            rgCmd.ResetTrace(64);
            for (int w = 0; w < 5; ++w)
            {
                beginBuf.IssuePluginEvent(cbPtr, 12);
                endBuf.IssuePluginEvent(cbPtr, 13);
                draws.Begin(sceneCam, beginBuf, endBuf);
                draws.SetMatching(true);
                var g = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
                var d = backend.InvokeCreate(targets2022.CreateFromParams, ref pDepth, createBody2022);
                var t = backend.InvokeCreate(targets2022.CreateFromParams, ref pTrans, createBody2022);
                rgCmd.RecordedCount = 0;
                backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, g, hdrpOpaqueBody);
                backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, d, core3Body);
                backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, t, core3Body);
                backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
                draws.End();
            }
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
            {
                beginBuf.IssuePluginEvent(cbPtr, 16);
                endBuf.IssuePluginEvent(cbPtr, 17);
                draws.Begin(sceneCam, beginBuf, endBuf);
                draws.SetMatching(true);
                var g = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
                var d = backend.InvokeCreate(targets2022.CreateFromParams, ref pDepth, createBody2022);
                var t = backend.InvokeCreate(targets2022.CreateFromParams, ref pTrans, createBody2022);
                rgCmd.RecordedCount = 0;
                backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, g, hdrpOpaqueBody);
                backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, d, core3Body);
                backend.InvokeCmdDrawZeroAlloc(targets2022.CoreUtilsDraw3, rgCmd, t, core3Body);
                backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
                draws.End();
            }
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            check(allocAfter == allocBefore &&
                SequenceEquals(rgCmd, 16, CommandBuffer.EventDraw, 17, CommandBuffer.EventDraw, CommandBuffer.EventDraw, 16, CommandBuffer.EventDeferred, 17),
                "RenderGraph VRS bracketing has 0 B steady-state allocations (delta=" + (allocAfter - allocBefore) + ")");
        }
        finally
        {
            draws.Dispose();
        }

        // 4. Clean unpatch verification on Dispose().
        check(backend.ActiveCount == 0 && CommandBuffer.IssueObserver == null && draws.PatchedMethodCount == 0,
            "Dispose unpatches every RenderGraph target cleanly");
        rgCmd.ResetTrace(16);
        var pPost = MakeParams(RenderQueueRange.opaque, "GBuffer");
        var rlPost = backend.InvokeCreate(targets2022.CreateFromParams, ref pPost, createBody2022);
        backend.InvokeCmdDrawZeroAlloc(targets2022.HdrpOpaqueDraw, rgCmd, rlPost, hdrpOpaqueBody);
        backend.InvokeDeferredZeroAlloc(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
        check(SequenceEquals(rgCmd, CommandBuffer.EventDraw, CommandBuffer.EventDeferred),
            "Unpatched methods emit zero VRS events after Dispose");

        // 5. Unity 6 URP 17 RasterCommandBuffer + contextID layout test.
        var u6Backend = new TestHookBackend();
        var u6Host = new FakeUnity6Host();
        var u6Targets = new D3D11VrsRenderGraphDraws.Targets
        {
            CreateFromParams = typeof(FakeUnity6Host).GetMethod("CreateRendererList"),
            RasterDraw = typeof(FakeRasterCommandBuffer).GetMethod("DrawRendererList"),
            RendererListType = typeof(RendererListUnity6)
        };
        var u6Cmd = new CommandBuffer { name = "Unity6Raster" };
        var raster = new FakeRasterCommandBuffer { m_WrappedCommandBuffer = u6Cmd };
        Func<RendererListParams2022, RendererListUnity6> createBodyU6 = p => u6Host.CreateRendererList(ref p);
        Action<FakeRasterCommandBuffer, RendererListUnity6> rasterDrawBody = (r, rl) => r.DrawRendererList(rl);

        using (var u6Draws = new D3D11VrsRenderGraphDraws(u6Targets, u6Backend))
        {
            u6Draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 20);
            u6Draws.SetMatching(true);
            var pUrpGbuf = MakeParams(RenderQueueRange.opaque, "UniversalGBuffer");
            var pUrpFwd = MakeParams(RenderQueueRange.opaque, "UniversalForwardOnly");
            var pUrpDepth = MakeParams(RenderQueueRange.opaque, "DepthNormalsOnly");
            var pUrpTrans = MakeParams(RenderQueueRange.transparent, "UniversalForward");
            var rlUG = u6Backend.InvokeCreate(u6Targets.CreateFromParams, ref pUrpGbuf, createBodyU6);
            var rlUF = u6Backend.InvokeCreate(u6Targets.CreateFromParams, ref pUrpFwd, createBodyU6);
            var rlUD = u6Backend.InvokeCreate(u6Targets.CreateFromParams, ref pUrpDepth, createBodyU6);
            var rlUT = u6Backend.InvokeCreate(u6Targets.CreateFromParams, ref pUrpTrans, createBodyU6);

            u6Cmd.ResetTrace(32);
            u6Backend.InvokeRasterDraw(u6Targets.RasterDraw, raster, rlUG, rasterDrawBody);
            u6Backend.InvokeRasterDraw(u6Targets.RasterDraw, raster, rlUF, rasterDrawBody);
            u6Backend.InvokeRasterDraw(u6Targets.RasterDraw, raster, rlUD, rasterDrawBody);
            u6Backend.InvokeRasterDraw(u6Targets.RasterDraw, raster, rlUT, rasterDrawBody);
            check(SequenceEquals(u6Cmd,
                20, CommandBuffer.EventDraw, 21,
                20, CommandBuffer.EventDraw, 21,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw),
                "Unity 6 URP 17 RasterCommandBuffer brackets UniversalGBuffer/UniversalForwardOnly and skips DepthNormals/Transparent");
            u6Draws.End();
        }
        check(u6Backend.ActiveCount == 0, "Unity 6 RasterCommandBuffer hooks unpatch cleanly on Dispose");

        // 6. Legacy RendererListDesc fallback (HDRP 12 / Unity 2021.2 without RendererListParams).
        var descBackend = new TestHookBackend();
        var descTargets = new D3D11VrsRenderGraphDraws.Targets
        {
            CreateFromDesc = typeof(FakeUnity6Host).GetMethod("CreateRendererListDesc"),
            RasterDraw = typeof(FakeRasterCommandBuffer).GetMethod("DrawRendererList"),
            RendererListType = typeof(RendererListUnity6)
        };
        var foreignCam = new Camera();
        Func<RendererListDescLegacy, RendererListUnity6> createBodyDesc = d => u6Host.CreateRendererListDesc(d);
        using (var descDraws = new D3D11VrsRenderGraphDraws(descTargets, descBackend))
        {
            descDraws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 24);
            descDraws.SetMatching(true);
            var okDesc = new RendererListDescLegacy
            {
                renderQueueRange = RenderQueueRange.opaque,
                passName = new ShaderTagId("GBufferWithPrepass"),
                passNames = null,
                camera = sceneCam
            };
            var okArrayDesc = new RendererListDescLegacy
            {
                renderQueueRange = RenderQueueRange.opaque,
                passName = ShaderTagId.none,
                passNames = new[] { new ShaderTagId("SRPDefaultUnlit"), new ShaderTagId("Forward") },
                camera = sceneCam
            };
            var wrongCamDesc = new RendererListDescLegacy
            {
                renderQueueRange = RenderQueueRange.opaque,
                passName = new ShaderTagId("GBuffer"),
                passNames = null,
                camera = foreignCam
            };
            var rlOk = descBackend.InvokeCreate(descTargets.CreateFromDesc, ref okDesc, createBodyDesc);
            var rlArr = descBackend.InvokeCreate(descTargets.CreateFromDesc, ref okArrayDesc, createBodyDesc);
            var rlWrongCam = descBackend.InvokeCreate(descTargets.CreateFromDesc, ref wrongCamDesc, createBodyDesc);

            u6Cmd.ResetTrace(24);
            descBackend.InvokeRasterDraw(descTargets.RasterDraw, raster, rlOk, rasterDrawBody);
            descBackend.InvokeRasterDraw(descTargets.RasterDraw, raster, rlArr, rasterDrawBody);
            descBackend.InvokeRasterDraw(descTargets.RasterDraw, raster, rlWrongCam, rasterDrawBody);
            check(SequenceEquals(u6Cmd,
                24, CommandBuffer.EventDraw, 25,
                24, CommandBuffer.EventDraw, 25,
                CommandBuffer.EventDraw),
                "RendererListDesc fallback accepts scene camera passName/passNames and rejects foreign camera");
            descDraws.End();
        }
        check(descBackend.ActiveCount == 0, "RendererListDesc fallback hooks unpatch cleanly on Dispose");

        // Keep ctx and frameSettings referenced to ensure clean compilation with 0 warnings.
        check(ctx.ExecutedBuffers == 0 && frameSettings.OpaqueEnabled, "Test fixture state intact");
    }
}
