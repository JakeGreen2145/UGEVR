using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // Each guard owns its bindings. Keep the last type hot and evict in insertion order.
    internal sealed class SrpBindingCache<T>
    {
        struct Entry
        {
            public Type Type;
            public T Binding;
        }

        readonly Entry[] entries;
        readonly Func<Type, T> build;
        int count;
        int last;
        int nextEviction;

        public long Misses { get; set; }

        public SrpBindingCache(int capacity, Func<Type, T> build)
        {
            entries = new Entry[capacity];
            this.build = build;
        }

        public ref T Get(Type type)
        {
            if (ReferenceEquals(entries[last].Type, type))
                return ref entries[last].Binding;

            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(entries[i].Type, type))
                {
                    last = i;
                    return ref entries[i].Binding;
                }
            }

            ++Misses;
            T binding = build(type);
            if (count < entries.Length)
                last = count++;
            else
            {
                last = nextEviction;
                nextEviction = (nextEviction + 1) % entries.Length;
            }
            entries[last] = new Entry { Type = type, Binding = binding };
            return ref entries[last].Binding;
        }
    }

    // Bind on discovery so each eye can read and restore state without boxing.
    internal static class SrpGuardBindings
    {
        internal struct ResolvedMember
        {
            public MethodInfo GetMethod;
            public FieldInfo Field;
            public Type MemberType;
            public bool IsNested;
            public bool Found => GetMethod != null || Field != null;
        }

        internal static ResolvedMember ResolveIntOrEnumMember(Type type, string name, bool nested)
            => ResolveMember(type, name, typeof(int), nested);

        internal static ResolvedMember ResolveBoolMember(Type type, string name, bool nested)
            => ResolveMember(type, name, typeof(bool), nested);

        internal static ResolvedMember ResolveFloatMember(Type type, string name, bool nested)
            => ResolveMember(type, name, typeof(float), nested);

        static bool Matches(Type actual, Type expected)
            => expected == null || actual == expected || (expected == typeof(int) && actual.IsEnum);

        internal static ResolvedMember ResolveMember(Type type, string name, Type expected = null, bool nested = false)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && Matches(prop.PropertyType, expected))
                {
                    var getter = prop.GetGetMethod(false);
                    if (getter != null && getter.GetParameters().Length == 0)
                        return new ResolvedMember { GetMethod = getter, MemberType = prop.PropertyType, IsNested = nested };
                }
                var field = type.GetField(name, flags);
                if (field != null && Matches(field.FieldType, expected))
                    return new ResolvedMember { Field = field, MemberType = field.FieldType, IsNested = nested };
            }
            catch { } // Ambiguous or unavailable metadata leaves the optional feature unbound.
            return default(ResolvedMember);
        }

        internal struct HdrFormats
        {
            ulong mask;
            int[] other;

            public bool Contains(int value)
            {
                if ((uint)value < 64u)
                    return (mask & (1UL << value)) != 0;
                return other != null && Array.IndexOf(other, value) >= 0;
            }

            public static bool TryBind(Type enumType, out HdrFormats formats)
            {
                formats = default(HdrFormats);
                var names = new[] { "R11G11B10", "R16G16B16A16", "R11G11B10Float", "R16G16B16A16Float" };
                foreach (string name in names)
                {
                    try
                    {
                        if (!Enum.IsDefined(enumType, name)) continue;
                        int value = Convert.ToInt32(Enum.Parse(enumType, name));
                        if ((uint)value < 64u)
                            formats.mask |= 1UL << value;
                        else
                        {
                            int index = formats.other == null ? 0 : formats.other.Length;
                            Array.Resize(ref formats.other, index + 1);
                            formats.other[index] = value;
                        }
                    }
                    catch { } // Ignore values outside the supported integer range.
                }
                return formats.mask != 0 || formats.other != null;
            }
        }

        internal static bool IsNullOrDestroyed(object obj)
        {
            if (obj == null) return true;
            var uo = obj as UnityEngine.Object;
            return !ReferenceEquals(uo, null) && uo == null;
        }

        internal static void BindBoolMember(
            Type type,
            string memberName,
            out Func<object, bool> getter,
            out Action<object, bool> setter)
        {
            getter = null;
            setter = null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;

            var prop = type.GetProperty(memberName, flags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.CanRead && prop.CanWrite)
            {
                var gm = prop.GetGetMethod(false);
                var sm = prop.GetSetMethod(false);
                if (gm != null && !gm.IsStatic && sm != null && !sm.IsStatic)
                {
                    getter = SrpReflection.BindGetter<bool>(prop.DeclaringType, prop);
                    setter = CompileBoolPropertySetter(prop.DeclaringType, sm);
                    return;
                }
            }

            var field = type.GetField(memberName, flags);
            if (field != null && field.FieldType == typeof(bool))
            {
                getter = CompileBoolFieldGetter(field);
                setter = CompileBoolFieldSetter(field);
            }
        }

        static Action<object, bool> CompileBoolPropertySetter(Type declaringType, MethodInfo setMethod)
        {
            var dm = new DynamicMethod(
                "Ugevr_Srp_SetProp_" + declaringType.Name,
                typeof(void),
                new[] { typeof(object), typeof(bool) },
                declaringType,
                true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(setMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, setMethod);
            il.Emit(OpCodes.Ret);
            return (Action<object, bool>)dm.CreateDelegate(typeof(Action<object, bool>));
        }

        static Func<object, bool> CompileBoolFieldGetter(FieldInfo field)
        {
            var dm = new DynamicMethod(
                "Ugevr_Srp_GetFld_" + field.DeclaringType.Name,
                typeof(bool),
                new[] { typeof(object) },
                field.DeclaringType,
                true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, field.DeclaringType);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
        }

        static Action<object, bool> CompileBoolFieldSetter(FieldInfo field)
        {
            var dm = new DynamicMethod(
                "Ugevr_Srp_SetFld_" + field.DeclaringType.Name,
                typeof(void),
                new[] { typeof(object), typeof(bool) },
                field.DeclaringType,
                true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, field.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, field);
            il.Emit(OpCodes.Ret);
            return (Action<object, bool>)dm.CreateDelegate(typeof(Action<object, bool>));
        }
    }

    // The parity validator and MSAA guard must agree on optional Unity members and HDR formats.
    internal static class SrpEyeTargetFormat
    {
        internal static readonly Func<RenderTexture, int> GetAntiAliasing = BindOptionalIntGetter("antiAliasing", 1);
        internal static readonly Func<RenderTexture, int> GetDepthBits = BindOptionalIntGetter("depth", 24);
        static readonly int[] HdrFormatCodes = BuildHdrFormatCodes();
        static readonly ulong HdrFormatMask = BuildHdrFormatMask(HdrFormatCodes);
        static readonly bool HasHighHdrFormatCodes = CheckHighHdrFormatCodes(HdrFormatCodes);

        internal static bool IsHdrFormatCode(int formatCode)
        {
            if ((uint)formatCode < 64u)
                return (HdrFormatMask & (1UL << formatCode)) != 0UL;
            if (!HasHighHdrFormatCodes)
                return false;
            for (int i = 0; i < HdrFormatCodes.Length; ++i)
            {
                if (HdrFormatCodes[i] == formatCode)
                    return true;
            }
            return false;
        }

        static ulong BuildHdrFormatMask(int[] codes)
        {
            ulong mask = 0UL;
            for (int i = 0; i < codes.Length; ++i)
            {
                int c = codes[i];
                if ((uint)c < 64u)
                    mask |= (1UL << c);
            }
            return mask;
        }

        static bool CheckHighHdrFormatCodes(int[] codes)
        {
            for (int i = 0; i < codes.Length; ++i)
            {
                if ((uint)codes[i] >= 64u)
                    return true;
            }
            return false;
        }

        static int[] BuildHdrFormatCodes()
        {
            var names = new[]
            {
                "ARGBHalf",
                "ARGBFloat",
                "DefaultHDR",
                "RGB111110Float",
                "RGHalf",
                "RGFloat",
                "RGBAUShort"
            };
            var found = new int[names.Length];
            int count = 0;
            var enumType = typeof(RenderTextureFormat);
            for (int i = 0; i < names.Length; ++i)
            {
                try
                {
                    if (Enum.IsDefined(enumType, names[i]))
                        found[count++] = Convert.ToInt32(Enum.Parse(enumType, names[i]));
                }
                catch { }
            }
            var result = new int[count];
            for (int i = 0; i < count; ++i)
                result[i] = found[i];
            return result;
        }

        static Func<RenderTexture, int> BindOptionalIntGetter(string memberName, int fallbackValue)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                var prop = typeof(RenderTexture).GetProperty(memberName, flags);
                if (prop != null && prop.PropertyType == typeof(int) && prop.CanRead)
                {
                    var getter = prop.GetGetMethod(false);
                    if (getter != null && !getter.IsStatic)
                        return (Func<RenderTexture, int>)Delegate.CreateDelegate(typeof(Func<RenderTexture, int>), getter);
                }
                var field = typeof(RenderTexture).GetField(memberName, flags);
                if (field != null && field.FieldType == typeof(int))
                {
                    var dm = new DynamicMethod("Ugevr_Rt_" + memberName, typeof(int), new[] { typeof(RenderTexture) }, typeof(SrpEyeTargetFormat), true);
                    var il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, field);
                    il.Emit(OpCodes.Ret);
                    return (Func<RenderTexture, int>)dm.CreateDelegate(typeof(Func<RenderTexture, int>));
                }
            }
            catch { }
            return _ => fallbackValue;
        }
    }
}
