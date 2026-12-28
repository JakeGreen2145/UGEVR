using System;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    // Pure IL walker for locating MethodInfo references on Call / Callvirt / Ldftn instructions
    // using only standard System.Reflection.Emit metadata (works on Mono net35 and CoreCLR .NET 10).
    internal static class HdrpMethodBodyScanner
    {
        static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
        static readonly OpCode[] MultiByteOpCodes = new OpCode[256];
        static readonly bool[] SingleByteValid = new bool[256];
        static readonly bool[] MultiByteValid = new bool[256];

        static HdrpMethodBodyScanner()
        {
            var fields = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < fields.Length; ++i)
            {
                if (fields[i].FieldType != typeof(OpCode)) continue;
                var op = (OpCode)fields[i].GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100)
                {
                    SingleByteOpCodes[v] = op;
                    SingleByteValid[v] = true;
                }
                else if ((v & 0xFF00) == 0xFE00)
                {
                    byte lo = (byte)(v & 0xFF);
                    MultiByteOpCodes[lo] = op;
                    MultiByteValid[lo] = true;
                }
            }
        }

        public static bool ContainsCallTo(MethodInfo caller, MethodInfo target) =>
            target != null && Scan(caller, target, null, calls: true, requireUnique: false) != null;

        public static bool ContainsCallMatching(MethodInfo caller, Func<MethodInfo, bool> predicate) =>
            predicate != null && Scan(caller, null, predicate, calls: true, requireUnique: false) != null;

        public static MethodInfo FindUniqueCallTarget(MethodInfo caller, Func<MethodInfo, bool> predicate) =>
            predicate == null ? null : Scan(caller, null, predicate, calls: true, requireUnique: true);

        public static MethodInfo FindUniqueLdftnTarget(MethodInfo container, Func<MethodInfo, bool> predicate) =>
            predicate == null ? null : Scan(container, null, predicate, calls: false, requireUnique: true);

        // A direct call is sufficient evidence for interception. A deferred
        // RenderGraph callback or unique call target must be unambiguous across the entire method.
        static MethodInfo Scan(MethodInfo container, MethodInfo call, Func<MethodInfo, bool> predicate,
            bool calls, bool requireUnique)
        {
            var il = container?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length == 0) return null;
            var module = container.Module;
            var typeArgs = container.DeclaringType != null && container.DeclaringType.IsGenericType
                ? container.DeclaringType.GetGenericArguments()
                : Type.EmptyTypes;
            var methodArgs = container.IsGenericMethod ? container.GetGenericArguments() : Type.EmptyTypes;

            MethodInfo found = null;
            int i = 0;
            while (i < il.Length)
            {
                if (!TryReadOpCode(il, ref i, out OpCode op))
                    return null;

                if (calls ? (op == OpCodes.Call || op == OpCodes.Callvirt) : op == OpCodes.Ldftn)
                {
                    if (i + 4 > il.Length) return null;
                    int token = BitConverter.ToInt32(il, i);
                    i += 4;
                    try
                    {
                        var resolved = module.ResolveMethod(token, typeArgs, methodArgs) as MethodInfo;
                        if (resolved == null) continue;
                        if (call != null)
                        {
                            if (IsSameMethod(resolved, call)) return resolved;
                        }
                        else if (predicate(resolved))
                        {
                            if (!requireUnique) return resolved;
                            if (found != null && !IsSameMethod(found, resolved))
                                return null;
                            found = resolved;
                        }
                    }
                    catch { }
                    continue;
                }

                if (!TrySkipOperand(il, ref i, op.OperandType))
                    return null;
            }
            return found;
        }

        static bool IsSameMethod(MethodInfo a, MethodInfo b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.MetadataToken == b.MetadataToken && ReferenceEquals(a.Module, b.Module);
        }

        static bool TryReadOpCode(byte[] il, ref int i, out OpCode op)
        {
            byte b = il[i++];
            if (b == 0xFE)
            {
                if (i >= il.Length)
                {
                    op = default(OpCode);
                    return false;
                }
                byte b2 = il[i++];
                if (!MultiByteValid[b2])
                {
                    op = default(OpCode);
                    return false;
                }
                op = MultiByteOpCodes[b2];
                return true;
            }
            if (!SingleByteValid[b])
            {
                op = default(OpCode);
                return false;
            }
            op = SingleByteOpCodes[b];
            return true;
        }

        static bool TrySkipOperand(byte[] il, ref int i, OperandType operandType)
        {
            switch (operandType)
            {
                case OperandType.InlineNone:
                    return true;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    return i <= il.Length;
                case OperandType.InlineVar:
                    i += 2;
                    return i <= il.Length;
                case OperandType.InlineBrTarget:
                case OperandType.InlineField:
                case OperandType.InlineI:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                case OperandType.ShortInlineR:
                    i += 4;
                    return i <= il.Length;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    return i <= il.Length;
                case OperandType.InlineSwitch:
                    if (i + 4 > il.Length) return false;
                    int count = BitConverter.ToInt32(il, i);
                    i += 4;
                    if (count < 0) return false;
                    long bytes = (long)count * 4L;
                    if (bytes > il.Length - i) return false;
                    i += (int)bytes;
                    return true;
                default:
                    return false;
            }
        }
    }
}
