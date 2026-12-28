using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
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

        readonly SrpCameraComponentCache cache;
        readonly Type postProcessVolumeType;
        readonly Func<object, bool> getLayerEnabled;
        readonly Func<object, int> getLayerVolumeMask;
        readonly Func<Type, object[]> findVolumes;
        readonly Func<object, bool> getVolumeEnabled;
        readonly Func<object, int> getVolumeLayer;
        readonly Func<object, object> getSharedProfile;
        readonly Func<object, object> getProfileRef;

        readonly SrpBindingCache<Func<object, IList>> profiles =
            new SrpBindingCache<Func<object, IList>>(4, type => SrpReflection.BindList(type, "settings", true));
        readonly SrpBindingCache<EffectToggleBinding> effects =
            new SrpBindingCache<EffectToggleBinding>(32, TryBindEffect);
        readonly HashSet<object> seenProfiles = new HashSet<object>();

        public void ClearCameraLayerCache() => cache?.Clear();

        public bool IsBindingValid =>
            cache != null &&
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
            this.postProcessVolumeType = postProcessVolumeType;
            this.findVolumes = findVolumes ?? FindUnityObjects;
            if (postProcessLayerType == null || postProcessVolumeType == null) return;

            cache = new SrpCameraComponentCache(postProcessLayerType, cameraLayerLookup);
            getLayerEnabled = SrpReflection.BindEnabled(postProcessLayerType);
            getLayerVolumeMask = BindLayerMaskGetter(postProcessLayerType, "volumeLayer");

            getVolumeEnabled = SrpReflection.BindEnabled(postProcessVolumeType);
            getVolumeLayer = BindVolumeLayerGetter(postProcessVolumeType);

            // Strictly non-cloning profile reads only; never bind Unity's cloning `.profile` getter.
            // Prefer existing runtime profile (`m_InternalProfile` / `profileRef`) before falling
            // back to `sharedProfile` so PPv2 volumes with an instantiated runtime profile are
            // neutralized on the active runtime profile without mutating the shared asset.
            getProfileRef =
                SrpReflection.BindObjectMember(postProcessVolumeType, "m_InternalProfile", true) ??
                SrpReflection.BindObjectMember(postProcessVolumeType, "profileRef", true);
            getSharedProfile = SrpReflection.BindObjectMember(postProcessVolumeType, "sharedProfile", false);
        }

        // Zero-allocation check used per-frame by SrpCoordinatorRuntimeHost to detect
        // PostProcessLayer enabled transitions (false -> true or true -> false).
        public bool IsLayerEnabled(Camera camera)
        {
            if (camera == null || !IsBindingValid) return false;
            try
            {
                object layer = cache.Get(camera);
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
                object layer = cache.Get(camera);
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
                    var settings = profiles.Get(profile.GetType())?.Invoke(profile);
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

                        var binding = effects.Get(settingType);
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

        static EffectToggleBinding TryBindEffect(Type settingType)
        {
            var getEnabledParam = SrpReflection.BindObjectMember(settingType, "enabled", true, out var paramType);
            if (getEnabledParam == null) return null;
            return SrpReflection.BindBoolMember(paramType, "value", out var getter, out var setter,
                privateAccessors: true, preferredField: paramType.GetField("value",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                ? new EffectToggleBinding(getEnabledParam, getter, setter) : null;
        }

        static Func<object, int> BindLayerMaskGetter(Type layerType, string memberName)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = layerType.GetField(memberName, flags);
            if (field != null)
            {
                if (field.FieldType == typeof(int))
                    return SrpReflection.BindFieldGetter<int>(field);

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
            var layer = SrpReflection.BindMemberGetter<int>(volumeType, "layer");
            if (layer != null) return layer;
            var gameObject = SrpReflection.BindObjectMember(volumeType, "gameObject", false, out var gameObjectType);
            if (gameObject == null) return null;
            layer = SrpReflection.BindMemberGetter<int>(gameObjectType, "layer");
            if (layer == null) return null;
            return target => gameObject(target) is object go ? layer(go) : -1;
        }

        static Type ResolveFirstType(string[] typeNames)
        {
            for (int i = 0; i < typeNames.Length; ++i)
            {
                var t = Type.GetType(typeNames[i], false);
                if (t != null) return t;
            }
            for (int i = 0; i < typeNames.Length; ++i)
            {
                string spec = typeNames[i];
                int comma = spec.IndexOf(',');
                string fullName = comma > 0 ? spec.Substring(0, comma).Trim() : spec.Trim();
                if (fullName.Length == 0) continue;
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int a = 0; a < assemblies.Length; ++a)
                {
                    try
                    {
                        var t = assemblies[a].GetType(fullName, false);
                        if (t != null) return t;
                    }
                    catch { }
                }
            }
            return null;
        }

        static object[] FindUnityObjects(Type type)
        {
            return UnityEngine.Object.FindObjectsOfType(type);
        }
    }
}
