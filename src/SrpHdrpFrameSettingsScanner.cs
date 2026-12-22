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
    public sealed class SrpHdrpFrameSettingsScanner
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
            public readonly Func<object, bool> GetEnabled;
            public readonly Action<object, bool> SetEnabled;

            public FieldBinding(string fieldName, Func<object, bool> getEnabled, Action<object, bool> setEnabled)
            {
                FieldName = fieldName;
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

        struct CameraDataCacheEntry
        {
            public int CameraInstanceId;
            public bool Occupied;
            public UnityEngine.Object Data;
        }

        const int CameraDataCacheCapacity = 4;

        readonly Type hdCameraDataType;
        readonly Func<Camera, object> getCameraData;
        readonly bool usingUnityGetComponent;
        readonly Func<object, bool> getCustomRenderingSettings;
        readonly FieldBinding[] fieldBindings;
        readonly CameraDataCacheEntry[] cameraDataCache;
        int nextCameraDataCacheSlot;

        public bool IsBindingValid => getCameraData != null && getCustomRenderingSettings != null && fieldBindings.Length > 0;
        public int BoundHazardFieldCount => fieldBindings.Length;

        public void ClearCameraDataCache()
        {
            if (cameraDataCache == null) return;
            for (int i = 0; i < cameraDataCache.Length; ++i)
                cameraDataCache[i] = default(CameraDataCacheEntry);
            nextCameraDataCacheSlot = 0;
        }

        object ResolveCameraData(Camera camera)
        {
            if (camera == null || getCameraData == null) return null;
            if (!usingUnityGetComponent)
                return getCameraData(camera);

            int id = camera.GetInstanceID();
            for (int i = 0; i < cameraDataCache.Length; ++i)
            {
                if (cameraDataCache[i].Occupied && cameraDataCache[i].CameraInstanceId == id)
                {
                    var cached = cameraDataCache[i].Data;
                    if (cached != null)
                        return cached;
                    cameraDataCache[i] = default(CameraDataCacheEntry);
                    break;
                }
            }

            object resolved = getCameraData(camera);
            var unityObj = resolved as UnityEngine.Object;
            if (unityObj != null)
            {
                int slot = -1;
                for (int i = 0; i < cameraDataCache.Length; ++i)
                {
                    if (!cameraDataCache[i].Occupied || cameraDataCache[i].CameraInstanceId == id)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                {
                    slot = nextCameraDataCacheSlot;
                    nextCameraDataCacheSlot = (nextCameraDataCacheSlot + 1) % cameraDataCache.Length;
                }
                cameraDataCache[slot] = new CameraDataCacheEntry
                {
                    CameraInstanceId = id,
                    Occupied = true,
                    Data = unityObj
                };
            }
            return resolved;
        }

        public bool IsCustomRenderingSettingsEnabled(Camera camera)
        {
            if (camera == null || !IsBindingValid) return false;
            try
            {
                object hdData = ResolveCameraData(camera);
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
            this.hdCameraDataType = hdCameraDataType;
            fieldBindings = new FieldBinding[0];
            usingUnityGetComponent = cameraDataLookup == null;
            if (usingUnityGetComponent)
                cameraDataCache = new CameraDataCacheEntry[CameraDataCacheCapacity];
            if (hdCameraDataType == null) return;

            getCameraData = cameraDataLookup ?? BindUnityGetComponent(hdCameraDataType);
            getCustomRenderingSettings = BindBoolMember(hdCameraDataType, "customRenderingSettings");
            if (getCameraData == null || getCustomRenderingSettings == null) return;

            var frameSettingsField = hdCameraDataType.GetField(
                "renderingPathCustomFrameSettings",
                BindingFlags.Instance | BindingFlags.Public);
            if (frameSettingsField == null) return;

            var frameSettingsType = frameSettingsField.FieldType;
            MethodInfo isEnabledMethod = null;
            MethodInfo setEnabledMethod = null;
            Type fieldEnumType = null;

            var methods = frameSettingsType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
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
                var getter = CompileFrameSettingsGetter(hdCameraDataType, frameSettingsField, isEnabledMethod, enumInt, name);
                var setter = CompileFrameSettingsSetter(hdCameraDataType, frameSettingsField, setEnabledMethod, enumInt, name);
                if (getter != null && setter != null)
                    list.Add(new FieldBinding(name, getter, setter));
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
                object hdData = ResolveCameraData(camera);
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

        static Func<object, bool> CompileFrameSettingsGetter(
            Type hdCameraDataType,
            FieldInfo frameSettingsField,
            MethodInfo isEnabledMethod,
            int enumInt,
            string fieldName)
        {
            try
            {
                var dm = new DynamicMethod(
                    "HdrpFSGet_" + fieldName,
                    typeof(bool),
                    new[] { typeof(object) },
                    hdCameraDataType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, hdCameraDataType);
                if (frameSettingsField.FieldType.IsValueType)
                    il.Emit(OpCodes.Ldflda, frameSettingsField);
                else
                    il.Emit(OpCodes.Ldfld, frameSettingsField);
                il.Emit(OpCodes.Ldc_I4, enumInt);
                il.Emit(OpCodes.Call, isEnabledMethod);
                il.Emit(OpCodes.Ret);
                return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
            }
            catch
            {
                return null;
            }
        }

        static Action<object, bool> CompileFrameSettingsSetter(
            Type hdCameraDataType,
            FieldInfo frameSettingsField,
            MethodInfo setEnabledMethod,
            int enumInt,
            string fieldName)
        {
            try
            {
                var dm = new DynamicMethod(
                    "HdrpFSSet_" + fieldName,
                    typeof(void),
                    new[] { typeof(object), typeof(bool) },
                    hdCameraDataType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, hdCameraDataType);
                if (frameSettingsField.FieldType.IsValueType)
                    il.Emit(OpCodes.Ldflda, frameSettingsField);
                else
                    il.Emit(OpCodes.Ldfld, frameSettingsField);
                il.Emit(OpCodes.Ldc_I4, enumInt);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, setEnabledMethod);
                il.Emit(OpCodes.Ret);
                return (Action<object, bool>)dm.CreateDelegate(typeof(Action<object, bool>));
            }
            catch
            {
                return null;
            }
        }

        static Func<object, bool> BindBoolMember(Type type, string name)
        {
            var prop = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.CanRead)
                return SrpReflection.BindGetter<bool>(prop.DeclaringType, prop);
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(bool))
            {
                try
                {
                    var dm = new DynamicMethod(
                        "GetHdrpBool_" + type.Name + "_" + name,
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
                catch
                {
                    return target => (bool)field.GetValue(target);
                }
            }
            return null;
        }

        static Func<Camera, object> BindUnityGetComponent(Type componentType)
        {
            var method = typeof(Camera).GetMethod("GetComponent", new[] { typeof(Type) });
            if (method == null || method.IsStatic) return null;
            var typed = (Func<Camera, Type, Component>)Delegate.CreateDelegate(
                typeof(Func<Camera, Type, Component>), method);
            return cam => cam != null ? typed(cam, componentType) : null;
        }
    }
}
