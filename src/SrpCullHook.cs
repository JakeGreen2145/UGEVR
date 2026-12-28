using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // Both pipelines authorize the same camera pair and release the same
    // context-bound handle. The adapters only install their native call sites.
    internal abstract class SrpCullBridge : ISrpRightEyeCullConsumer, IDisposable
    {
        protected SrpCullHook hook;
        internal SrpCullContext Context => hook.Context;
        public abstract bool IsValid { get; }
        internal bool IsInRenderContext => IsValid && Context.InRender;
        internal bool IsRightEyeBound => IsValid && Context.RightEyeBound;
        internal long CullCallsSkipped => Context.CullCallsSkipped;
        internal long CrossContextRefusals => Context.CrossContextRefusals;

        object handle;
        ulong token;
        internal bool HasBoundRightEye => IsValid && Context.RightEyeBound;

        internal bool CaptureLeftEyeCullResults(ulong next)
        {
            ReleaseCapturedCullResults();
            if (!IsValid || !hook.Capture(next, ref handle)) return false;
            token = next;
            return true;
        }

        public bool ConsumeCullToken(ulong requested)
        {
            if (requested == 0 || requested != token || !IsValid) return false;
            token = 0;
            return hook.Bind(requested, handle);
        }

        internal void ReleaseCapturedCullResults()
        {
            if (hook != null) Context.Restore();
            token = 0;
        }

        protected void ReleaseHook()
        {
            ReleaseCapturedCullResults();
            Context.Release(ref handle);
            hook.Dispose();
        }

        public abstract void Dispose();
    }

    // Inspect the final Cull arguments, after renderer features and HDRP callbacks.
    // Unity's XR subsystem supplies its own culling pass. A manual camera pair
    // cannot infer binocular visibility from Stereo, the apex or an IPD alone.
    internal static class SrpNativeCull<TContext, TParams, TResult>
        where TContext : struct where TParams : struct where TResult : struct
    {
        delegate T Read<T>(ref TParams parameters);
        delegate void WriteOptions(ref TParams parameters, int options);
        delegate TResult CullDelegate(ref TContext context, ref TParams parameters);
        static readonly MethodInfo native = typeof(TContext).GetMethod("Cull", new[] { typeof(TParams).MakeByRefType() });
        static readonly CullDelegate cull = SrpReflection.TryCompile<CullDelegate>("Ugevr_NativeCull", il =>
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, native);
        });
        static readonly Read<int> options = Getter<int>("cullingOptions");
        static readonly Read<Matrix4x4> matrix = Getter<Matrix4x4>("cullingMatrix");
        static readonly Read<uint> mask = Getter<uint>("cullingMask");
        static readonly Read<int> planes = Getter<int>("cullingPlaneCount");
        static readonly Read<bool> orthographic = Getter<bool>("isOrthographic");
        static readonly WriteOptions write = SrpReflection.TryCompile<WriteOptions>("Ugevr_WriteCullOptions", il =>
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(TParams).GetProperty("cullingOptions").GetSetMethod());
        });

        const int OcclusionCull = 1 << 1, Stereo = 1 << 4;
        public static SrpCullContext HdrpContext = null;
        public static bool Ready => cull != null && options != null && write != null &&
            matrix != null && mask != null && planes != null && orthographic != null;

        static Read<T> Getter<T>(string name)
        {
            var property = typeof(TParams).GetProperty(name);
            if (property == null) return null;
            var type = property.PropertyType;
            if (name == "cullingOptions")
            {
                if (!type.IsEnum || Enum.GetUnderlyingType(type) != typeof(int) ||
                    !Equals(type.GetField("OcclusionCull")?.GetRawConstantValue(), OcclusionCull) ||
                    !Equals(type.GetField("Stereo")?.GetRawConstantValue(), Stereo)) return null;
            }
            else if (type != typeof(T)) return null;
            return SrpReflection.TryCompile<Read<T>>("Ugevr_Read_" + name, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, property.GetGetMethod());
            });
        }

        public static TResult Urp(ref TContext context, ref TParams parameters) =>
            Invoke(UrpCullCallInterceptor<TContext, TParams, TResult>.ActiveContext, null, ref context, ref parameters);

        public static TResult Hdrp(ref TContext context, ref TParams parameters, Camera camera) =>
            Invoke(HdrpContext, camera, ref context, ref parameters);

        static TResult Invoke(SrpCullContext owner, Camera camera, ref TContext context, ref TParams parameters)
        {
            if (owner == null || !owner.TryBeginUnionCull(camera))
                return cull(ref context, ref parameters);

            // Keep the caller's parameters intact even if native Cull throws.
            TParams local = parameters;
            bool safe = false, requested = false;
            try
            {
                int flags = options(ref local);
                requested = (flags & OcclusionCull) != 0;
                if ((flags & Stereo) == 0 && planes(ref local) == 6 && !orthographic(ref local) &&
                    owner.MatchesUnion(matrix(ref local), mask(ref local)))
                {
                    if (!requested)
                        safe = true;
                    else if (owner.AllowOcclusionRemoval)
                    {
                        write(ref local, flags & ~OcclusionCull);
                        safe = options(ref local) == (flags & ~OcclusionCull);
                    }
                }
            }
            catch { safe = false; }
            if (!safe)
            {
                owner.NoteCullOptions(false, requested);
                return cull(ref context, ref parameters);
            }
            TResult result = cull(ref context, ref local);
            owner.NoteCullOptions(true, requested);
            return result;
        }

        // HDRP TryCull receives its parameters by value and can change them before
        // calling Cull. Rewrite only a unique scene call in that static method.
        public static IEnumerable<CodeInstruction> RewriteHdrp(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int index = -1;
            for (int i = 0; i < code.Count; ++i)
            {
                if (code[i].opcode != OpCodes.Call || !Equals(code[i].operand, native)) continue;
                if (index >= 0 || code[i].blocks.Count != 0) return code;
                index = i;
            }
            if (index >= 0)
            {
                code[index] = new CodeInstruction(code[index]) { opcode = OpCodes.Ldarg_0, operand = null };
                code.Insert(index + 1, new CodeInstruction(OpCodes.Call,
                    typeof(SrpNativeCull<TContext, TParams, TResult>).GetMethod(nameof(Hdrp))));
            }
            return code;
        }
    }

    // Harmony may rebuild the method when another mod patches it. Keep the
    // call mapping alive for exactly as long as our pipeline hook is installed.
    internal sealed class SrpCullHook : IDisposable
    {
        readonly MethodInfo target, replacement;
        readonly FieldInfo activeContext;
        readonly Type guard;
        readonly FieldInfo hdrpContext;
        internal readonly SrpCullContext Context;
        readonly SrpHookSet patches;
        readonly object pipeline;
        bool matched;
        internal bool Valid { get; private set; }

        internal static MethodInfo FindRenderMethod(Type pipelineType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = pipelineType.GetMethods(flags);
            MethodInfo arrayOverload = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != contextType) continue;
                if (ps[1].ParameterType.IsGenericType &&
                    ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>) &&
                    ps[1].ParameterType.GetGenericArguments()[0] == typeof(Camera))
                    return m;
                if (ps[1].ParameterType == typeof(Camera[]))
                    arrayOverload = m;
            }
            return arrayOverload;
        }

        internal SrpCullHook(object pipeline, SrpHookSet patches,
            Type interceptor, MethodInfo target, Delegate original)
        {
            this.pipeline = pipeline;
            this.patches = patches;
            this.target = target;
            replacement = interceptor.GetMethod("Intercept");
            activeContext = interceptor.GetField("ActiveContext");
            Context = (SrpCullContext)Activator.CreateInstance(activeContext.FieldType);
            bool hdrp = target.IsStatic;
            var args = target.GetParameters();
            var context = hdrp ? args[2].ParameterType : target.DeclaringType;
            var parameters = hdrp ? args[4].ParameterType : args[0].ParameterType.GetElementType();
            var native = context.GetMethod("Cull", new[] { parameters.MakeByRefType() });
            guard = typeof(SrpNativeCull<,,>).MakeGenericType(context, parameters, native.ReturnType);
            if ((bool)guard.GetProperty("Ready").GetValue(null, null))
            {
                if (hdrp) hdrpContext = guard.GetField("HdrpContext");
                else original = Delegate.CreateDelegate(original.GetType(), guard.GetMethod("Urp"));
                Context.HasParameterGuard = true;
            }
            interceptor.GetField("Original").SetValue(null, original);
            activeContext.SetValue(null, Context);
        }

        // HDRP calls TryCull directly in Render. URP calls Cull inside RenderSingleCamera.
        // In either case, only the outer Render owns the lifetime of the native results.
        internal void Install(Type bridge, MethodInfo render, MethodInfo inner = null,
            MethodInfo innerPrefix = null, MethodInfo innerFinalizer = null)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var prefix = bridge.GetMethod("BeforeRender", flags);
            var finalizer = bridge.GetMethod("AfterRender", flags);
            var rewrite = bridge.GetMethod("TranspileCull", flags);
            if (prefix == null || finalizer == null || rewrite == null) return;
            if (hdrpContext != null)
            {
                hdrpContext.SetValue(null, Context);
                patches.Patch(target, transpiler: guard.GetMethod("RewriteHdrp"));
            }
            patches.Patch(render, prefix, finalizer: finalizer, transpiler: inner == null ? rewrite : null);
            if (inner != null) patches.Patch(inner, prefix: innerPrefix, transpiler: rewrite, finalizer: innerFinalizer);
            Valid = matched;
        }

        internal void BeginRender()
        {
            if (Valid) Context.BeginRender();
        }

        internal bool Capture(ulong token, ref object handle) =>
            UnityPipelineAccess.IsCurrent(pipeline) && Context.Capture(token, ref handle);

        internal bool Bind(ulong token, object handle) =>
            UnityPipelineAccess.IsCurrent(pipeline) && Context.Bind(token, handle);

        internal IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            matched = false;
            var output = new List<CodeInstruction>();
            foreach (var instr in instructions)
            {
                if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
                    Equals(instr.operand, target))
                {
                    matched = true;
                    output.Add(new CodeInstruction(instr) { opcode = OpCodes.Call, operand = replacement });
                }
                else output.Add(instr);
            }
            return output;
        }

        public void Dispose()
        {
            Valid = false;
            Context.Close();
            try
            {
                // A detour already on the stack can still call the original.
                if (hdrpContext != null && ReferenceEquals(hdrpContext.GetValue(null), Context))
                    hdrpContext.SetValue(null, null);
                if (ReferenceEquals(activeContext.GetValue(null), Context))
                    activeContext.SetValue(null, null);
            }
            catch { }
            patches.Dispose();
        }
    }
}
