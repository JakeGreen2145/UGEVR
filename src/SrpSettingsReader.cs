using System;
using System.Reflection.Emit;
using static Ugevr.SrpGuardBindings;

namespace Ugevr
{
    // Compile one read per asset type. Both the outer settings and any nested
    // group must be observed once, even when their getters return fresh structs.
    internal sealed class SrpSettingsReader<T> where T : struct
    {
        internal delegate bool Read(object asset, ref T values);

        readonly DynamicMethod method;
        readonly ILGenerator il;
        readonly LocalBuilder asset, settings;
        readonly Label missing;

        internal SrpSettingsReader(Type type, ResolvedMember outer, ResolvedMember group = default)
        {
            method = SrpReflection.NewMethod(typeof(Read), "Read_" + typeof(T).Name + "_" + type.Name);
            il = method.GetILGenerator();
            missing = il.DefineLabel();
            asset = il.DeclareLocal(type);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(type.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, type);
            il.Emit(OpCodes.Stloc, asset);
            settings = Open(Open(asset, outer), group);
        }

        LocalBuilder Open(LocalBuilder owner, ResolvedMember member)
        {
            if (!member.Found) return owner;
            // Invoke struct getters on a snapshot, never on the game's live field.
            var local = il.DeclareLocal(member.MemberType);
            Load(owner, member);
            il.Emit(OpCodes.Stloc, local);
            if (!member.MemberType.IsValueType)
            {
                il.Emit(OpCodes.Ldloc, local);
                il.Emit(OpCodes.Brfalse, missing);
            }
            return local;
        }

        void Load(LocalBuilder owner, ResolvedMember member)
        {
            bool value = owner.LocalType.IsValueType;
            il.Emit(value ? OpCodes.Ldloca : OpCodes.Ldloc, owner);
            if (member.Field != null) il.Emit(OpCodes.Ldfld, member.Field);
            else il.Emit(value ? OpCodes.Call : OpCodes.Callvirt, member.GetMethod);
        }

        // Missing optional members leave the caller's defaults intact.
        internal void Copy(ResolvedMember member, string destination)
        {
            if (!member.Found) return;
            var field = typeof(T).GetField(destination);
            var type = member.MemberType;
            if (field == null || (field.FieldType != type &&
                !(field.FieldType == typeof(int) && (type.IsEnum || type == typeof(bool)))))
                throw new InvalidOperationException("Incompatible SRP setting " + destination);
            il.Emit(OpCodes.Ldarg_1);
            Load(member.IsNested ? settings : asset, member);
            if (type.IsEnum) il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Stfld, field);
        }

        internal Read Finish()
        {
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(missing);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            return (Read)method.CreateDelegate(typeof(Read));
        }
    }

    internal static class SrpRenderScale
    {
        internal static bool Valid(float value) => value > 0f && value <= float.MaxValue;
        internal static bool IsUnit(float value) => Math.Abs(value - 1f) <= 0.001f;
    }

    internal struct SrpTargetSettings
    {
        public int Msaa, Hdr, Cascades, Xr;
        public float Scale;
    }

    // The target guard needs only MSAA and HDR. Single-pass detection also
    // reads XR, cascade count and scale. Never run unrelated getters for a guard.
    internal struct SrpTargetBinding
    {
        internal RenderPipelineKind Kind;
        SrpSettingsReader<SrpTargetSettings>.Read read;
        HdrFormats hdrFormats;
        bool usesFormat;

        internal static SrpTargetBinding Targets(Type type) => Bind(type, false);
        internal static SrpTargetBinding Capabilities(Type type) => Bind(type, true);

        static SrpTargetBinding Bind(Type type, bool capabilities)
        {
            var binding = new SrpTargetBinding {
                Kind = SrpPipelineClassifier.ClassifyType(type)
            };
            if (type.IsValueType) return binding;

            var msaa = ResolveIntOrEnumMember(type, "msaaSampleCount", false);
            var hdr = ResolveBoolMember(type, "supportsHDR", false);
            var scale = capabilities ? ResolveFloatMember(type, "renderScale", false) : default;
            var cascades = capabilities ? ResolveIntOrEnumMember(type, "shadowCascadeCount", false) : default;
            var xr = capabilities ? ResolveBoolMember(type, "supportsSinglePassInstanced", false) : default;
            if (capabilities && !xr.Found) xr = ResolveBoolMember(type, "supportXR", false);

            var outer = ResolveMember(type, "currentPlatformRenderPipelineSettings");
            if (outer.Found)
            {
                var settings = outer.MemberType;
                if (!msaa.Found) msaa = ResolveIntOrEnumMember(settings, "msaaSampleCount", true);
                if (!hdr.Found) hdr = ResolveBoolMember(settings, "supportsHDR", true);
                if (!hdr.Found)
                {
                    var format = ResolveIntOrEnumMember(settings, "colorBufferFormat", true);
                    if (format.Found && format.MemberType.IsEnum && HdrFormats.TryBind(format.MemberType, out binding.hdrFormats))
                    {
                        hdr = format;
                        binding.usesFormat = true;
                    }
                }
                if (capabilities && !cascades.Found) cascades = ResolveIntOrEnumMember(settings, "shadowCascadeCount", true);
                if (capabilities && !xr.Found) xr = ResolveBoolMember(settings, "supportXR", true);
                if (capabilities && !xr.Found) xr = ResolveBoolMember(settings, "supportsXR", true);
            }
            if (!msaa.Found || !hdr.Found) return binding;
            bool nested = msaa.IsNested || hdr.IsNested || cascades.IsNested || xr.IsNested;
            try
            {
                var reader = new SrpSettingsReader<SrpTargetSettings>(type, nested ? outer : default);
                reader.Copy(msaa, nameof(SrpTargetSettings.Msaa));
                reader.Copy(hdr, nameof(SrpTargetSettings.Hdr));
                reader.Copy(scale, nameof(SrpTargetSettings.Scale));
                reader.Copy(cascades, nameof(SrpTargetSettings.Cascades));
                reader.Copy(xr, nameof(SrpTargetSettings.Xr));
                binding.read = reader.Finish();
            }
            catch { } // Dynamic code can be unavailable on a restricted runtime.
            return binding;
        }

        internal bool TryRead(object asset, out SrpTargetSettings settings)
        {
            settings = new SrpTargetSettings { Msaa = 0, Hdr = 0, Scale = 1f, Cascades = 1, Xr = -1 };
            try { return read != null && read(asset, ref settings); }
            catch { return false; }
        }

        internal bool TryGetHdr(int raw, out bool enabled)
        {
            enabled = usesFormat ? hdrFormats.Contains(raw) : raw != 0;
            return !usesFormat || enabled;
        }
    }
}
