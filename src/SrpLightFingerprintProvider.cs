using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // Zero-allocation, reflection-cached 64-bit FNV-1a fingerprinter for Unity's active
    // shadow-casting directional light state (transform pose, intensity, shadow strength,
    // shadow bias, normal bias, shadow mode, shadow distance, cascade count & splits).
    // Returns 0UL (fail-closed) whenever no valid shadow-casting directional light is readable.
    public sealed class SrpLightFingerprintProvider
    {
        const ulong FnvOffsetBasis = 14695981039346656037UL;
        const ulong FnvPrime = 1099511628211UL;

        static readonly MethodInfo BindEnumToIntMethod =
            typeof(SrpLightFingerprintProvider).GetMethod("BindEnumToIntGeneric", BindingFlags.Static | BindingFlags.NonPublic);

        readonly Type lightType;
        readonly Func<Type, object[]> findLights;
        readonly Func<object> getSunLight;

        readonly Func<object, bool> getEnabled;
        readonly Func<object, bool> isDirectional;
        readonly Func<object, int> getShadowsInt;
        readonly Func<object, float> getIntensity;
        readonly Func<object, float> getShadowStrength;
        readonly Func<object, float> getShadowBias;
        readonly Func<object, float> getShadowNormalBias;
        readonly Func<object, Transform> getTransform;

        readonly bool bindingValid;
        object cachedLight;
        bool hasCachedLight;
        bool cachedFromSun;
        int lastFingerprintedLightInstanceId;

        public bool IsBindingValid => bindingValid;
        public object CachedDirectionalLight => cachedLight;
        public int LastFingerprintedLightInstanceId => lastFingerprintedLightInstanceId;

        public static SrpLightFingerprintProvider CreateForUnity()
        {
            var type = Type.GetType("UnityEngine.Light, UnityEngine.CoreModule", false)
                    ?? Type.GetType("UnityEngine.Light, UnityEngine", false);
            var renderSettings = Type.GetType("UnityEngine.RenderSettings, UnityEngine.CoreModule", false)
                              ?? Type.GetType("UnityEngine.RenderSettings, UnityEngine", false);
            Func<object> sunGetter = null;
            if (renderSettings != null)
            {
                var sunProp = renderSettings.GetProperty("sun", BindingFlags.Static | BindingFlags.Public);
                if (sunProp != null && !sunProp.PropertyType.IsValueType && sunProp.CanRead)
                    sunGetter = SrpReflection.BindStaticObjectGetter(sunProp);
            }
            return new SrpLightFingerprintProvider(type, FindUnityLights, sunGetter);
        }

        public SrpLightFingerprintProvider(
            Type lightType,
            Func<Type, object[]> findLights,
            Func<object> getSunLight = null)
        {
            this.lightType = lightType;
            this.findLights = findLights;
            this.getSunLight = getSunLight;

            if (lightType == null)
            {
                bindingValid = false;
                return;
            }

            try
            {
                getEnabled = BindBoolMember(lightType, "isActiveAndEnabled")
                          ?? BindBoolMember(lightType, "enabled");

                var typeProp = lightType.GetProperty("type", BindingFlags.Instance | BindingFlags.Public);
                if (typeProp != null && typeProp.PropertyType.IsEnum && typeProp.CanRead)
                    isDirectional = SrpReflection.BindEnumEquals(typeProp.DeclaringType, typeProp, Enum.Parse(typeProp.PropertyType, "Directional"));

                var shadowsProp = lightType.GetProperty("shadows", BindingFlags.Instance | BindingFlags.Public);
                if (shadowsProp != null && shadowsProp.PropertyType.IsEnum && shadowsProp.CanRead)
                    getShadowsInt = BindEnumToInt(shadowsProp.DeclaringType, shadowsProp);

                getIntensity = BindFloatMember(lightType, "intensity");
                getShadowStrength = BindFloatMember(lightType, "shadowStrength");
                getShadowBias = BindFloatMember(lightType, "shadowBias");
                getShadowNormalBias = BindFloatMember(lightType, "shadowNormalBias");
                getTransform = BindTransformMember(lightType);

                bindingValid = getEnabled != null &&
                               isDirectional != null &&
                               getShadowsInt != null &&
                               getIntensity != null &&
                               getShadowStrength != null &&
                               getShadowBias != null &&
                               getTransform != null;
            }
            catch
            {
                bindingValid = false;
            }
        }

        public void SetExplicitLight(object light)
        {
            cachedLight = light;
            hasCachedLight = true;
            cachedFromSun = false;
        }

        public void InvalidateCachedLight()
        {
            cachedLight = null;
            hasCachedLight = false;
            cachedFromSun = false;
        }

        // Refreshes the cached shadow-casting directional light (intended on scene/camera change,
        // never per-frame). Prefers RenderSettings.sun when active and shadow-casting.
        public bool RefreshLight()
        {
            cachedLight = null;
            hasCachedLight = true;
            cachedFromSun = false;
            if (!bindingValid) return false;

            if (getSunLight != null)
            {
                var sun = getSunLight();
                if (IsValidShadowCastingDirectional(sun))
                {
                    cachedLight = sun;
                    cachedFromSun = true;
                    return true;
                }
            }

            if (findLights == null) return false;
            var lights = findLights(lightType);
            if (lights == null) return false;

            object best = null;
            float bestIntensity = -1f;
            for (int i = 0; i < lights.Length; ++i)
            {
                var candidate = lights[i];
                if (!IsValidShadowCastingDirectional(candidate)) continue;
                float intensity = getIntensity(candidate);
                if (best == null || intensity > bestIntensity)
                {
                    best = candidate;
                    bestIntensity = intensity;
                }
            }

            cachedLight = best;
            return best != null;
        }

        // Computes a deterministic 64-bit FNV-1a hash of the active directional light + shadow config.
        // Zero heap allocations on the hot path. Returns 0UL (fail-closed) if unreadable or inactive.
        public ulong ComputeFingerprint(float shadowDistance, int cascadeCount, double[] cascadeSplits = null)
        {
            lastFingerprintedLightInstanceId = 0;
            if (!bindingValid || shadowDistance <= 0f || cascadeCount <= 0)
                return 0UL;

            if (!hasCachedLight)
                RefreshLight();

            // Always re-check RenderSettings.sun (zero-alloc static getter) so a sun
            // switch between frames or eyes immediately updates the hashed light.
            if (getSunLight != null)
            {
                object sun = getSunLight();
                if (sun != null)
                {
                    if (!ReferenceEquals(sun, cachedLight))
                    {
                        cachedLight = sun;
                        cachedFromSun = true;
                    }
                }
                else if (cachedFromSun)
                {
                    cachedLight = null;
                    cachedFromSun = false;
                }
            }

            object light = cachedLight;
            if (!IsValidShadowCastingDirectional(light))
                return 0UL;

            Transform tr = getTransform(light);
            if (tr == null) return 0UL;

            Vector3 pos = tr.position;
            Quaternion rot = tr.rotation;
            int shadowMode = getShadowsInt(light);
            float intensity = getIntensity(light);
            float strength = getShadowStrength(light);
            float bias = getShadowBias(light);
            float normalBias = getShadowNormalBias != null ? getShadowNormalBias(light) : 0f;

            var unityObj = light as UnityEngine.Object;
            int lightIdentity = unityObj != null
                ? unityObj.GetInstanceID()
                : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(light);
            lastFingerprintedLightInstanceId = unityObj != null ? lightIdentity : 0;

            ulong hash = FnvOffsetBasis;
            hash = MixUInt(hash, (uint)lightIdentity);
            hash = MixFloat(hash, pos.x);
            hash = MixFloat(hash, pos.y);
            hash = MixFloat(hash, pos.z);
            hash = MixFloat(hash, rot.x);
            hash = MixFloat(hash, rot.y);
            hash = MixFloat(hash, rot.z);
            hash = MixFloat(hash, rot.w);
            hash = MixFloat(hash, intensity);
            hash = MixFloat(hash, strength);
            hash = MixFloat(hash, bias);
            hash = MixFloat(hash, normalBias);
            hash = MixUInt(hash, (uint)shadowMode);
            hash = MixFloat(hash, shadowDistance);
            hash = MixUInt(hash, (uint)cascadeCount);

            if (cascadeSplits != null)
            {
                int splitCount = cascadeCount < cascadeSplits.Length ? cascadeCount : cascadeSplits.Length;
                for (int i = 0; i < splitCount; ++i)
                    hash = MixFloat(hash, (float)cascadeSplits[i]);
            }

            return hash == 0UL ? 1UL : hash;
        }

        bool IsValidShadowCastingDirectional(object light)
        {
            if (light == null) return false;
            var uo = light as UnityEngine.Object;
            if (uo != null && uo == null) return false;
            return getEnabled(light) && isDirectional(light) && getShadowsInt(light) != 0;
        }

        static unsafe ulong MixFloat(ulong hash, float value)
        {
            // Canonicalize -0.0f to +0.0f for deterministic hashing.
            if (value == 0f) value = 0f;
            uint bits = *(uint*)&value;
            return MixUInt(hash, bits);
        }

        static ulong MixUInt(ulong hash, uint value)
        {
            hash ^= (value & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 8) & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 16) & 0xFFu);
            hash *= FnvPrime;
            hash ^= ((value >> 24) & 0xFFu);
            hash *= FnvPrime;
            return hash;
        }

        static Func<object, bool> BindBoolMember(Type type, string name)
        {
            var prop = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.CanRead)
                return SrpReflection.BindGetter<bool>(prop.DeclaringType, prop);
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(bool))
                return CompileFieldGetter<bool>(field);
            return null;
        }

        static Func<object, float> BindFloatMember(Type type, string name)
        {
            var prop = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (prop != null && prop.PropertyType == typeof(float) && prop.CanRead)
                return SrpReflection.BindGetter<float>(prop.DeclaringType, prop);
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(float))
                return CompileFieldGetter<float>(field);
            return null;
        }

        static Func<object, Transform> BindTransformMember(Type type)
        {
            var prop = type.GetProperty("transform", BindingFlags.Instance | BindingFlags.Public);
            if (prop != null && prop.PropertyType == typeof(Transform) && prop.CanRead)
                return SrpReflection.BindGetter<Transform>(prop.DeclaringType, prop);
            var field = type.GetField("transform", BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(Transform))
                return CompileFieldGetter<Transform>(field);
            return null;
        }

        static Func<object, T> CompileFieldGetter<T>(FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Get_" + field.DeclaringType.Name + "_" + field.Name,
                    typeof(T),
                    new[] { typeof(object) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, T>)dm.CreateDelegate(typeof(Func<object, T>));
            }
            catch
            {
                return target => (T)field.GetValue(target);
            }
        }

        static Func<object, int> BindEnumToInt(Type declaringType, PropertyInfo prop)
        {
            var getter = prop.GetGetMethod(false);
            if (getter == null || getter.IsStatic) return null;
            var binder = BindEnumToIntMethod.MakeGenericMethod(declaringType, prop.PropertyType);
            return (Func<object, int>)binder.Invoke(null, new object[] { getter });
        }

        static Func<object, int> BindEnumToIntGeneric<TInstance, TEnum>(MethodInfo getter)
            where TEnum : struct
        {
            var typed = (Func<TInstance, TEnum>)Delegate.CreateDelegate(typeof(Func<TInstance, TEnum>), getter);
            try
            {
                var dm = new DynamicMethod(
                    "EnumToInt_" + typeof(TEnum).Name,
                    typeof(int),
                    new[] { typeof(TEnum) },
                    typeof(SrpLightFingerprintProvider),
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ret);
                var toInt = (Func<TEnum, int>)dm.CreateDelegate(typeof(Func<TEnum, int>));
                return target => toInt(typed((TInstance)target));
            }
            catch
            {
                return target => Convert.ToInt32(typed((TInstance)target));
            }
        }

        static object[] FindUnityLights(Type type)
        {
            return UnityEngine.Object.FindObjectsOfType(type);
        }
    }
}
