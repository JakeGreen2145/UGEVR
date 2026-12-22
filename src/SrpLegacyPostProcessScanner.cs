using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    public readonly struct SrpLegacyPostProcessScanSummary
    {
        public readonly int CamerasInspected;
        public readonly int LayersActive;
        public readonly int VolumesInspected;
        public readonly int ProfilesScanned;
        public readonly int TargetsRegistered;
        public readonly bool Succeeded;

        public SrpLegacyPostProcessScanSummary(
            int camerasInspected,
            int layersActive,
            int volumesInspected,
            int profilesScanned,
            int targetsRegistered,
            bool succeeded)
        {
            CamerasInspected = camerasInspected;
            LayersActive = layersActive;
            VolumesInspected = volumesInspected;
            ProfilesScanned = profilesScanned;
            TargetsRegistered = targetsRegistered;
            Succeeded = succeeded;
        }
    }

    // Zero-hard-reference, reflection-cached scanner for Built-in RP legacy
    // Post-Processing Stack v2 (PostProcessLayer / PostProcessVolume).
    // Strictly reads non-cloning `sharedProfile` (or `profileRef`/`m_InternalProfile`)
    // — NEVER invokes Unity's cloning `.profile` getter — and neutralizes VR-hazardous
    // PostProcessEffectSettings (MotionBlur, Vignette, ChromaticAberration, DepthOfField,
    // LensDistortion, Grain, AmbientOcclusion) via compiled zero-alloc `enabled.value`
    // accessors with reverse-order rollback on eye-scope dispose or fault.
    public sealed class SrpLegacyPostProcessScanner
    {
        public const PostFxHazardKind DefaultLegacyPostProcessHazards =
            PostFxHazardKind.DefaultVrBreaking |
            PostFxHazardKind.DepthOfField |
            PostFxHazardKind.FilmGrain |
            PostFxHazardKind.AmbientOcclusion;

        static readonly string[] KnownLayerTypeNames =
        {
            "UnityEngine.Rendering.PostProcessing.PostProcessLayer, Unity.Postprocessing.Runtime",
            "UnityEngine.Rendering.PostProcessing.PostProcessLayer, Assembly-CSharp-firstpass"
        };

        static readonly string[] KnownVolumeTypeNames =
        {
            "UnityEngine.Rendering.PostProcessing.PostProcessVolume, Unity.Postprocessing.Runtime",
            "UnityEngine.Rendering.PostProcessing.PostProcessVolume, Assembly-CSharp-firstpass"
        };

        sealed class EffectToggleBinding
        {
            public readonly Func<object, object> GetEnabledParam;
            public readonly Func<object, bool> GetParamValue;
            public readonly Action<object, bool> SetParamValue;

            public EffectToggleBinding(
                Func<object, object> getEnabledParam,
                Func<object, bool> getParamValue,
                Action<object, bool> setParamValue)
            {
                GetEnabledParam = getEnabledParam;
                GetParamValue = getParamValue;
                SetParamValue = setParamValue;
            }
        }

        sealed class LegacyPostProcessToggleTarget : ILegacyPostProcessToggleTarget
        {
            readonly object enabledParam;
            readonly EffectToggleBinding binding;

            public LegacyPostProcessToggleTarget(object enabledParam, EffectToggleBinding binding)
            {
                this.enabledParam = enabledParam;
                this.binding = binding;
            }

            public bool active
            {
                get => binding.GetParamValue(enabledParam);
                set => binding.SetParamValue(enabledParam, value);
            }
        }

        struct CameraLayerCacheEntry
        {
            public int CameraInstanceId;
            public bool Occupied;
            public UnityEngine.Object Layer;
        }

        const int CameraLayerCacheCapacity = 4;

        readonly Type postProcessLayerType;
        readonly Type postProcessVolumeType;
        readonly Func<Camera, object> getCameraLayer;
        readonly bool usingUnityGetComponent;
        readonly Func<object, bool> getLayerEnabled;
        readonly Func<object, int> getLayerVolumeMask;
        readonly Func<Type, object[]> findVolumes;
        readonly Func<object, bool> getVolumeEnabled;
        readonly Func<object, int> getVolumeLayer;
        readonly Func<object, object> getSharedProfile;
        readonly Func<object, object> getProfileRef;

        readonly Dictionary<Type, Func<object, IList>> profileSettingsCache = new Dictionary<Type, Func<object, IList>>();
        readonly Dictionary<Type, EffectToggleBinding> effectBindingCache = new Dictionary<Type, EffectToggleBinding>();
        readonly HashSet<object> seenProfiles = new HashSet<object>();
        readonly CameraLayerCacheEntry[] cameraLayerCache;
        int nextCameraLayerCacheSlot;

        public void ClearCameraLayerCache()
        {
            if (cameraLayerCache == null) return;
            for (int i = 0; i < cameraLayerCache.Length; ++i)
                cameraLayerCache[i] = default(CameraLayerCacheEntry);
            nextCameraLayerCacheSlot = 0;
        }

        object ResolveCameraLayer(Camera camera)
        {
            if (camera == null || getCameraLayer == null) return null;
            if (!usingUnityGetComponent)
                return getCameraLayer(camera);

            int id = camera.GetInstanceID();
            for (int i = 0; i < cameraLayerCache.Length; ++i)
            {
                if (cameraLayerCache[i].Occupied && cameraLayerCache[i].CameraInstanceId == id)
                {
                    var cached = cameraLayerCache[i].Layer;
                    if (cached != null)
                        return cached;
                    cameraLayerCache[i] = default(CameraLayerCacheEntry);
                    break;
                }
            }

            object resolved = getCameraLayer(camera);
            var unityObj = resolved as UnityEngine.Object;
            if (unityObj != null)
            {
                int slot = -1;
                for (int i = 0; i < cameraLayerCache.Length; ++i)
                {
                    if (!cameraLayerCache[i].Occupied || cameraLayerCache[i].CameraInstanceId == id)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                {
                    slot = nextCameraLayerCacheSlot;
                    nextCameraLayerCacheSlot = (nextCameraLayerCacheSlot + 1) % cameraLayerCache.Length;
                }
                cameraLayerCache[slot] = new CameraLayerCacheEntry
                {
                    CameraInstanceId = id,
                    Occupied = true,
                    Layer = unityObj
                };
            }
            return resolved;
        }

        public bool IsBindingValid =>
            postProcessLayerType != null &&
            postProcessVolumeType != null &&
            getCameraLayer != null &&
            getLayerEnabled != null &&
            findVolumes != null &&
            (getSharedProfile != null || getProfileRef != null);

        public static SrpLegacyPostProcessScanner CreateForUnity()
        {
            Type layerType = ResolveFirstType(KnownLayerTypeNames);
            Type volumeType = ResolveFirstType(KnownVolumeTypeNames);
            return new SrpLegacyPostProcessScanner(layerType, volumeType, null, FindUnityObjects);
        }

        public SrpLegacyPostProcessScanner(
            Type postProcessLayerType,
            Type postProcessVolumeType,
            Func<Camera, object> cameraLayerLookup = null,
            Func<Type, object[]> findVolumes = null)
        {
            this.postProcessLayerType = postProcessLayerType;
            this.postProcessVolumeType = postProcessVolumeType;
            this.findVolumes = findVolumes ?? FindUnityObjects;
            usingUnityGetComponent = cameraLayerLookup == null;
            if (usingUnityGetComponent)
                cameraLayerCache = new CameraLayerCacheEntry[CameraLayerCacheCapacity];

            if (postProcessLayerType == null || postProcessVolumeType == null)
                return;

            getCameraLayer = cameraLayerLookup ?? BindCameraGetComponent(postProcessLayerType);
            getLayerEnabled = BindBoolEnabledGetter(postProcessLayerType);
            getLayerVolumeMask = BindLayerMaskGetter(postProcessLayerType, "volumeLayer");

            getVolumeEnabled = BindBoolEnabledGetter(postProcessVolumeType);
            getVolumeLayer = BindVolumeLayerGetter(postProcessVolumeType);

            // Strictly non-cloning profile reads only; never bind Unity's cloning `.profile` getter.
            // Prefer existing runtime profile (`m_InternalProfile` / `profileRef`) before falling
            // back to `sharedProfile` so PPv2 volumes with an instantiated runtime profile are
            // neutralized on the active runtime profile without mutating the shared asset.
            getProfileRef =
                BindObjectMember(postProcessVolumeType, "m_InternalProfile", true) ??
                BindObjectMember(postProcessVolumeType, "profileRef", true);
            getSharedProfile = BindObjectMember(postProcessVolumeType, "sharedProfile", false);
        }

        // Zero-allocation check used per-frame by SrpCoordinatorRuntimeHost to detect
        // PostProcessLayer enabled transitions (false -> true or true -> false).
        public bool IsLayerEnabled(Camera camera)
        {
            if (camera == null || !IsBindingValid) return false;
            try
            {
                object layer = ResolveCameraLayer(camera);
                return layer != null && getLayerEnabled(layer);
            }
            catch
            {
                return false;
            }
        }

        // Scans active PostProcessVolumes matching the camera's active PostProcessLayer
        // and registers matching VR-hazardous PostProcessEffectSettings into `neutralizer`.
        public SrpLegacyPostProcessScanSummary ScanAndRegister(Camera camera, PostFxNeutralizer neutralizer)
        {
            if (camera == null || neutralizer == null || !IsBindingValid)
                return new SrpLegacyPostProcessScanSummary(0, 0, 0, 0, 0, false);

            int volumesInspected = 0;
            int profilesScanned = 0;
            int targetsRegistered = 0;
            seenProfiles.Clear();

            try
            {
                object layer = ResolveCameraLayer(camera);
                if (layer == null || !getLayerEnabled(layer))
                    return new SrpLegacyPostProcessScanSummary(1, 0, 0, 0, 0, true);

                int layerMask = getLayerVolumeMask != null ? getLayerVolumeMask(layer) : -1;
                var volumes = findVolumes(postProcessVolumeType);
                if (volumes == null || volumes.Length == 0)
                    return new SrpLegacyPostProcessScanSummary(1, 1, 0, 0, 0, true);

                for (int i = 0; i < volumes.Length; ++i)
                {
                    var volume = volumes[i];
                    if (volume == null) continue;
                    if (getVolumeEnabled != null && !getVolumeEnabled(volume))
                        continue;

                    if (getLayerVolumeMask != null && getVolumeLayer != null)
                    {
                        int volLayer = getVolumeLayer(volume);
                        if (volLayer >= 0 && volLayer < 32 && (layerMask & (1 << volLayer)) == 0)
                            continue;
                    }

                    ++volumesInspected;
                    // Strictly non-cloning profile read; never invoke `.profile`.
                    // Prefer an existing runtime profile (`m_InternalProfile` / `profileRef`)
                    // over `sharedProfile` so we neutralize the profile PPv2 actually renders.
                    object profile = getProfileRef != null ? getProfileRef(volume) : null;
                    if (profile == null && getSharedProfile != null)
                        profile = getSharedProfile(volume);
                    if (profile == null || !seenProfiles.Add(profile))
                        continue;

                    ++profilesScanned;
                    var settings = GetProfileSettings(profile);
                    if (settings == null) continue;

                    for (int s = 0; s < settings.Count; ++s)
                    {
                        var setting = settings[s];
                        if (setting == null) continue;

                        Type settingType = setting.GetType();
                        PostFxHazardKind hazard = neutralizer.Catalog.ClassifyType(settingType) &
                                                  neutralizer.EnabledHazards;
                        if (hazard == PostFxHazardKind.None)
                            continue;

                        var binding = GetOrBindEffect(settingType);
                        if (binding == null) continue;

                        object enabledParam = binding.GetEnabledParam(setting);
                        if (enabledParam == null) continue;

                        var toggleTarget = new LegacyPostProcessToggleTarget(enabledParam, binding);
                        if (neutralizer.RegisterTarget(toggleTarget, settingType.Name))
                            ++targetsRegistered;
                    }
                }

                return new SrpLegacyPostProcessScanSummary(
                    1,
                    1,
                    volumesInspected,
                    profilesScanned,
                    targetsRegistered,
                    true);
            }
            catch
            {
                return new SrpLegacyPostProcessScanSummary(
                    1,
                    0,
                    volumesInspected,
                    profilesScanned,
                    targetsRegistered,
                    false);
            }
            finally
            {
                seenProfiles.Clear();
            }
        }

        IList GetProfileSettings(object profile)
        {
            Type profileType = profile.GetType();
            Func<object, IList> getter;
            if (!profileSettingsCache.TryGetValue(profileType, out getter))
            {
                getter = BindSettingsListGetter(profileType);
                profileSettingsCache[profileType] = getter;
            }
            return getter != null ? getter(profile) : null;
        }

        EffectToggleBinding GetOrBindEffect(Type settingType)
        {
            EffectToggleBinding binding;
            if (effectBindingCache.TryGetValue(settingType, out binding))
                return binding;

            binding = TryBindEffect(settingType);
            effectBindingCache[settingType] = binding;
            return binding;
        }

        static EffectToggleBinding TryBindEffect(Type settingType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Func<object, object> getEnabledParam = null;
            Type paramType = null;

            var enabledField = settingType.GetField("enabled", flags);
            if (enabledField != null && !enabledField.FieldType.IsValueType)
            {
                paramType = enabledField.FieldType;
                getEnabledParam = BindObjectFieldGetter(enabledField);
            }
            else
            {
                var enabledProp = settingType.GetProperty("enabled", flags);
                if (enabledProp != null && !enabledProp.PropertyType.IsValueType && enabledProp.CanRead)
                {
                    paramType = enabledProp.PropertyType;
                    var gm = enabledProp.GetGetMethod(true);
                    if (gm != null && !gm.IsStatic)
                        getEnabledParam = gm.IsPublic
                            ? SrpReflection.BindObjectGetter(enabledProp.DeclaringType, enabledProp)
                            : (Func<object, object>)(target => gm.Invoke(target, null));
                }
            }

            if (getEnabledParam == null || paramType == null)
                return null;

            Func<object, bool> getParamValue = null;
            Action<object, bool> setParamValue = null;

            var valueField = paramType.GetField("value", flags);
            if (valueField != null && valueField.FieldType == typeof(bool))
            {
                getParamValue = BindBoolFieldGetter(valueField);
                setParamValue = BindBoolFieldSetter(valueField);
            }
            else
            {
                var valueProp = paramType.GetProperty("value", flags);
                if (valueProp != null && valueProp.PropertyType == typeof(bool) && valueProp.CanRead && valueProp.CanWrite)
                {
                    getParamValue = SrpReflection.BindGetter<bool>(valueProp.DeclaringType, valueProp);
                    setParamValue = BindBoolPropertySetter(valueProp);
                }
            }

            if (getParamValue == null || setParamValue == null)
                return null;

            return new EffectToggleBinding(getEnabledParam, getParamValue, setParamValue);
        }

        static Func<object, IList> BindSettingsListGetter(Type profileType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = profileType.GetField("settings", flags);
            if (field != null && typeof(IList).IsAssignableFrom(field.FieldType))
            {
                var getter = BindObjectFieldGetter(field);
                return target => getter(target) as IList;
            }

            var prop = profileType.GetProperty("settings", flags);
            if (prop != null && typeof(IList).IsAssignableFrom(prop.PropertyType) && prop.CanRead)
            {
                var gm = prop.GetGetMethod(true);
                if (gm != null && !gm.IsStatic)
                {
                    var getter = gm.IsPublic
                        ? SrpReflection.BindObjectGetter(prop.DeclaringType, prop)
                        : (Func<object, object>)(target => gm.Invoke(target, null));
                    return target => getter(target) as IList;
                }
            }

            return null;
        }

        static Func<object, bool> BindBoolEnabledGetter(Type type)
        {
            var activeProp = type.GetProperty("isActiveAndEnabled", BindingFlags.Instance | BindingFlags.Public);
            if (activeProp != null && activeProp.PropertyType == typeof(bool) && activeProp.CanRead)
                return SrpReflection.BindGetter<bool>(activeProp.DeclaringType, activeProp);

            var activeField = type.GetField("isActiveAndEnabled", BindingFlags.Instance | BindingFlags.Public);
            if (activeField != null && activeField.FieldType == typeof(bool))
                return BindBoolFieldGetter(activeField);

            var enabledProp = type.GetProperty("enabled", BindingFlags.Instance | BindingFlags.Public);
            if (enabledProp != null && enabledProp.PropertyType == typeof(bool) && enabledProp.CanRead)
                return SrpReflection.BindGetter<bool>(enabledProp.DeclaringType, enabledProp);

            var enabledField = type.GetField("enabled", BindingFlags.Instance | BindingFlags.Public);
            if (enabledField != null && enabledField.FieldType == typeof(bool))
                return BindBoolFieldGetter(enabledField);

            return null;
        }

        static Func<object, int> BindLayerMaskGetter(Type layerType, string memberName)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = layerType.GetField(memberName, flags);
            if (field != null)
            {
                if (field.FieldType == typeof(int))
                    return BindIntFieldGetter(field);

                var valueProp = field.FieldType.GetProperty("value", BindingFlags.Instance | BindingFlags.Public);
                if (valueProp != null && valueProp.PropertyType == typeof(int) && valueProp.CanRead)
                {
                    return target =>
                    {
                        object boxed = field.GetValue(target);
                        return boxed != null ? (int)valueProp.GetValue(boxed, null) : -1;
                    };
                }
            }

            var prop = layerType.GetProperty(memberName, flags);
            if (prop != null && prop.CanRead)
            {
                if (prop.PropertyType == typeof(int))
                    return SrpReflection.BindGetter<int>(prop.DeclaringType, prop);
            }

            return null;
        }

        static Func<object, int> BindVolumeLayerGetter(Type volumeType)
        {
            var layerField = volumeType.GetField("layer", BindingFlags.Instance | BindingFlags.Public);
            if (layerField != null && layerField.FieldType == typeof(int))
                return BindIntFieldGetter(layerField);

            var layerProp = volumeType.GetProperty("layer", BindingFlags.Instance | BindingFlags.Public);
            if (layerProp != null && layerProp.PropertyType == typeof(int) && layerProp.CanRead)
                return SrpReflection.BindGetter<int>(layerProp.DeclaringType, layerProp);

            var goProp = volumeType.GetProperty("gameObject", BindingFlags.Instance | BindingFlags.Public);
            if (goProp != null && !goProp.PropertyType.IsValueType && goProp.CanRead)
            {
                var goLayerProp = goProp.PropertyType.GetProperty("layer", BindingFlags.Instance | BindingFlags.Public);
                if (goLayerProp != null && goLayerProp.PropertyType == typeof(int) && goLayerProp.CanRead)
                {
                    var getGo = SrpReflection.BindObjectGetter(goProp.DeclaringType, goProp);
                    var getGoLayer = SrpReflection.BindGetter<int>(goLayerProp.DeclaringType, goLayerProp);
                    return target =>
                    {
                        object go = getGo(target);
                        return go != null ? getGoLayer(go) : -1;
                    };
                }
            }

            return null;
        }

        static Func<Camera, object> BindCameraGetComponent(Type componentType)
        {
            var getCompMethod = typeof(Component).GetMethod(
                "GetComponent",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(Type) },
                null);
            if (getCompMethod == null)
                return null;

            try
            {
                var typed = (Func<Component, Type, Component>)Delegate.CreateDelegate(
                    typeof(Func<Component, Type, Component>),
                    getCompMethod);
                return cam => cam != null ? (object)typed(cam, componentType) : null;
            }
            catch
            {
                var singleArg = new object[] { componentType };
                return cam => cam != null ? getCompMethod.Invoke(cam, singleArg) : null;
            }
        }

        static Func<object, object> BindObjectMember(Type type, string name, bool includeNonPublic)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public |
                        (includeNonPublic ? BindingFlags.NonPublic : 0);
            var prop = type.GetProperty(name, flags);
            if (prop != null && !prop.PropertyType.IsValueType && prop.CanRead)
            {
                var getter = prop.GetGetMethod(includeNonPublic);
                if (getter != null && !getter.IsStatic)
                {
                    if (getter.IsPublic)
                        return SrpReflection.BindObjectGetter(prop.DeclaringType, prop);
                    return target => getter.Invoke(target, null);
                }
            }

            var field = type.GetField(name, flags);
            if (field != null && !field.FieldType.IsValueType)
                return BindObjectFieldGetter(field);

            return null;
        }

        static Func<object, object> BindObjectFieldGetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "LegacyPostFx_GetObj_" + field.DeclaringType.Name + "_" + field.Name,
                    typeof(object),
                    new[] { typeof(object) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, object>)dm.CreateDelegate(typeof(Func<object, object>));
            }
            catch
            {
                return target => field.GetValue(target);
            }
        }

        static Func<object, bool> BindBoolFieldGetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "LegacyPostFx_GetBool_" + field.DeclaringType.Name + "_" + field.Name,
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

        static Action<object, bool> BindBoolFieldSetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "LegacyPostFx_SetBool_" + field.DeclaringType.Name + "_" + field.Name,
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
            catch
            {
                return (target, value) => field.SetValue(target, value);
            }
        }

        static Action<object, bool> BindBoolPropertySetter(PropertyInfo property)
        {
            var setter = property.GetSetMethod(true);
            if (setter == null || setter.IsStatic) return null;
            try
            {
                var dm = new DynamicMethod(
                    "LegacyPostFx_SetPropBool_" + property.DeclaringType.Name + "_" + property.Name,
                    typeof(void),
                    new[] { typeof(object), typeof(bool) },
                    property.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, property.DeclaringType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(setter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, setter);
                il.Emit(OpCodes.Ret);
                return (Action<object, bool>)dm.CreateDelegate(typeof(Action<object, bool>));
            }
            catch
            {
                return (target, value) => setter.Invoke(target, new object[] { value });
            }
        }

        static Func<object, int> BindIntFieldGetter(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "LegacyPostFx_GetInt_" + field.DeclaringType.Name + "_" + field.Name,
                    typeof(int),
                    new[] { typeof(object) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
            }
            catch
            {
                return target => (int)field.GetValue(target);
            }
        }

        static Type ResolveFirstType(string[] typeNames)
        {
            for (int i = 0; i < typeNames.Length; ++i)
            {
                var t = Type.GetType(typeNames[i], false);
                if (t != null) return t;
            }
            return null;
        }

        static object[] FindUnityObjects(Type type)
        {
            return UnityEngine.Object.FindObjectsOfType(type);
        }
    }
}
