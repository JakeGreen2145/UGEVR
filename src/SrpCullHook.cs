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
        internal bool Matched { get; private set; }

        internal static MethodInfo FindRenderMethod(Type pipelineType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = pipelineType.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == contextType &&
                    (ps[1].ParameterType == typeof(Camera[]) ||
                     (ps[1].ParameterType.IsGenericType && ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>))))
                    return m;
            }
            return null;
        }

        internal SrpCullHook(Type interceptor, MethodInfo target, Delegate original)
        {
            this.target = target;
            replacement = interceptor.GetMethod("Intercept");
            activeContext = interceptor.GetField("ActiveContext");
            Context = (SrpCullContext)Activator.CreateInstance(activeContext.FieldType);
            interceptor.GetField("Original").SetValue(null, original);
            activeContext.SetValue(null, Context);
        }

        internal IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            Matched = false;
            var output = new List<CodeInstruction>();
            foreach (var instr in instructions)
            {
                if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
                    Equals(instr.operand, target))
                {
                    Matched = true;
                    output.Add(new CodeInstruction(instr) { opcode = OpCodes.Call, operand = replacement });
                }
                else output.Add(instr);
            }
            return output;
        }

        public void Dispose()
        {
            Context.Close();
            // A detour already on the stack can still call the original.
            if (ReferenceEquals(activeContext.GetValue(null), Context))
                activeContext.SetValue(null, null);
        }
    }
}
