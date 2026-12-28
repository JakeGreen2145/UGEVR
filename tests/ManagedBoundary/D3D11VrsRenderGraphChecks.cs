using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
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
        internal D3D11VrsRenderGraphChecks.RendererList2022 CreateRendererList(
            ref D3D11VrsRenderGraphChecks.RendererListParams2022 value) =>
            new D3D11VrsRenderGraphChecks.RendererList2022 { index = 37, frame = 12 };
        internal D3D11VrsRenderGraphChecks.RendererList2022 CreateRendererList(
            D3D11VrsRenderGraphChecks.RendererListDescLegacy value) =>
            new D3D11VrsRenderGraphChecks.RendererList2022 { index = 37, frame = 12 };
        internal void DrawRendererList(D3D11VrsRenderGraphChecks.RendererList2022 list) { }
        internal int ExecutedBuffers;
        internal CommandBuffer LastBuffer;
        public void ExecuteCommandBuffer(CommandBuffer buffer) { LastBuffer = buffer; ++ExecutedBuffers; }
    }

    public partial class CommandBuffer
    {
        internal void DrawRendererList(D3D11VrsRenderGraphChecks.RendererList2022 list) => RecordMarker(EventDraw);
        internal const int EventDraw = -100;
        internal const int EventDeferred = -200;

        internal int[] RecordedEvents;
        internal IntPtr[] RecordedCallbacks;
        internal int RecordedCount;
        internal IntPtr LastData;
        public void IssuePluginEventAndData(IntPtr callback, int eventID, IntPtr data)
        {
            LastData = data;
            IssuePluginEvent(callback, eventID);
        }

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
    internal struct RendererList2022
    {
        internal UIntPtr context;
        internal uint index;
        internal uint frame;
        internal uint type;
    }

    internal struct RendererListParams2022
    {
        public DrawingSettings drawSettings;
        public FilteringSettings filteringSettings;
    }

    struct FakeFrameSettings { }

    struct RendererListUnity6
    {
        internal UIntPtr context;
        internal uint index;
        internal uint frame;
        internal uint type;
        internal uint contextID;
    }

    internal struct RendererListDescLegacy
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

    struct FakeStructContext
    {
        public RendererList2022 CreateRendererList(ref RendererListParams2022 parameters) => default;
        public RendererList2022 CreateRendererListDesc(RendererListDescLegacy desc) => default;
    }

    sealed class FakeDynamicArray<T>
    {
        internal T[] m_Array;
        public int size { get; internal set; }
    }

    struct FakeHandle2022
    {
        internal bool m_IsValid;
        internal int handle { get; set; }
    }

    struct FakeResource2022
    {
        internal RendererListDescLegacy desc;
        internal RendererList2022 rendererList;
    }

    sealed class FakeRegistry2022
    {
        internal FakeDynamicArray<FakeResource2022> m_RendererListResources = new FakeDynamicArray<FakeResource2022>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void CreateRendererLists(List<FakeHandle2022> rendererLists, ScriptableRenderContext context, bool manualDispatch) { }
    }

    enum FakeHandleTypeUnity6
    {
        Renderers = 0,
        Legacy = 1
    }

    struct FakeHandleUnity6
    {
        internal FakeHandleTypeUnity6 type;
        internal bool m_IsValid;
        internal int handle { get; set; }
    }

    struct FakeResourceUnity6
    {
        internal RendererListParams2022 desc;
        internal RendererListUnity6 rendererList;
    }

    sealed class FakeRegistryUnity6
    {
        internal FakeDynamicArray<FakeResourceUnity6> m_RendererListResources = new FakeDynamicArray<FakeResourceUnity6>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void CreateRendererLists(List<FakeHandleUnity6> rendererLists, ScriptableRenderContext context, bool manualDispatch) { }
    }

    // Zero-allocation test ISrpHookBackend for .NET 10 ManagedBoundary:
    // Validates every Harmony parameter binding (__instance, __0..__3, __result, __state)
    // against the target MethodInfo and binds strongly-typed delegates to the exact production
    // closed-generic Prefix, Postfix, and Finalizer methods without invoking MonoMod 21.x.
    delegate void PostfixCreateParams<TParams, TRl>(ref TParams p, ref TRl result);
    delegate void PostfixCreateRegistry<TRegistry, THandle>(TRegistry registry, List<THandle> handles);
    delegate void PrefixDraw<TBuffer, TRl>(TBuffer cmd, ref TRl rl, out D3D11VrsDrawScope state);
    delegate void PrefixContext(ref ScriptableRenderContext context, ref RendererList2022 list, out D3D11VrsDrawScope state);
    delegate void RestoreContext(ref ScriptableRenderContext context, D3D11VrsDrawScope state);
    delegate void PrefixFullscreen(CommandBuffer cmd, Material material, out D3D11VrsDrawScope state);
    delegate void PrefixDeferred(CommandBuffer cmd, out D3D11VrsDrawScope state);

    sealed class TestHookBackend : ISrpHookBackend
    {
        readonly Dictionary<MethodInfo, (Delegate Enter, Delegate Exit)> hooks = new();
        public int ActiveCount => hooks.Count;
        public bool IsPatched(MethodInfo target) => hooks.ContainsKey(target);

        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            ValidateHarmonyBindings(target, prefix, false);
            ValidateHarmonyBindings(target, postfix, false);
            ValidateHarmonyBindings(target, finalizer, true);
            if (postfix != null)
            {
                var pArgs = postfix.GetParameters();
                if (pArgs.Length == 2 && pArgs[0].Name == "__instance")
                {
                    var regType = typeof(PostfixCreateRegistry<,>).MakeGenericType(postfix.GetGenericArguments());
                    hooks.Add(target, (postfix.CreateDelegate(regType), null));
                    return;
                }
                var type = typeof(PostfixCreateParams<,>).MakeGenericType(postfix.GetGenericArguments());
                hooks.Add(target, (postfix.CreateDelegate(type), null));
                return;
            }

            if (target.DeclaringType == typeof(ScriptableRenderContext))
            {
                hooks.Add(target, (prefix.CreateDelegate<PrefixContext>(), finalizer.CreateDelegate<RestoreContext>()));
                return;
            }

            var args = prefix.GetParameters();
            var entry = args.Length == 2 ? typeof(PrefixDeferred) :
                args[1].ParameterType == typeof(Material) ? typeof(PrefixFullscreen) :
                typeof(PrefixDraw<,>).MakeGenericType(args[0].ParameterType, args[1].ParameterType.GetElementType());
            hooks.Add(target, (prefix.CreateDelegate(entry), finalizer.CreateDelegate<Action<D3D11VrsDrawScope>>()));
        }

        public void Unpatch(MethodInfo target) => hooks.Remove(target);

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

        public TRl InvokeCreate<TParams, TRl>(MethodInfo target, ref TParams p, Func<TParams, TRl> body)
        {
            var result = body(p);
            if (hooks.TryGetValue(target, out var hook))
                ((PostfixCreateParams<TParams, TRl>)hook.Enter)(ref p, ref result);
            return result;
        }

        public void InvokeRegistryCreate<TRegistry, THandle>(MethodInfo target, TRegistry registry, List<THandle> handles, Action body)
        {
            body();
            if (hooks.TryGetValue(target, out var pair))
                ((PostfixCreateRegistry<TRegistry, THandle>)pair.Enter)(registry, handles);
        }

        public void InvokeDraw<TBuffer, TRl>(MethodInfo target, TBuffer cmd, TRl rl, Action<TBuffer, TRl> body)
        {
            if (!hooks.TryGetValue(target, out var hook)) { body(cmd, rl); return; }
            ((PrefixDraw<TBuffer, TRl>)hook.Enter)(cmd, ref rl, out var state);
            try { body(cmd, rl); }
            finally { ((Action<D3D11VrsDrawScope>)hook.Exit)(state); }
        }

        public void InvokeContext(MethodInfo target, ref ScriptableRenderContext context, RendererList2022 list, Action body)
        {
            var hook = hooks[target];
            ((PrefixContext)hook.Enter)(ref context, ref list, out var state);
            try { body(); }
            finally { ((RestoreContext)hook.Exit)(ref context, state); }
        }

        public void InvokeFullscreen(MethodInfo target, CommandBuffer cmd, Material material, Action<CommandBuffer> body)
        {
            if (!hooks.TryGetValue(target, out var hook)) { body(cmd); return; }
            ((PrefixFullscreen)hook.Enter)(cmd, material, out var state);
            try { body(cmd); }
            finally { ((Action<D3D11VrsDrawScope>)hook.Exit)(state); }
        }

        public void InvokeDeferred(MethodInfo target, CommandBuffer cmd, Action<CommandBuffer> body)
        {
            if (!hooks.TryGetValue(target, out var hook)) { body(cmd); return; }
            ((PrefixDeferred)hook.Enter)(cmd, out var state);
            try { body(cmd); }
            finally { ((Action<D3D11VrsDrawScope>)hook.Exit)(state); }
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
            ContextDraw = typeof(ScriptableRenderContext).GetMethod("DrawRendererList", BindingFlags.NonPublic | BindingFlags.Instance),
            CommandBufferDraw = typeof(CommandBuffer).GetMethod("DrawRendererList", BindingFlags.NonPublic | BindingFlags.Instance),
            CoreUtilsDraw2 = typeof(FakeRenderGraphHost2022).GetMethod("CmdDrawRendererList"),
            CoreUtilsDraw3 = typeof(FakeRenderGraphHost2022).GetMethod("CoreUtilsDraw3"),
            HdrpOpaqueDraw = typeof(FakeRenderGraphHost2022).GetMethod("HdrpDrawOpaque"),
            HdrpPixelDeferred = typeof(FakeRenderGraphHost2022).GetMethod("RenderPixelDeferredLighting"),
            HdrpComputeAsPixelDeferred = typeof(FakeRenderGraphHost2022).GetMethod("RenderComputeAsPixelDeferredLighting"),
            RendererListType = typeof(RendererList2022)
        };
    }

    public static void Run(Action<bool, string> check)
    {
        // Exercise the real struct-return stack shape in both Unity calling conventions.
        foreach (var create in typeof(ScriptableRenderContext).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (create.Name != "CreateRendererList") continue;
            var method = new DynamicMethod("CreateList", typeof(RendererList2022), Type.EmptyTypes, typeof(D3D11VrsRenderGraphChecks), true);
            var il = method.GetILGenerator();
            var arg = create.GetParameters()[0].ParameterType;
            il.Emit(OpCodes.Ldloca, il.DeclareLocal(typeof(ScriptableRenderContext)));
            il.Emit(arg.IsByRef ? OpCodes.Ldloca : OpCodes.Ldloc, il.DeclareLocal(arg.IsByRef ? arg.GetElementType() : arg));
            int calls = 0;
            foreach (var code in D3D11VrsRenderGraphDraws.ObserveLists(new[] { new CodeInstruction(OpCodes.Call, create) }, il))
            {
                if (code.operand is MethodInfo target) { ++calls; il.Emit(code.opcode, target); }
                else if (code.operand is LocalBuilder local) il.Emit(code.opcode, local);
                else il.Emit(code.opcode);
            }
            il.Emit(OpCodes.Ret);
            var actual = ((Func<RendererList2022>)method.CreateDelegate(typeof(Func<RendererList2022>)))();
            check(calls == 2 && actual.index == 37 && actual.frame == 12, "RenderGraph observer preserves native list result for " + arg);
        }

        // 1. Fail-closed on Unity 2019.4 / environments without DrawRendererList.
        check(D3D11VrsRenderGraphDraws.TryCreate(new D3D11VrsRenderGraphDraws.PassTags(false)) == null,
            "TryCreate fails closed with null when DrawRendererList is absent (Unity 2019.4 safety)");

        // 2. HDRP 14 (Unity 2022.3) GBuffer + ForwardOpaque + DeferredLighting + exclusions + exceptions + ticket observer.
        var backend = new TestHookBackend();
        var host2022 = new FakeRenderGraphHost2022();
        var targets2022 = BuildHdrp14Targets();
        var sceneCam = new Camera();
        var beginBuf = new CommandBuffer { name = "UGEVR VRS opaque" };
        var endBuf = new CommandBuffer { name = "UGEVR VRS restore" };
        var rgCmd = new CommandBuffer { name = "RenderGraph" };
        var cbPtr = new IntPtr(0x7001);

        // Pre-bound zero-alloc actions simulating nested HdrpDrawOpaque -> CoreUtilsDraw3 -> CmdDrawRendererList.
        Action<CommandBuffer, RendererList2022> cmdDrawBody = FakeRenderGraphHost2022.CmdDrawRendererList;
        Action<CommandBuffer, RendererList2022> core3Body = (c, rl) =>
            backend.InvokeDraw(targets2022.CoreUtilsDraw2, c, rl, cmdDrawBody);
        Action<CommandBuffer, RendererList2022> hdrpOpaqueBody = (c, rl) =>
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, c, rl, core3Body);
        Action<CommandBuffer> pixelDeferredBody = c => FakeRenderGraphHost2022.RenderPixelDeferredLighting(null, null, c);
        Action<CommandBuffer> computeAsPixelDeferredBody = c => FakeRenderGraphHost2022.RenderComputeAsPixelDeferredLighting(null, null, c);
        Func<RendererListParams2022, RendererList2022> createBody2022 = p => host2022.CreateRendererList(ref p);

        var fullscreen = typeof(CommandBuffer).GetMethod("DrawMesh");
        var post = new Material(Shader.UberPost);
        var ui = new Material();
        Action<CommandBuffer> drawPost = cmd => cmd.RecordMarker(CommandBuffer.EventDraw);
        using (var defaults = new D3D11VrsRenderGraphDraws(targets2022, backend))
        {
            defaults.Begin(sceneCam, beginBuf, endBuf, cbPtr, 4);
            defaults.SetMatching(true);
            rgCmd.ResetTrace(16);
            backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            backend.InvokeFullscreen(fullscreen, rgCmd, post, drawPost);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDeferred, CommandBuffer.EventDraw),
                "OpaqueOnly SRP passes exclude deferred lighting and fullscreen FX");
        }

        // 2b. SafeExtended SRP scope: brackets opaque geometry + deferred pixel lighting,
        // while keeping transparents, UI, and final post-FX strictly at 1x1 full rate.
        var safeShaderNames = D3D11VrsRenderGraphDraws.FullscreenShaderNamesForScope(FoveatedVrsPassScope.SafeExtended);
        var opaqueShaderNames = D3D11VrsRenderGraphDraws.FullscreenShaderNamesForScope(FoveatedVrsPassScope.OpaqueOnly);
        var fullShaderNames = D3D11VrsRenderGraphDraws.FullscreenShaderNamesForScope(FoveatedVrsPassScope.FullExtended);
        check(opaqueShaderNames.Length == 0 &&
            Array.IndexOf(safeShaderNames, "Hidden/HDRP/Deferred") >= 0 &&
            Array.IndexOf(safeShaderNames, "Hidden/HDRP/DeferredTile") >= 0 &&
            Array.IndexOf(safeShaderNames, "Hidden/Universal Render Pipeline/StencilDeferred") >= 0 &&
            Array.IndexOf(safeShaderNames, "Hidden/Universal Render Pipeline/UberPost") < 0 &&
            Array.IndexOf(safeShaderNames, "Hidden/HDRP/FinalPass") < 0 &&
            Array.IndexOf(fullShaderNames, "Hidden/Universal Render Pipeline/UberPost") >= 0 &&
            Array.IndexOf(fullShaderNames, "Hidden/HDRP/Deferred") >= 0,
            "Fullscreen shader scope classification separates deferred lighting (SafeExtended) from post-FX (FullExtended)");

        using (var safeDraws = new D3D11VrsRenderGraphDraws(targets2022, backend,
            new D3D11VrsRenderGraphDraws.PassTags(FoveatedVrsPassScope.SafeExtended)))
        {
            safeDraws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 50);
            safeDraws.SetMatching(true);
            var pSafeGbuf = MakeParams(RenderQueueRange.opaque, "GBuffer");
            var pSafeFwd = MakeParams(RenderQueueRange.opaque, "ForwardOnly");
            var pSafeTrans = MakeParams(RenderQueueRange.transparent, "Forward");
            var pSafeDepth = MakeParams(RenderQueueRange.opaque, "DepthOnly");
            var rlSafeGbuf = backend.InvokeCreate(targets2022.CreateFromParams, ref pSafeGbuf, createBody2022);
            var rlSafeFwd = backend.InvokeCreate(targets2022.CreateFromParams, ref pSafeFwd, createBody2022);
            var rlSafeTrans = backend.InvokeCreate(targets2022.CreateFromParams, ref pSafeTrans, createBody2022);
            var rlSafeDepth = backend.InvokeCreate(targets2022.CreateFromParams, ref pSafeDepth, createBody2022);

            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlSafeGbuf, hdrpOpaqueBody);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlSafeFwd, core3Body);
            backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            backend.InvokeDeferred(targets2022.HdrpComputeAsPixelDeferred, rgCmd, computeAsPixelDeferredBody);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlSafeTrans, core3Body);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlSafeDepth, core3Body);
            backend.InvokeFullscreen(fullscreen, rgCmd, post, drawPost);
            backend.InvokeFullscreen(fullscreen, rgCmd, ui, drawPost);
            check(SequenceEquals(rgCmd,
                50, CommandBuffer.EventDraw, 51,
                50, CommandBuffer.EventDraw, 51,
                50, CommandBuffer.EventDeferred, 51,
                50, CommandBuffer.EventDeferred, 51,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw),
                "SafeExtended brackets opaque + deferred pixel lighting while keeping transparents, depth, post-FX, and UI at 1x1");
            safeDraws.End();
        }
        check(backend.ActiveCount == 0, "SafeExtended RenderGraph hooks unpatch cleanly on Dispose");

        var draws = new D3D11VrsRenderGraphDraws(targets2022, backend, new D3D11VrsRenderGraphDraws.PassTags(true));
        try
        {
            check(draws.PatchedMethodCount == 9 && backend.ActiveCount == 9,
                "All HDRP 14 RenderGraph targets patched");

            // A ticket is available on the first eye.
            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 6);
            draws.SetMatching(true);
            var pGbuf = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "GBuffer");
            var rlGbuf0 = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf0, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, 6, CommandBuffer.EventDraw, 7),
                "Eye 0 with direct callback + ticket brackets immediately without skipping first eye");
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.CommandBufferDraw, rgCmd, rlGbuf0, (cmd, list) => cmd.DrawRendererList(list));
            check(SequenceEquals(rgCmd, 6, CommandBuffer.EventDraw, 7), "Direct command buffer draw is bracketed");
            draws.End();

            draws.Begin(sceneCam, beginBuf, endBuf, IntPtr.Zero, 6);
            draws.SetMatching(true);
            var rlGbufNoTicket = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlGbufNoTicket, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw),
                "Missing callback safely skips bracketing");
            draws.End();

            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 8);
            draws.SetMatching(true);

            var rlGbuf = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            var pFwd = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "SRPDefaultUnlit", "ForwardOnly");
            var rlFwd = backend.InvokeCreate(targets2022.CreateFromParams, ref pFwd, createBody2022);
            var pDepth = MakeParams(new RenderQueueRange { lowerBound = 1000, upperBound = 2500 }, "DepthOnly", "DepthForwardOnly");
            var pTrans = MakeParams(new RenderQueueRange { lowerBound = 2900, upperBound = 3100 }, "Forward");
            var excluded = new[] {
                pDepth, MakeParams(RenderQueueRange.transparent, "DepthOnly"),
                MakeParams(RenderQueueRange.opaque, "MotionVectors"),
                MakeParams(RenderQueueRange.opaque, "ShadowCaster"),
                MakeParams(RenderQueueRange.opaque, "DBufferMesh"),
                MakeParams(new RenderQueueRange { lowerBound = 2501, upperBound = 2510 }, "GBuffer"),
                MakeParams(new RenderQueueRange { lowerBound = 4000, upperBound = 5000 }, "UniversalForward"),
                MakeParams(new RenderQueueRange { lowerBound = 2500, upperBound = 1000 }, "Forward")
            };
            var rlUnregisteredShadow = new RendererList2022 { context = new UIntPtr(0x1234), index = 999, frame = 7, type = 2 };

            // Opaque GBuffer via stacked HdrpDrawOpaque -> CoreUtilsDraw3 -> CmdDrawRendererList: single bracket!
            rgCmd.ResetTrace(64);
            backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf, hdrpOpaqueBody);
            check(SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9) &&
                rgCmd.RecordedCallbacks[0] == cbPtr && rgCmd.RecordedCallbacks[2] == cbPtr,
                "Opaque GBuffer draw is bracketed once across nested HDRP/CoreUtils/CommandBuffer hooks");

            // ForwardOpaque + PixelDeferredLighting + ComputeAsPixelDeferredLighting in the same eye.
            rgCmd.ResetTrace(64);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlFwd, core3Body);
            backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            backend.InvokeDeferred(targets2022.HdrpComputeAsPixelDeferred, rgCmd, computeAsPixelDeferredBody);
            check(SequenceEquals(rgCmd,
                8, CommandBuffer.EventDraw, 9,
                8, CommandBuffer.EventDeferred, 9,
                8, CommandBuffer.EventDeferred, 9),
                "ForwardOpaque and pixel DeferredLighting passes are each bracketed with enable/restore");

            for (int i = 0; i < excluded.Length; ++i)
            {
                var list = backend.InvokeCreate(targets2022.CreateFromParams, ref excluded[i], createBody2022);
                rgCmd.ResetTrace(16);
                backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, list, core3Body);
                check(SequenceEquals(rgCmd, CommandBuffer.EventDraw), "Excluded pass was bracketed at index " + i);
            }
            rgCmd.ResetTrace(16);
            backend.InvokeDraw(targets2022.CoreUtilsDraw2, rgCmd, rlUnregisteredShadow, cmdDrawBody);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw), "Unregistered shadow draw bypasses VRS");

            rgCmd.ResetTrace(32);
            backend.InvokeFullscreen(fullscreen, rgCmd, ui, drawPost);
            bool threwPost = false;
            try
            {
                backend.InvokeFullscreen(fullscreen, rgCmd, post, c => {
                    drawPost(c);
                    throw new InvalidOperationException();
                });
            }
            catch (InvalidOperationException) { threwPost = true; }
            check(threwPost && SequenceEquals(rgCmd, CommandBuffer.EventDraw, 8, CommandBuffer.EventDraw, 9) &&
                !D3D11VrsDrawScope.Inside, "Only known post shaders bracket and exceptions restore");

            // Nested foreign camera: creation and draw suppressed, then main camera resumes.
            draws.SetMatching(false);
            rgCmd.ResetTrace(16);
            backend.InvokeFullscreen(fullscreen, rgCmd, post, drawPost);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw), "Overlay post draws stay full rate");
            var rlForeignOpaque = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlForeignOpaque, core3Body);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlGbuf, core3Body);
            backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw, CommandBuffer.EventDraw, CommandBuffer.EventDeferred),
                "Nested foreign camera never registers or brackets opaque or deferred passes");

            draws.SetMatching(true);
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlForeignOpaque, core3Body);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlGbuf, core3Body);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw, 8, CommandBuffer.EventDraw, 9),
                "Foreign camera RendererList stays ineligible after returning to scene camera while scene list resumes");

            // Mid-draw exception still emits restore via Finalizer and keeps subsequent draws working.
            rgCmd.ResetTrace(32);
            FakeRenderGraphHost2022.ThrowOnNextDraw = true;
            bool threwDraw = false;
            try { backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlGbuf, hdrpOpaqueBody); }
            catch (InvalidOperationException) { threwDraw = true; }
            check(threwDraw && SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9),
                "Mid-draw exception still emits restore via Finalizer");

            // Mid-deferred-lighting exception still emits restore via Finalizer.
            rgCmd.ResetTrace(32);
            FakeRenderGraphHost2022.ThrowOnNextDeferred = true;
            bool threwDeferred = false;
            try { backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody); }
            catch (InvalidOperationException) { threwDeferred = true; }
            check(threwDeferred && SequenceEquals(rgCmd, 8, CommandBuffer.EventDeferred, 9),
                "Mid-deferred exception still emits restore via Finalizer");

            // Subsequent draw after exceptions still brackets cleanly (inside flag was cleared).
            rgCmd.ResetTrace(32);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlFwd, core3Body);
            check(SequenceEquals(rgCmd, 8, CommandBuffer.EventDraw, 9),
                "State recovers cleanly after mid-draw exceptions");

            draws.End();

            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, int.MaxValue);
            draws.SetMatching(true);
            var rlStale = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            rgCmd.ResetTrace(16);
            backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, rlStale, core3Body);
            check(SequenceEquals(rgCmd, CommandBuffer.EventDraw),
                "An overflowing restore ticket cannot replay the previous eye");
            draws.End();

            // Changing the active eye inside a draw cannot redirect its restore.
            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 10);
            draws.SetMatching(true);
            rgCmd.ResetTrace(16);
            backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, cmd => {
                pixelDeferredBody(cmd);
                draws.End();
                draws.Begin(sceneCam, beginBuf, endBuf, new IntPtr(0x7002), 20);
                draws.SetMatching(true);
            });
            check(SequenceEquals(rgCmd, 10, CommandBuffer.EventDeferred, 11) && rgCmd.RecordedCallbacks[2] == cbPtr,
                "Deferred restore must use the callback and ticket captured at draw entry");
            draws.End();

            // A context wrapper and the deferred hook share one outer scope.
            var context = new ScriptableRenderContext();
            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 12);
            draws.SetMatching(true);
            rgCmd.ResetTrace(16);
            var opaque = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
            backend.InvokeContext(targets2022.ContextDraw, ref context, opaque, () =>
            {
                check(context.LastBuffer == beginBuf, "Context executes the enable buffer");
                backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
                backend.InvokeFullscreen(fullscreen, rgCmd, post, drawPost);
                draws.End();
            });
            check(context.ExecutedBuffers == 2 && context.LastBuffer == endBuf &&
                SequenceEquals(rgCmd, CommandBuffer.EventDeferred, CommandBuffer.EventDraw), "Only the outer draw owns restoration");

            // Unity D3D12 uses the same reserved ID and carries the ticket in data.
            draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 347, new IntPtr(44));
            draws.SetMatching(true);
            var transparent = backend.InvokeCreate(targets2022.CreateFromParams, ref pTrans, createBody2022);
            rgCmd.ResetTrace(16);
            backend.InvokeDraw(targets2022.CommandBufferDraw, rgCmd, transparent, (cmd, list) => {
                check(cmd.LastData == new IntPtr(44), "D3D12 begin token");
                cmd.DrawRendererList(list);
            });
            check(SequenceEquals(rgCmd, 347, CommandBuffer.EventDraw, 347) && rgCmd.LastData == new IntPtr(45),
                "D3D12 restore stays on the recording event ID");
            draws.End();

            // 3. Steady-state 0 B allocation check across 1000 eye cycles.
            rgCmd.ResetTrace(64);
            void DrawCycle(int ticket)
            {
                draws.Begin(sceneCam, beginBuf, endBuf, cbPtr, ticket);
                draws.SetMatching(true);
                var g = backend.InvokeCreate(targets2022.CreateFromParams, ref pGbuf, createBody2022);
                var d = backend.InvokeCreate(targets2022.CreateFromParams, ref pDepth, createBody2022);
                var t = backend.InvokeCreate(targets2022.CreateFromParams, ref pTrans, createBody2022);
                rgCmd.RecordedCount = 0;
                backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, g, hdrpOpaqueBody);
                backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, d, core3Body);
                backend.InvokeDraw(targets2022.CoreUtilsDraw3, rgCmd, t, core3Body);
                backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
                backend.InvokeFullscreen(fullscreen, rgCmd, post, drawPost);
                draws.End();
            }
            for (int w = 0; w < 5; ++w) DrawCycle(12);
            NoAllocations.OnCurrentThread(check, 1000, i => DrawCycle(16));
            check(SequenceEquals(rgCmd, 16, CommandBuffer.EventDraw, 17, CommandBuffer.EventDraw,
                    16, CommandBuffer.EventDraw, 17, 16, CommandBuffer.EventDeferred, 17, 16, CommandBuffer.EventDraw, 17),
                "Opaque, transparent, deferred and post brackets stay balanced across repeated eyes");
        }
        finally
        {
            draws.Dispose();
        }

        // 4. Clean unpatch verification on Dispose().
        check(backend.ActiveCount == 0 && draws.PatchedMethodCount == 0,
            "Dispose unpatches every RenderGraph target cleanly");
        rgCmd.ResetTrace(16);
        var pPost = MakeParams(RenderQueueRange.opaque, "GBuffer");
        var rlPost = backend.InvokeCreate(targets2022.CreateFromParams, ref pPost, createBody2022);
        backend.InvokeDraw(targets2022.HdrpOpaqueDraw, rgCmd, rlPost, hdrpOpaqueBody);
        backend.InvokeDeferred(targets2022.HdrpPixelDeferred, rgCmd, pixelDeferredBody);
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
            u6Backend.InvokeDraw(u6Targets.RasterDraw, raster, rlUG, rasterDrawBody);
            u6Backend.InvokeDraw(u6Targets.RasterDraw, raster, rlUF, rasterDrawBody);
            u6Backend.InvokeDraw(u6Targets.RasterDraw, raster, rlUD, rasterDrawBody);
            u6Backend.InvokeDraw(u6Targets.RasterDraw, raster, rlUT, rasterDrawBody);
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
        using (var descDraws = new D3D11VrsRenderGraphDraws(descTargets, descBackend, new D3D11VrsRenderGraphDraws.PassTags(true)))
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
                renderQueueRange = RenderQueueRange.transparent,
                passName = ShaderTagId.none,
                passNames = new[] { new ShaderTagId("SRPDefaultUnlit"), new ShaderTagId("TransparentBackface") },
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
            descBackend.InvokeDraw(descTargets.RasterDraw, raster, rlOk, rasterDrawBody);
            descBackend.InvokeDraw(descTargets.RasterDraw, raster, rlArr, rasterDrawBody);
            descBackend.InvokeDraw(descTargets.RasterDraw, raster, rlWrongCam, rasterDrawBody);
            check(SequenceEquals(u6Cmd,
                24, CommandBuffer.EventDraw, 25,
                24, CommandBuffer.EventDraw, 25,
                CommandBuffer.EventDraw),
                "RendererListDesc fallback accepts scene camera passName/passNames and rejects foreign camera");
            descDraws.End();
        }
        check(descBackend.ActiveCount == 0, "RendererListDesc fallback hooks unpatch cleanly on Dispose");

        // 7. Mono-safe RenderGraphResourceRegistry.CreateRendererLists path (HDRP 14 / Unity 2022.3 layout).
        var regBackend = new TestHookBackend();
        var reg2022 = new FakeRegistry2022();
        var rlRegOpaque = new RendererList2022 { context = new UIntPtr(0x2022), index = 1, frame = 3, type = 1 };
        var rlRegDepth = new RendererList2022 { context = new UIntPtr(0x2022), index = 2, frame = 3, type = 1 };
        var rlRegForeign = new RendererList2022 { context = new UIntPtr(0x2022), index = 3, frame = 3, type = 1 };
        var rlRegInvalid = new RendererList2022 { context = new UIntPtr(0x2022), index = 4, frame = 3, type = 1 };
        reg2022.m_RendererListResources.m_Array = new[]
        {
            new FakeResource2022
            {
                desc = new RendererListDescLegacy { renderQueueRange = RenderQueueRange.opaque, passName = new ShaderTagId("GBuffer"), camera = sceneCam },
                rendererList = rlRegOpaque
            },
            new FakeResource2022
            {
                desc = new RendererListDescLegacy { renderQueueRange = RenderQueueRange.opaque, passName = new ShaderTagId("DepthOnly"), camera = sceneCam },
                rendererList = rlRegDepth
            },
            new FakeResource2022
            {
                desc = new RendererListDescLegacy { renderQueueRange = RenderQueueRange.opaque, passName = new ShaderTagId("GBuffer"), camera = foreignCam },
                rendererList = rlRegForeign
            },
            new FakeResource2022
            {
                desc = new RendererListDescLegacy { renderQueueRange = RenderQueueRange.opaque, passName = new ShaderTagId("GBuffer"), camera = sceneCam },
                rendererList = rlRegInvalid
            }
        };
        reg2022.m_RendererListResources.size = 4;

        var regTargets2022 = new D3D11VrsRenderGraphDraws.Targets
        {
            RegistryCreateLists = typeof(FakeRegistry2022).GetMethod("CreateRendererLists"),
            CreateFromParams = typeof(FakeStructContext).GetMethod("CreateRendererList"),
            CreateFromDesc = typeof(FakeStructContext).GetMethod("CreateRendererListDesc"),
            CoreUtilsDraw2 = typeof(FakeRenderGraphHost2022).GetMethod("CmdDrawRendererList"),
            ContextDraw = typeof(ScriptableRenderContext).GetMethod("DrawRendererList", BindingFlags.Instance | BindingFlags.NonPublic),
            RendererListType = typeof(RendererList2022)
        };
        var handles2022 = new List<FakeHandle2022>
        {
            new FakeHandle2022 { m_IsValid = true, handle = 0 },
            new FakeHandle2022 { m_IsValid = true, handle = 1 },
            new FakeHandle2022 { m_IsValid = true, handle = 2 },
            new FakeHandle2022 { m_IsValid = false, handle = 3 },
            new FakeHandle2022 { m_IsValid = true, handle = 99 }
        };
        var regCmd = new CommandBuffer { name = "Registry2022" };
        Action regBody2022 = () => reg2022.CreateRendererLists(handles2022, default(ScriptableRenderContext), false);
        Action<CommandBuffer, RendererList2022> regDrawBody = (c, rl) => FakeRenderGraphHost2022.CmdDrawRendererList(c, rl);

        using (var regDraws = new D3D11VrsRenderGraphDraws(regTargets2022, regBackend, null, monoRuntimeOverride: true))
        {
            check(regBackend.IsPatched(regTargets2022.RegistryCreateLists),
                "Mono mode patches class void RenderGraphResourceRegistry.CreateRendererLists");
            check(!regBackend.IsPatched(regTargets2022.CreateFromParams) && !regBackend.IsPatched(regTargets2022.CreateFromDesc),
                "Mono mode does not patch struct-returning ScriptableRenderContext.CreateRendererList");
            check(!regBackend.IsPatched(regTargets2022.ContextDraw),
                "Mono mode skips struct ContextDraw when CommandBufferDraw is already patched");

            regDraws.Begin(sceneCam, beginBuf, endBuf, cbPtr, 30);
            regDraws.SetMatching(true);
            regBackend.InvokeRegistryCreate(regTargets2022.RegistryCreateLists, reg2022, handles2022, regBody2022);

            regCmd.ResetTrace(24);
            regBackend.InvokeDraw(regTargets2022.CoreUtilsDraw2, regCmd, rlRegOpaque, regDrawBody);
            regBackend.InvokeDraw(regTargets2022.CoreUtilsDraw2, regCmd, rlRegDepth, regDrawBody);
            regBackend.InvokeDraw(regTargets2022.CoreUtilsDraw2, regCmd, rlRegForeign, regDrawBody);
            regBackend.InvokeDraw(regTargets2022.CoreUtilsDraw2, regCmd, rlRegInvalid, regDrawBody);
            check(SequenceEquals(regCmd,
                30, CommandBuffer.EventDraw, 31,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw,
                CommandBuffer.EventDraw),
                "Registry CreateRendererLists brackets eligible opaque list and skips DepthOnly, foreign camera, and invalid handle");

            // Steady-state zero-allocation verification across 250 calls.
            regBackend.InvokeRegistryCreate(regTargets2022.RegistryCreateLists, reg2022, handles2022, regBody2022);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 250; ++i)
                regBackend.InvokeRegistryCreate(regTargets2022.RegistryCreateLists, reg2022, handles2022, regBody2022);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            check(allocAfter - allocBefore == 0,
                "Registry CreateRendererLists postfix allocates 0 B in steady state (got " + (allocAfter - allocBefore) + ")");
            regDraws.End();
        }
        check(regBackend.ActiveCount == 0, "Registry hooks unpatch cleanly on Dispose");

        // 8. Unity 6 RenderGraphResourceRegistry (RendererListParams + RendererListHandleType).
        var regU6Backend = new TestHookBackend();
        var regU6 = new FakeRegistryUnity6();
        var rlU6Ok = new RendererListUnity6 { context = new UIntPtr(0x6000), index = 1, frame = 5, type = 2, contextID = 7 };
        var rlU6LegacyType = new RendererListUnity6 { context = new UIntPtr(0x6000), index = 2, frame = 5, type = 2, contextID = 7 };
        regU6.m_RendererListResources.m_Array = new[]
        {
            new FakeResourceUnity6 { desc = MakeParams(RenderQueueRange.opaque, "UniversalGBuffer"), rendererList = rlU6Ok },
            new FakeResourceUnity6 { desc = MakeParams(RenderQueueRange.opaque, "UniversalForward"), rendererList = rlU6LegacyType }
        };
        regU6.m_RendererListResources.size = 2;
        var regTargetsU6 = new D3D11VrsRenderGraphDraws.Targets
        {
            RegistryCreateLists = typeof(FakeRegistryUnity6).GetMethod("CreateRendererLists"),
            RasterDraw = typeof(FakeRasterCommandBuffer).GetMethod("DrawRendererList"),
            RendererListType = typeof(RendererListUnity6)
        };
        var handlesU6 = new List<FakeHandleUnity6>
        {
            new FakeHandleUnity6 { type = FakeHandleTypeUnity6.Renderers, m_IsValid = true, handle = 0 },
            new FakeHandleUnity6 { type = FakeHandleTypeUnity6.Legacy, m_IsValid = true, handle = 1 }
        };
        Action regBodyU6 = () => regU6.CreateRendererLists(handlesU6, default(ScriptableRenderContext), false);
        using (var regDrawsU6 = new D3D11VrsRenderGraphDraws(regTargetsU6, regU6Backend, null, monoRuntimeOverride: true))
        {
            regDrawsU6.Begin(sceneCam, beginBuf, endBuf, cbPtr, 40);
            regDrawsU6.SetMatching(true);
            regU6Backend.InvokeRegistryCreate(regTargetsU6.RegistryCreateLists, regU6, handlesU6, regBodyU6);

            u6Cmd.ResetTrace(16);
            regU6Backend.InvokeDraw(regTargetsU6.RasterDraw, raster, rlU6Ok, rasterDrawBody);
            regU6Backend.InvokeDraw(regTargetsU6.RasterDraw, raster, rlU6LegacyType, rasterDrawBody);
            check(SequenceEquals(u6Cmd,
                40, CommandBuffer.EventDraw, 41,
                CommandBuffer.EventDraw),
                "Unity 6 Registry scans RendererListParams for Renderers handles and skips Legacy handle type");
            regDrawsU6.End();
        }
        check(regU6Backend.ActiveCount == 0, "Unity 6 Registry hooks unpatch cleanly on Dispose");

        // 9. Mono fails closed if only struct-returning ScriptableRenderContext.CreateRendererList is available.
        var monoUnsafeBackend = new TestHookBackend();
        var monoUnsafeTargets = new D3D11VrsRenderGraphDraws.Targets
        {
            CreateFromParams = typeof(FakeStructContext).GetMethod("CreateRendererList"),
            CreateFromDesc = typeof(FakeStructContext).GetMethod("CreateRendererListDesc"),
            CoreUtilsDraw2 = typeof(FakeRenderGraphHost2022).GetMethod("CmdDrawRendererList"),
            RendererListType = typeof(RendererList2022)
        };
        bool monoRefused = false;
        try
        {
            using (new D3D11VrsRenderGraphDraws(monoUnsafeTargets, monoUnsafeBackend, null, monoRuntimeOverride: true)) { }
        }
        catch (NotSupportedException)
        {
            monoRefused = true;
        }
        check(monoRefused && monoUnsafeBackend.ActiveCount == 0,
            "Mono mode fails closed instead of detouring struct-returning CreateRendererList");
    }
}
