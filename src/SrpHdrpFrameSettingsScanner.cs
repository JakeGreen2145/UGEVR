using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    public readonly struct SrpHdrpFrameSettingsScanSummary
    {
        public readonly int CamerasInspected;
        public readonly int FieldsInspected;
        public readonly int TargetsRegistered;
        public readonly bool Succeeded;

        public SrpHdrpFrameSettingsScanSummary(
            int camerasInspected,
            int fieldsInspected,
            int targetsRegistered,
            bool succeeded)
        {
            CamerasInspected = camerasInspected;
            FieldsInspected = fieldsInspected;
            TargetsRegistered = targetsRegistered;
            Succeeded = succeeded;
        }
    }

    // Zero-hard-reference, reflection-cached scanner for HDRP HDAdditionalCameraData
    // FrameSettings bitmasks (MotionBlur, Vignette, ChromaticAberration, DepthOfField,
    // LensDistortion, FilmGrain, ScreenSpaceReflection/SSR, AmbientOcclusion/SSAO, Bloom).
    // Uses DynamicMethod ldflda in-place struct calls for 0 B hot-path reads/writes.
    public sealed partial class SrpHdrpFrameSettingsScanner
    {
        const string HdrpCameraDataTypeName =
            "UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime";

        static readonly string[] CandidateHazardFieldNames =
        {
            "MotionBlur",
            "Vignette",
            "ChromaticAberration",
            "DepthOfField",
            "LensDistortion",
            "FilmGrain",
            "SSR",
            "ScreenSpaceReflection",
            "SSAO",
            "AmbientOcclusion",
            "Bloom"
        };

        sealed class FieldBinding
        {
            public readonly string FieldName;
            public readonly int Index;
            public readonly Func<object, bool> GetEnabled;
            public readonly Action<object, bool> SetEnabled;

            public FieldBinding(string fieldName, int index, Func<object, bool> getEnabled, Action<object, bool> setEnabled)
            {
                FieldName = fieldName;
                Index = index;
                GetEnabled = getEnabled;
                SetEnabled = setEnabled;
            }
        }

        sealed class FrameSettingsToggleTarget : IHdrpFrameSettingsToggleTarget
        {
            readonly object hdCameraData;
            readonly FieldBinding binding;

            public FrameSettingsToggleTarget(object hdCameraData, FieldBinding binding)
            {
                this.hdCameraData = hdCameraData;
                this.binding = binding;
            }

            public bool active
            {
                get => binding.GetEnabled(hdCameraData);
                set => binding.SetEnabled(hdCameraData, value);
            }
        }

        readonly SrpCameraComponentCache cache;
        readonly Func<object, bool> getCustomRenderingSettings;
        readonly FieldBinding[] fieldBindings;
        readonly FieldBinding motionBlur;

        public bool IsBindingValid => cache != null && getCustomRenderingSettings != null && fieldBindings.Length > 0;
        public int BoundHazardFieldCount => fieldBindings.Length;

        public void ClearCameraDataCache() => cache?.Clear();

        public bool IsCustomRenderingSettingsEnabled(Camera camera)
        {
            if (camera == null || !IsBindingValid) return false;
            try
            {
                object hdData = cache.Get(camera);
                return hdData != null && getCustomRenderingSettings(hdData);
            }
            catch
            {
                return false;
            }
        }

        public static SrpHdrpFrameSettingsScanner CreateForUnity()
        {
            var type = Type.GetType(HdrpCameraDataTypeName, false);
            return new SrpHdrpFrameSettingsScanner(type, null);
        }

        public SrpHdrpFrameSettingsScanner(
            Type hdCameraDataType,
            Func<Camera, object> cameraDataLookup = null)
        {
            fieldBindings = new FieldBinding[0];
            if (hdCameraDataType == null) return;
            cache = new SrpCameraComponentCache(hdCameraDataType, cameraDataLookup);
            getCustomRenderingSettings = SrpReflection.BindMemberGetter<bool>(hdCameraDataType, "customRenderingSettings");
            if (getCustomRenderingSettings == null) return;

            const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var frameSettingsField = hdCameraDataType.GetField("m_RenderingPathCustomFrameSettings", instance)
                ?? hdCameraDataType.GetField("renderingPathCustomFrameSettings", instance);
            if (frameSettingsField == null) return;

            var frameSettingsType = frameSettingsField.FieldType;
            MethodInfo isEnabledMethod = null;
            MethodInfo setEnabledMethod = null;
            Type fieldEnumType = null;

            var methods = frameSettingsType.GetMethods(instance);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                var p = m.GetParameters();
                if (m.Name == "IsEnabled" && m.ReturnType == typeof(bool) && p.Length == 1 && p[0].ParameterType.IsEnum)
                {
                    isEnabledMethod = m;
                    fieldEnumType = p[0].ParameterType;
                }
                else if (m.Name == "SetEnabled" && m.ReturnType == typeof(void) && p.Length == 2 &&
                         p[0].ParameterType.IsEnum && p[1].ParameterType == typeof(bool))
                {
                    setEnabledMethod = m;
                }
            }

            if (isEnabledMethod == null || setEnabledMethod == null || fieldEnumType == null)
                return;

            var list = new List<FieldBinding>(CandidateHazardFieldNames.Length);
            for (int i = 0; i < CandidateHazardFieldNames.Length; ++i)
            {
                string name = CandidateHazardFieldNames[i];
                object enumValue;
                try
                {
                    if (!Enum.IsDefined(fieldEnumType, name)) continue;
                    enumValue = Enum.Parse(fieldEnumType, name);
                }
                catch { continue; }

                int enumInt = Convert.ToInt32(enumValue);
                var getter = CompileAccess<Func<object, bool>>(frameSettingsField, isEnabledMethod, enumInt, name);
                var setter = CompileAccess<Action<object, bool>>(frameSettingsField, setEnabledMethod, enumInt, name);
                if (getter == null || setter == null) continue;
                var binding = new FieldBinding(name, enumInt, getter, setter);
                list.Add(binding);
                if (name == "MotionBlur") motionBlur = binding;
            }
            fieldBindings = list.ToArray();
        }

        // Scans HDAdditionalCameraData on `camera` and registers reversible FrameSettings
        // toggle targets into `neutralizer` when customRenderingSettings is active.
        // Intended to run on camera or pipeline transitions, never per-frame.
        public SrpHdrpFrameSettingsScanSummary ScanAndRegister(Camera camera, PostFxNeutralizer neutralizer)
        {
            if (camera == null || neutralizer == null || !IsBindingValid)
                return default(SrpHdrpFrameSettingsScanSummary);

            int camerasInspected = 0;
            int fieldsInspected = 0;
            int targetsRegistered = 0;

            try
            {
                object hdData = cache.Get(camera);
                if (hdData == null)
                    return new SrpHdrpFrameSettingsScanSummary(0, 0, 0, true);

                ++camerasInspected;
                if (!getCustomRenderingSettings(hdData))
                    return new SrpHdrpFrameSettingsScanSummary(camerasInspected, 0, 0, true);

                for (int i = 0; i < fieldBindings.Length; ++i)
                {
                    var binding = fieldBindings[i];
                    ++fieldsInspected;
                    var toggle = new FrameSettingsToggleTarget(hdData, binding);
                    if (neutralizer.RegisterTarget(toggle, binding.FieldName))
                        ++targetsRegistered;
                }

                return new SrpHdrpFrameSettingsScanSummary(
                    camerasInspected,
                    fieldsInspected,
                    targetsRegistered,
                    true);
            }
            catch
            {
                return new SrpHdrpFrameSettingsScanSummary(
                    camerasInspected,
                    fieldsInspected,
                    targetsRegistered,
                    false);
            }
        }

        static T CompileAccess<T>(FieldInfo settings, MethodInfo method, int flag, string name) where T : Delegate
        {
            return SrpReflection.TryCompile<T>(method.Name + "_" + name, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, settings.DeclaringType);
                il.Emit(settings.FieldType.IsValueType ? OpCodes.Ldflda : OpCodes.Ldfld, settings);
                il.Emit(OpCodes.Ldc_I4, flag);
                if (method.ReturnType == typeof(void)) il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, method);
            });
        }
    }
}
