using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ugevr
{
    public readonly struct SrpVolumeScanSummary
    {
        public readonly int VolumeTypesBound;
        public readonly int VolumesInspected;
        public readonly int ProfilesScanned;
        public readonly int HazardsRegistered;
        public readonly bool Succeeded;

        public SrpVolumeScanSummary(
            int volumeTypesBound,
            int volumesInspected,
            int profilesScanned,
            int hazardsRegistered,
            bool succeeded)
        {
            VolumeTypesBound = volumeTypesBound;
            VolumesInspected = volumesInspected;
            ProfilesScanned = profilesScanned;
            HazardsRegistered = hazardsRegistered;
            Succeeded = succeeded;
        }
    }

    // Zero-hard-reference reflection scanner for Unity URP/HDRP Volume and
    // PostProcessing v2 PostProcessVolume components. Caches compiled property
    // getters once at startup and prefers `sharedProfile` over `profile` so
    // scanning never triggers Unity's implicit VolumeProfile cloning.
    public sealed class SrpVolumePostFxScanner
    {
        public const PostFxHazardKind DefaultVolumeHazards =
            PostFxHazardKind.DefaultVrBreaking |
            PostFxHazardKind.DepthOfField |
            PostFxHazardKind.FilmGrain;

        static readonly string[] KnownVolumeTypeNames =
        {
            "UnityEngine.Rendering.Volume, Unity.RenderPipelines.Core.Runtime",
            "UnityEngine.Rendering.PostProcessing.PostProcessVolume, Unity.Postprocessing.Runtime",
            "UnityEngine.Rendering.PostProcessing.PostProcessVolume, Assembly-CSharp-firstpass"
        };

        sealed class VolumeBinding
        {
            public readonly Type VolumeType;
            public readonly Func<object, object> GetSharedProfile;
            public readonly Func<object, object> GetProfileRef;
            public readonly Func<object, bool> GetEnabled;

            public VolumeBinding(
                Type volumeType,
                Func<object, object> getSharedProfile,
                Func<object, object> getProfileRef,
                Func<object, bool> getEnabled)
            {
                VolumeType = volumeType;
                GetSharedProfile = getSharedProfile;
                GetProfileRef = getProfileRef;
                GetEnabled = getEnabled;
            }
        }

        readonly VolumeBinding[] bindings;
        readonly Func<Type, object[]> findObjectsOfType;
        readonly HashSet<object> seenProfiles = new HashSet<object>();

        public int BoundVolumeTypeCount => bindings.Length;

        public static SrpVolumePostFxScanner CreateForUnity()
        {
            var foundTypes = new List<Type>(KnownVolumeTypeNames.Length);
            for (int i = 0; i < KnownVolumeTypeNames.Length; ++i)
            {
                var t = Type.GetType(KnownVolumeTypeNames[i], false);
                if (t != null) foundTypes.Add(t);
            }
            return new SrpVolumePostFxScanner(foundTypes.ToArray(), FindUnityObjects);
        }

        public SrpVolumePostFxScanner(Type[] volumeTypes, Func<Type, object[]> findObjectsOfType)
        {
            this.findObjectsOfType = findObjectsOfType ?? throw new ArgumentNullException("findObjectsOfType");
            if (volumeTypes == null || volumeTypes.Length == 0)
            {
                bindings = new VolumeBinding[0];
                return;
            }

            var list = new List<VolumeBinding>(volumeTypes.Length);
            for (int i = 0; i < volumeTypes.Length; ++i)
            {
                var binding = TryBindVolumeType(volumeTypes[i]);
                if (binding != null) list.Add(binding);
            }
            bindings = list.ToArray();
        }

        // Scans active Volumes and registers matching VR-breaking VolumeComponents
        // into `neutralizer`. Intended to run on scene/camera transitions, never per-frame.
        public SrpVolumeScanSummary ScanAndRegister(PostFxNeutralizer neutralizer)
        {
            if (neutralizer == null || bindings.Length == 0)
                return new SrpVolumeScanSummary(bindings.Length, 0, 0, 0, false);

            int volumesInspected = 0;
            int profilesScanned = 0;
            int hazardsRegistered = 0;
            seenProfiles.Clear();

            try
            {
                for (int b = 0; b < bindings.Length; ++b)
                {
                    var binding = bindings[b];
                    var instances = findObjectsOfType(binding.VolumeType);
                    if (instances == null) continue;

                    for (int i = 0; i < instances.Length; ++i)
                    {
                        var volume = instances[i];
                        if (volume == null) continue;
                        if (binding.GetEnabled != null && !binding.GetEnabled(volume))
                            continue;

                        ++volumesInspected;
                        // Strictly non-cloning reads only; never invoke Unity's cloning `profile` getter.
                        object profile = binding.GetSharedProfile != null ? binding.GetSharedProfile(volume) : null;
                        if (profile == null && binding.GetProfileRef != null)
                            profile = binding.GetProfileRef(volume);
                        if (profile == null || !seenProfiles.Add(profile))
                            continue;

                        ++profilesScanned;
                        hazardsRegistered += neutralizer.RegisterVolumeProfile(profile);
                    }
                }

                return new SrpVolumeScanSummary(
                    bindings.Length,
                    volumesInspected,
                    profilesScanned,
                    hazardsRegistered,
                    true);
            }
            catch
            {
                return new SrpVolumeScanSummary(
                    bindings.Length,
                    volumesInspected,
                    profilesScanned,
                    hazardsRegistered,
                    false);
            }
            finally
            {
                seenProfiles.Clear();
            }
        }

        static VolumeBinding TryBindVolumeType(Type volumeType)
        {
            if (volumeType == null) return null;

            // Only bind non-cloning profile references (`sharedProfile`, `profileRef`, or
            // backing field `m_InternalProfile`). Never bind `profile` which clones in Unity.
            Func<object, object> getShared = BindObjectMember(volumeType, "sharedProfile", false);
            Func<object, object> getProfileRef =
                BindObjectMember(volumeType, "profileRef", true) ??
                BindObjectMember(volumeType, "m_InternalProfile", true);
            if (getShared == null && getProfileRef == null) return null;

            Func<object, bool> getEnabled = null;
            var activeProp = volumeType.GetProperty("isActiveAndEnabled", BindingFlags.Instance | BindingFlags.Public);
            if (activeProp != null && activeProp.PropertyType == typeof(bool) && activeProp.CanRead)
            {
                getEnabled = SrpReflection.BindGetter<bool>(activeProp.DeclaringType, activeProp);
            }
            else
            {
                var enabledProp = volumeType.GetProperty("enabled", BindingFlags.Instance | BindingFlags.Public);
                if (enabledProp != null && enabledProp.PropertyType == typeof(bool) && enabledProp.CanRead)
                    getEnabled = SrpReflection.BindGetter<bool>(enabledProp.DeclaringType, enabledProp);
            }

            return new VolumeBinding(volumeType, getShared, getProfileRef, getEnabled);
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
                return target => field.GetValue(target);

            return null;
        }

        static object[] FindUnityObjects(Type type)
        {
            return UnityEngine.Object.FindObjectsOfType(type);
        }
    }
}
