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

    // A Unity instance ID may be reused. Only a live component on the same
    // camera wrapper can satisfy a lookup. Never cache absent components.
    internal sealed class SrpCameraComponentCache
    {
        struct Entry
        {
            internal Camera Camera;
            internal int Id;
            internal object Data;
        }

        readonly Entry[] entries;
        readonly Func<Camera, object> lookup;
        int count, next, last;
        internal long Hits, Misses;

        internal SrpCameraComponentCache(Type type, Func<Camera, object> lookup, int capacity = 0)
        {
            this.lookup = lookup ?? SrpGuardBindings.CameraComponent(type);
            // Injected scanner lookups may change between calls. Only the
            // classifier explicitly requests caching its injected camera data.
            if (lookup == null || capacity > 0) entries = new Entry[capacity > 0 ? capacity : 4];
        }

        internal void Clear()
        {
            if (count != 0) Array.Clear(entries, 0, count);
            count = next = last = 0;
        }

        internal object Get(Camera camera) =>
            entries == null ? lookup(camera) : Get(camera, camera.GetInstanceID());

        internal object Get(Camera camera, int id)
        {
            int free = -1;
            for (int i = 0; i < count; ++i)
            {
                int slot = (last + i) % count;
                ref var entry = ref entries[slot];
                if (entry.Id == id && ReferenceEquals(entry.Camera, camera))
                {
                    if (SrpGuardBindings.IsNullOrDestroyed(entry.Data))
                    {
                        free = slot;
                        break;
                    }
                    ++Hits;
                    last = slot;
                    return entry.Data;
                }
                if (free < 0 && entry.Camera == null) free = slot;
            }
            ++Misses;
            var data = lookup(camera);
            if (SrpGuardBindings.IsNullOrDestroyed(data)) return null;
            if (free < 0 && count < entries.Length) free = count++;
            if (free < 0)
            {
                free = next;
                next = (next + 1) % entries.Length;
            }
            last = free;
            entries[free] = new Entry { Camera = camera, Id = id, Data = data };
            return data;
        }
    }

    // Bind on discovery so each eye can read and restore state without boxing.
    internal static class SrpGuardBindings
    {
        internal static Func<Camera, object> CameraComponent(Type type) =>
            camera => camera != null ? camera.GetComponent(type) : null;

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
