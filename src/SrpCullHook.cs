using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // Harmony may rebuild the method when another mod patches it. Keep the
    // call mapping alive for exactly as long as our pipeline hook is installed.
    internal sealed class SrpCullHook : IDisposable
    {
        readonly MethodInfo target, replacement;
        readonly FieldInfo activeContext;
        internal readonly SrpCullContext Context;
        readonly SrpHookSet patches;
        readonly object pipeline;
        readonly SrpXrLayout layout;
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

        internal SrpCullHook(object pipeline, SrpXrLayout layout, SrpHookSet patches,
            Type interceptor, MethodInfo target, Delegate original)
        {
            this.pipeline = pipeline;
            this.layout = layout;
            this.patches = patches;
            this.target = target;
            replacement = interceptor.GetMethod("Intercept");
            activeContext = interceptor.GetField("ActiveContext");
            Context = (SrpCullContext)Activator.CreateInstance(activeContext.FieldType);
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
                if (ReferenceEquals(activeContext.GetValue(null), Context))
                    activeContext.SetValue(null, null);
            }
            catch { }
            layout?.Clear();
            patches.Dispose();
        }
    }
}
