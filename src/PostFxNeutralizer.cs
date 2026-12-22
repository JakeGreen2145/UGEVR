using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace Ugevr
{
    [Flags]
    public enum PostFxHazardKind
    {
        None = 0,
        Vignette = 1 << 0,
        LensDistortion = 1 << 1,
        ChromaticAberration = 1 << 2,
        ScreenSpaceReflections = 1 << 3,
        MotionBlur = 1 << 4,
        PaniniProjection = 1 << 5,
        FilmGrain = 1 << 6,
        DepthOfField = 1 << 7,
        AmbientOcclusion = 1 << 8,
        Bloom = 1 << 9,
        FullScreenPass = 1 << 10,
        DefaultVrBreaking = Vignette | LensDistortion | ChromaticAberration |
                            ScreenSpaceReflections | MotionBlur | PaniniProjection
    }

    public enum PostFxTargetKind
    {
        Unknown = 0,
        VolumeComponent = 1,
        BehaviourComponent = 2,
        RendererFeature = 3,
        ShaderMaterial = 4,
        HdrpFrameSettings = 5,
        LegacyPostProcess = 6
    }

    // Marker interface for HDRP FrameSettings field toggle adapters so PostFxAccessorCache
    // classifies them as PostFxTargetKind.HdrpFrameSettings with zero-alloc delegate access.
    public interface IHdrpFrameSettingsToggleTarget
    {
        bool active { get; set; }
    }

    // Marker interface for Built-in Post-Processing Stack v2 effect setting adapters so
    // PostFxAccessorCache classifies them as PostFxTargetKind.LegacyPostProcess with
    // zero-alloc delegate access.
    public interface ILegacyPostProcessToggleTarget
    {
        bool active { get; set; }
    }

    // Pipeline-agnostic handle for neutralizing full-screen post-FX material float parameters.
    public interface IPostFxMaterialHandle
    {
        string ShaderName { get; }
        bool HasFloatProperty(string propertyName);
        float GetFloat(string propertyName);
        void SetFloat(string propertyName, float value);
    }

    public readonly struct PostFxNeutralizationReport
    {
        public int RegisteredTargets { get; }
        public int ActiveSuppressed { get; }
        public int GameMutatedCount { get; }
        public PostFxHazardKind DetectedHazards { get; }
        public PostFxHazardKind SuppressedHazards { get; }

        public PostFxNeutralizationReport(
            int registeredTargets,
            int activeSuppressed,
            int gameMutatedCount,
            PostFxHazardKind detectedHazards,
            PostFxHazardKind suppressedHazards)
        {
            RegisteredTargets = registeredTargets;
            ActiveSuppressed = activeSuppressed;
            GameMutatedCount = gameMutatedCount;
            DetectedHazards = detectedHazards;
            SuppressedHazards = suppressedHazards;
        }
    }

    // Generic, signature-based classifier for VR-breaking full-screen post-processing effects
    // across Built-in (PostProcessing v1/v2, OnRenderImage MonoBehaviours), URP, HDRP,
    // and Custom SRPs (e.g., PineDraw, MoonSRP).
    public sealed class PostFxSignatureCatalog
    {
        struct SignatureRule
        {
            public readonly string Token;
            public readonly PostFxHazardKind Hazard;
            public readonly bool RequireTokenBoundary;

            public SignatureRule(string token, PostFxHazardKind hazard, bool requireTokenBoundary = false)
            {
                Token = token;
                Hazard = hazard;
                RequireTokenBoundary = requireTokenBoundary;
            }
        }

        static readonly SignatureRule[] TypeNameRules =
        {
            new SignatureRule("Vignette", PostFxHazardKind.Vignette),
            new SignatureRule("LensDistortion", PostFxHazardKind.LensDistortion),
            new SignatureRule("BarrelDistortion", PostFxHazardKind.LensDistortion),
            new SignatureRule("Fisheye", PostFxHazardKind.LensDistortion),
            new SignatureRule("ChromaticAberration", PostFxHazardKind.ChromaticAberration),
            new SignatureRule("Chromatic", PostFxHazardKind.ChromaticAberration),
            new SignatureRule("ScreenSpaceReflection", PostFxHazardKind.ScreenSpaceReflections),
            new SignatureRule("SSR", PostFxHazardKind.ScreenSpaceReflections, true),
            new SignatureRule("MotionBlur", PostFxHazardKind.MotionBlur),
            new SignatureRule("PaniniProjection", PostFxHazardKind.PaniniProjection),
            new SignatureRule("Panini", PostFxHazardKind.PaniniProjection),
            new SignatureRule("FilmGrain", PostFxHazardKind.FilmGrain),
            new SignatureRule("Grain", PostFxHazardKind.FilmGrain, true),
            new SignatureRule("DepthOfField", PostFxHazardKind.DepthOfField),
            new SignatureRule("AmbientOcclusion", PostFxHazardKind.AmbientOcclusion),
            new SignatureRule("SSAO", PostFxHazardKind.AmbientOcclusion, true),
            new SignatureRule("Bloom", PostFxHazardKind.Bloom),
            new SignatureRule("FullScreenPass", PostFxHazardKind.FullScreenPass)
        };

        struct MaterialPropertyRule
        {
            public readonly string PropertyName;
            public readonly PostFxHazardKind Hazard;

            public MaterialPropertyRule(string propertyName, PostFxHazardKind hazard)
            {
                PropertyName = propertyName;
                Hazard = hazard;
            }
        }

        static readonly MaterialPropertyRule[] MaterialPropertyRules =
        {
            new MaterialPropertyRule("_Vignette_Settings", PostFxHazardKind.Vignette),
            new MaterialPropertyRule("_VignetteIntensity", PostFxHazardKind.Vignette),
            new MaterialPropertyRule("_Vignette_Intensity", PostFxHazardKind.Vignette),
            new MaterialPropertyRule("_Distortion_Params1", PostFxHazardKind.LensDistortion),
            new MaterialPropertyRule("_LensDistortionIntensity", PostFxHazardKind.LensDistortion),
            new MaterialPropertyRule("_ChromaticAberration_Amount", PostFxHazardKind.ChromaticAberration),
            new MaterialPropertyRule("_ChromaticAberration_Params", PostFxHazardKind.ChromaticAberration),
            new MaterialPropertyRule("_ChromaticAberrationIntensity", PostFxHazardKind.ChromaticAberration),
            new MaterialPropertyRule("_SSR_Params", PostFxHazardKind.ScreenSpaceReflections),
            new MaterialPropertyRule("_SSRIntensity", PostFxHazardKind.ScreenSpaceReflections),
            new MaterialPropertyRule("_MotionBlurIntensity", PostFxHazardKind.MotionBlur),
            new MaterialPropertyRule("_Panini_Params", PostFxHazardKind.PaniniProjection)
        };

        readonly HashSet<string> allowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, PostFxHazardKind> customOverrides = new Dictionary<string, PostFxHazardKind>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<Type, PostFxHazardKind> typeCache = new Dictionary<Type, PostFxHazardKind>();

        public void AllowName(string typeOrShaderName)
        {
            if (!string.IsNullOrEmpty(typeOrShaderName))
            {
                allowlist.Add(typeOrShaderName);
                typeCache.Clear();
            }
        }

        public void RegisterCustomSignature(string typeOrShaderName, PostFxHazardKind hazard)
        {
            if (!string.IsNullOrEmpty(typeOrShaderName))
            {
                customOverrides[typeOrShaderName] = hazard;
                typeCache.Clear();
            }
        }

        public PostFxHazardKind ClassifyType(Type type)
        {
            if (type == null) return PostFxHazardKind.None;
            PostFxHazardKind cached;
            if (typeCache.TryGetValue(type, out cached))
                return cached;

            var hazard = ClassifyName(type.FullName, type.Name);
            typeCache[type] = hazard;
            return hazard;
        }

        public PostFxHazardKind ClassifyName(string fullName, string shortName = null)
        {
            if (string.IsNullOrEmpty(fullName) && string.IsNullOrEmpty(shortName))
                return PostFxHazardKind.None;

            if ((!string.IsNullOrEmpty(fullName) && allowlist.Contains(fullName)) ||
                (!string.IsNullOrEmpty(shortName) && allowlist.Contains(shortName)))
                return PostFxHazardKind.None;

            PostFxHazardKind explicitHazard;
            if (!string.IsNullOrEmpty(fullName) && customOverrides.TryGetValue(fullName, out explicitHazard))
                return explicitHazard;
            if (!string.IsNullOrEmpty(shortName) && customOverrides.TryGetValue(shortName, out explicitHazard))
                return explicitHazard;

            string probe = !string.IsNullOrEmpty(shortName) ? shortName : fullName;
            PostFxHazardKind result = PostFxHazardKind.None;
            for (int i = 0; i < TypeNameRules.Length; ++i)
            {
                var rule = TypeNameRules[i];
                if (MatchesRule(probe, rule) || (!ReferenceEquals(probe, fullName) && MatchesRule(fullName, rule)))
                    result |= rule.Hazard;
            }
            return result;
        }

        public int MatchMaterialProperties(
            IPostFxMaterialHandle material,
            PostFxHazardKind enabledMask,
            List<string> matchedProperties,
            out PostFxHazardKind matchedHazards)
        {
            matchedHazards = PostFxHazardKind.None;
            if (material == null) return 0;
            if (!string.IsNullOrEmpty(material.ShaderName) && allowlist.Contains(material.ShaderName))
                return 0;

            int count = 0;
            for (int i = 0; i < MaterialPropertyRules.Length; ++i)
            {
                var rule = MaterialPropertyRules[i];
                if ((rule.Hazard & enabledMask) == 0) continue;
                if (material.HasFloatProperty(rule.PropertyName))
                {
                    matchedHazards |= rule.Hazard;
                    if (matchedProperties != null)
                        matchedProperties.Add(rule.PropertyName);
                    ++count;
                }
            }
            return count;
        }

        static bool MatchesRule(string text, SignatureRule rule)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int idx = text.IndexOf(rule.Token, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            if (!rule.RequireTokenBoundary) return true;

            while (idx >= 0)
            {
                bool leftOk = idx == 0 || !char.IsLetter(text[idx - 1]) ||
                              (char.IsLower(text[idx - 1]) && char.IsUpper(text[idx]));
                int end = idx + rule.Token.Length;
                bool rightOk = end >= text.Length || !char.IsLetter(text[end]) ||
                               (char.IsUpper(text[end - 1]) && char.IsUpper(text[end]) &&
                                (end + 1 < text.Length && char.IsLower(text[end + 1])));
                if (leftOk && rightOk) return true;
                idx = text.IndexOf(rule.Token, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
    }

    // Compiles and caches zero-allocation active/enabled state accessors for arbitrary
    // URP/HDRP VolumeComponents, PostProcessing v2 Settings, Built-in MonoBehaviours,
    // and Custom SRP ScriptableRendererFeatures.
    internal sealed class PostFxAccessorCache
    {
        internal sealed class ToggleAccessor
        {
            public readonly PostFxTargetKind Kind;
            public readonly Func<object, bool> GetActive;
            public readonly Action<object, bool> SetActive;

            public ToggleAccessor(PostFxTargetKind kind, Func<object, bool> getActive, Action<object, bool> setActive)
            {
                Kind = kind;
                GetActive = getActive;
                SetActive = setActive;
            }
        }

        static readonly object BoxedTrue = true;
        static readonly object BoxedFalse = false;
        static readonly MethodInfo BindPropGetterMethod =
            typeof(PostFxAccessorCache).GetMethod("BindBoolPropertyGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindPropSetterMethod =
            typeof(PostFxAccessorCache).GetMethod("BindBoolPropertySetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo BindObjectFieldGetterMethod =
            typeof(PostFxAccessorCache).GetMethod("BindObjectFieldGetterGeneric", BindingFlags.Static | BindingFlags.NonPublic);

        readonly Dictionary<Type, ToggleAccessor> cache = new Dictionary<Type, ToggleAccessor>();

        public ToggleAccessor GetOrBind(Type type)
        {
            if (type == null) return null;
            ToggleAccessor accessor;
            if (cache.TryGetValue(type, out accessor))
                return accessor;

            accessor = BindType(type);
            cache[type] = accessor;
            return accessor;
        }

        static ToggleAccessor BindType(Type type)
        {
            // 0. HDRP FrameSettings toggle adapter: zero-alloc interface dispatch
            if (typeof(IHdrpFrameSettingsToggleTarget).IsAssignableFrom(type))
            {
                return new ToggleAccessor(
                    PostFxTargetKind.HdrpFrameSettings,
                    target => ((IHdrpFrameSettingsToggleTarget)target).active,
                    (target, value) => ((IHdrpFrameSettingsToggleTarget)target).active = value);
            }

            // 0b. Built-in Post-Processing Stack v2 toggle adapter: zero-alloc interface dispatch
            if (typeof(ILegacyPostProcessToggleTarget).IsAssignableFrom(type))
            {
                return new ToggleAccessor(
                    PostFxTargetKind.LegacyPostProcess,
                    target => ((ILegacyPostProcessToggleTarget)target).active,
                    (target, value) => ((ILegacyPostProcessToggleTarget)target).active = value);
            }

            // 1. ScriptableRendererFeature style: bool isActive property + SetActive(bool) method
            var isActiveProp = type.GetProperty("isActive", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var setActiveMethod = type.GetMethod("SetActive", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            if (isActiveProp != null && isActiveProp.PropertyType == typeof(bool) && setActiveMethod != null)
            {
                var getter = BindBoolPropertyGetter(type, isActiveProp);
                var setter = BindBoolMethodSetter(type, setActiveMethod);
                if (getter != null && setter != null)
                    return new ToggleAccessor(PostFxTargetKind.RendererFeature, getter, setter);
            }

            // 2. URP/HDRP VolumeComponent style: public bool active field or property
            var activeField = type.GetField("active", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (activeField != null)
            {
                if (activeField.FieldType == typeof(bool))
                {
                    return new ToggleAccessor(
                        PostFxTargetKind.VolumeComponent,
                        BindBoolFieldGetter(type, activeField),
                        BindBoolFieldSetter(type, activeField));
                }

                // PostProcessing v2 PostProcessEffectSettings: BoolParameter active { public bool value; }
                var wrapped = TryBindWrappedBoolParameter(type, activeField);
                if (wrapped != null) return wrapped;
            }

            var activeProp = type.GetProperty("active", BindingFlags.Instance | BindingFlags.Public);
            if (activeProp != null && activeProp.PropertyType == typeof(bool) && activeProp.CanRead && activeProp.CanWrite)
            {
                var getter = BindBoolPropertyGetter(type, activeProp);
                var setter = BindBoolPropertySetter(type, activeProp);
                if (getter != null && setter != null)
                    return new ToggleAccessor(PostFxTargetKind.VolumeComponent, getter, setter);
            }

            // 3. Built-in Behaviour / MonoBehaviour style: public bool enabled property or field
            var enabledProp = type.GetProperty("enabled", BindingFlags.Instance | BindingFlags.Public);
            if (enabledProp != null && enabledProp.PropertyType == typeof(bool) && enabledProp.CanRead && enabledProp.CanWrite)
            {
                var getter = BindBoolPropertyGetter(type, enabledProp);
                var setter = BindBoolPropertySetter(type, enabledProp);
                if (getter != null && setter != null)
                    return new ToggleAccessor(PostFxTargetKind.BehaviourComponent, getter, setter);
            }

            var enabledField = type.GetField("enabled", BindingFlags.Instance | BindingFlags.Public);
            if (enabledField != null && enabledField.FieldType == typeof(bool))
            {
                return new ToggleAccessor(
                    PostFxTargetKind.BehaviourComponent,
                    BindBoolFieldGetter(type, enabledField),
                    BindBoolFieldSetter(type, enabledField));
            }

            return null;
        }

        static ToggleAccessor TryBindWrappedBoolParameter(Type ownerType, FieldInfo paramField)
        {
            var paramType = paramField.FieldType;
            if (paramType.IsValueType) return null;

            Func<object, object> getParam = BindObjectFieldGetter(ownerType, paramField);
            if (getParam == null) return null;

            var valueField = paramType.GetField("value", BindingFlags.Instance | BindingFlags.Public);
            if (valueField != null && valueField.FieldType == typeof(bool))
            {
                var getVal = BindBoolFieldGetter(paramType, valueField);
                var setVal = BindBoolFieldSetter(paramType, valueField);
                return new ToggleAccessor(
                    PostFxTargetKind.VolumeComponent,
                    target =>
                    {
                        var p = getParam(target);
                        return p != null && getVal(p);
                    },
                    (target, value) =>
                    {
                        var p = getParam(target);
                        if (p != null) setVal(p, value);
                    });
            }

            var valueProp = paramType.GetProperty("value", BindingFlags.Instance | BindingFlags.Public);
            if (valueProp != null && valueProp.PropertyType == typeof(bool) && valueProp.CanRead && valueProp.CanWrite)
            {
                var getVal = BindBoolPropertyGetter(paramType, valueProp);
                var setVal = BindBoolPropertySetter(paramType, valueProp);
                if (getVal != null && setVal != null)
                {
                    return new ToggleAccessor(
                        PostFxTargetKind.VolumeComponent,
                        target =>
                        {
                            var p = getParam(target);
                            return p != null && getVal(p);
                        },
                        (target, value) =>
                        {
                            var p = getParam(target);
                            if (p != null) setVal(p, value);
                        });
                }
            }

            return null;
        }

        static Func<object, bool> BindBoolPropertyGetter(Type instanceType, PropertyInfo prop)
        {
            var getMethod = prop.GetGetMethod(true);
            if (getMethod == null || getMethod.IsStatic) return null;
            var binder = BindPropGetterMethod.MakeGenericMethod(getMethod.DeclaringType);
            return (Func<object, bool>)binder.Invoke(null, new object[] { getMethod });
        }

        static Func<object, bool> BindBoolPropertyGetterGeneric<TInstance>(MethodInfo getMethod)
        {
            var typed = (Func<TInstance, bool>)Delegate.CreateDelegate(typeof(Func<TInstance, bool>), getMethod);
            return target => typed((TInstance)target);
        }

        static Action<object, bool> BindBoolPropertySetter(Type instanceType, PropertyInfo prop)
        {
            var setMethod = prop.GetSetMethod(true);
            if (setMethod == null || setMethod.IsStatic) return null;
            return BindBoolMethodSetter(setMethod.DeclaringType, setMethod);
        }

        static Action<object, bool> BindBoolMethodSetter(Type declaringType, MethodInfo method)
        {
            var binder = BindPropSetterMethod.MakeGenericMethod(method.DeclaringType);
            return (Action<object, bool>)binder.Invoke(null, new object[] { method });
        }

        static Action<object, bool> BindBoolPropertySetterGeneric<TInstance>(MethodInfo setMethod)
        {
            var typed = (Action<TInstance, bool>)Delegate.CreateDelegate(typeof(Action<TInstance, bool>), setMethod);
            return (target, value) => typed((TInstance)target, value);
        }

        static Func<object, bool> BindBoolFieldGetter(Type ownerType, FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "GetBool_" + ownerType.Name + "_" + field.Name,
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

        static Action<object, bool> BindBoolFieldSetter(Type ownerType, FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "SetBool_" + ownerType.Name + "_" + field.Name,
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
                return (target, value) => field.SetValue(target, value ? BoxedTrue : BoxedFalse);
            }
        }

        static Func<object, object> BindObjectFieldGetter(Type ownerType, FieldInfo field)
        {
            try
            {
                var dm = new DynamicMethod(
                    "GetObj_" + ownerType.Name + "_" + field.Name,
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
                var binder = BindObjectFieldGetterMethod.MakeGenericMethod(ownerType);
                return (Func<object, object>)binder.Invoke(null, new object[] { field });
            }
        }

        static Func<object, object> BindObjectFieldGetterGeneric<TInstance>(FieldInfo field)
        {
            return target => field.GetValue((TInstance)target);
        }
    }

    // Exception thrown when both a scope acquisition failure and a cleanup failure occur,
    // preserving both exceptions cleanly on net35 and modern .NET targets.
    public sealed class PostFxScopeException : Exception
    {
        public Exception PrimaryException { get; }
        public Exception CleanupException { get; }

        public PostFxScopeException(string message, Exception primaryException, Exception cleanupException)
            : base(message, primaryException ?? cleanupException)
        {
            PrimaryException = primaryException;
            CleanupException = cleanupException;
        }
    }

    // Reversible, zero-allocation hot-path VR post-processing neutralizer.
    // Detects and suppresses VR-breaking full-screen post-FX across Built-in, URP,
    // HDRP, and Custom SRPs, restoring exact original state on scope exit while
    // relinquishing ownership if the game mutates a setting mid-frame.
    public sealed class PostFxNeutralizer
    {
        struct TrackedToggle
        {
            public object Target;
            public PostFxHazardKind Hazard;
            public PostFxAccessorCache.ToggleAccessor Accessor;
            public bool SuppressedInScope;
            public bool GameMutated;
        }

        struct TrackedMaterialParam
        {
            public IPostFxMaterialHandle Material;
            public string PropertyName;
            public PostFxHazardKind Hazard;
            public float SavedValue;
            public bool SuppressedInScope;
            public bool GameMutated;
        }

        public struct Scope : IDisposable
        {
            PostFxNeutralizer owner;
            readonly long generation;

            internal Scope(PostFxNeutralizer owner, long generation)
            {
                this.owner = owner;
                this.generation = generation;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndScopeFromDispose(generation);
                }
            }
        }

        readonly PostFxSignatureCatalog catalog;
        readonly PostFxAccessorCache accessors = new PostFxAccessorCache();
        readonly List<TrackedToggle> toggles = new List<TrackedToggle>(16);
        readonly List<TrackedMaterialParam> materialParams = new List<TrackedMaterialParam>(8);
        readonly List<string> scratchProps = new List<string>(8);

        PostFxHazardKind enabledMask;
        bool inScope;
        bool endingScope;
        long scopeGeneration;

        public PostFxSignatureCatalog Catalog => catalog;
        public PostFxHazardKind EnabledHazards
        {
            get => enabledMask;
            set => enabledMask = value;
        }

        public bool IsInScope => inScope;
        public int RegisteredTargetCount => toggles.Count + materialParams.Count;

        public PostFxNeutralizer(
            PostFxHazardKind enabledHazards = PostFxHazardKind.DefaultVrBreaking,
            PostFxSignatureCatalog catalog = null)
        {
            enabledMask = enabledHazards;
            this.catalog = catalog ?? new PostFxSignatureCatalog();
        }

        public bool RegisterTarget(object target, string explicitName = null)
        {
            if (target == null) return false;
            var type = target.GetType();
            var hazard = string.IsNullOrEmpty(explicitName)
                ? catalog.ClassifyType(type)
                : (catalog.ClassifyName(explicitName, explicitName) | catalog.ClassifyType(type));
            if ((hazard & enabledMask) == 0) return false;

            for (int i = 0; i < toggles.Count; ++i)
            {
                if (ReferenceEquals(toggles[i].Target, target))
                    return false;
            }

            var accessor = accessors.GetOrBind(type);
            if (accessor == null) return false;

            toggles.Add(new TrackedToggle
            {
                Target = target,
                Hazard = hazard,
                Accessor = accessor
            });
            return true;
        }

        // Scans a URP/HDRP VolumeProfile (`components` list) or PostProcessing v2
        // PostProcessProfile (`settings` list) and registers all matching hazard components.
        public int RegisterVolumeProfile(object volumeProfile)
        {
            if (volumeProfile == null) return 0;
            var type = volumeProfile.GetType();
            IList list = ExtractListMember(volumeProfile, type, "components")
                      ?? ExtractListMember(volumeProfile, type, "settings");
            if (list == null) return 0;

            int added = 0;
            for (int i = 0; i < list.Count; ++i)
            {
                if (RegisterTarget(list[i]))
                    ++added;
            }
            return added;
        }

        public int RegisterRendererFeatures(IEnumerable features)
        {
            if (features == null) return 0;
            int added = 0;
            foreach (var feature in features)
            {
                if (RegisterTarget(feature))
                    ++added;
            }
            return added;
        }

        public int RegisterShaderMaterial(IPostFxMaterialHandle material)
        {
            if (material == null) return 0;
            scratchProps.Clear();
            PostFxHazardKind matchedHazards;
            catalog.MatchMaterialProperties(material, enabledMask, scratchProps, out matchedHazards);
            if (scratchProps.Count == 0) return 0;

            int added = 0;
            for (int i = 0; i < scratchProps.Count; ++i)
            {
                string prop = scratchProps[i];
                bool exists = false;
                for (int j = 0; j < materialParams.Count; ++j)
                {
                    if (ReferenceEquals(materialParams[j].Material, material) &&
                        string.Equals(materialParams[j].PropertyName, prop, StringComparison.Ordinal))
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists) continue;

                materialParams.Add(new TrackedMaterialParam
                {
                    Material = material,
                    PropertyName = prop,
                    Hazard = matchedHazards
                });
                ++added;
            }
            return added;
        }

        public void Clear()
        {
            if (inScope)
                throw new InvalidOperationException("Cannot clear PostFxNeutralizer while a scope is active.");
            toggles.Clear();
            materialParams.Clear();
        }

        public int RemoveTargetsByKind(PostFxTargetKind kind)
        {
            if (inScope)
                throw new InvalidOperationException("Cannot remove targets from PostFxNeutralizer while a scope is active.");
            if (kind == PostFxTargetKind.ShaderMaterial)
            {
                int removedMat = materialParams.Count;
                materialParams.Clear();
                return removedMat;
            }

            int removed = 0;
            for (int i = toggles.Count - 1; i >= 0; --i)
            {
                var acc = toggles[i].Accessor;
                if (acc != null && acc.Kind == kind)
                {
                    toggles.RemoveAt(i);
                    ++removed;
                }
            }
            return removed;
        }

        public Scope BeginScope()
        {
            if (inScope)
                throw new InvalidOperationException("Nested PostFxNeutralizer scope is not supported.");
            inScope = true;
            long generation = ++scopeGeneration;

            try
            {
                for (int i = 0; i < toggles.Count; ++i)
                {
                    var entry = toggles[i];
                    if (entry.GameMutated || (entry.Hazard & enabledMask) == 0)
                        continue;

                    if (entry.Accessor.GetActive(entry.Target))
                    {
                        // Record restoration intent before mutating so a setter that
                        // mutates and then throws is still rolled back during cleanup.
                        entry.SuppressedInScope = true;
                        toggles[i] = entry;
                        entry.Accessor.SetActive(entry.Target, false);
                    }
                }

                for (int i = 0; i < materialParams.Count; ++i)
                {
                    var entry = materialParams[i];
                    if (entry.GameMutated || (entry.Hazard & enabledMask) == 0)
                        continue;

                    float current = entry.Material.GetFloat(entry.PropertyName);
                    if (current != 0f)
                    {
                        // Record saved value and restoration intent before mutating.
                        entry.SavedValue = current;
                        entry.SuppressedInScope = true;
                        materialParams[i] = entry;
                        entry.Material.SetFloat(entry.PropertyName, 0f);
                    }
                }

                return new Scope(this, generation);
            }
            catch (Exception primary)
            {
                Exception cleanup = EndScopeCore();
                if (cleanup != null)
                {
                    throw new PostFxScopeException(
                        "PostFxNeutralizer scope acquisition failed and cleanup also threw.",
                        primary,
                        cleanup);
                }
                throw;
            }
        }

        void EndScopeFromDispose(long generation)
        {
            // Reject stale or copied Scope structs from earlier acquisitions.
            if (!inScope || generation != scopeGeneration)
                return;
            Exception cleanup = EndScopeCore();
            if (cleanup != null)
                throw cleanup;
        }

        Exception EndScopeCore()
        {
            if (!inScope || endingScope) return null;
            endingScope = true;

            Exception firstCleanupException = null;

            try
            {
                // Restore in strict reverse acquisition order (material params, then toggles),
                // keeping inScope = true throughout so re-entrant callbacks cannot call
                // BeginScope() or Clear() while the loops are iterating.
                for (int i = materialParams.Count - 1; i >= 0; --i)
                {
                    var entry = materialParams[i];
                    if (!entry.SuppressedInScope) continue;
                    entry.SuppressedInScope = false;
                    materialParams[i] = entry;

                    try
                    {
                        if (entry.Material.GetFloat(entry.PropertyName) != 0f)
                        {
                            entry.GameMutated = true;
                            materialParams[i] = entry;
                        }
                        else
                        {
                            entry.Material.SetFloat(entry.PropertyName, entry.SavedValue);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (firstCleanupException == null)
                            firstCleanupException = ex;
                    }
                }

                for (int i = toggles.Count - 1; i >= 0; --i)
                {
                    var entry = toggles[i];
                    if (!entry.SuppressedInScope) continue;
                    entry.SuppressedInScope = false;
                    toggles[i] = entry;

                    try
                    {
                        // If the game externally re-enabled the effect during the render pass,
                        // relinquish ownership permanently instead of clobbering the game's state.
                        if (entry.Accessor.GetActive(entry.Target))
                        {
                            entry.GameMutated = true;
                            toggles[i] = entry;
                        }
                        else
                        {
                            entry.Accessor.SetActive(entry.Target, true);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (firstCleanupException == null)
                            firstCleanupException = ex;
                    }
                }
            }
            finally
            {
                endingScope = false;
                inScope = false;
            }

            return firstCleanupException;
        }

        public int CountActiveSuppressedByKind(PostFxTargetKind kind)
        {
            if (kind == PostFxTargetKind.ShaderMaterial)
            {
                int matCount = 0;
                for (int i = 0; i < materialParams.Count; ++i)
                {
                    if (materialParams[i].SuppressedInScope) ++matCount;
                }
                return matCount;
            }

            int count = 0;
            for (int i = 0; i < toggles.Count; ++i)
            {
                var e = toggles[i];
                if (e.SuppressedInScope && e.Accessor != null && e.Accessor.Kind == kind)
                    ++count;
            }
            return count;
        }

        public PostFxNeutralizationReport GetReport()
        {
            int suppressed = 0;
            int mutated = 0;
            PostFxHazardKind detected = PostFxHazardKind.None;
            PostFxHazardKind activeSuppressed = PostFxHazardKind.None;

            for (int i = 0; i < toggles.Count; ++i)
            {
                var e = toggles[i];
                detected |= e.Hazard;
                if (e.SuppressedInScope)
                {
                    ++suppressed;
                    activeSuppressed |= e.Hazard;
                }
                if (e.GameMutated) ++mutated;
            }

            for (int i = 0; i < materialParams.Count; ++i)
            {
                var e = materialParams[i];
                detected |= e.Hazard;
                if (e.SuppressedInScope)
                {
                    ++suppressed;
                    activeSuppressed |= e.Hazard;
                }
                if (e.GameMutated) ++mutated;
            }

            return new PostFxNeutralizationReport(
                toggles.Count + materialParams.Count,
                suppressed,
                mutated,
                detected,
                activeSuppressed);
        }

        static IList ExtractListMember(object instance, Type type, string memberName)
        {
            var field = type.GetField(memberName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
                return field.GetValue(instance) as IList;
            var prop = type.GetProperty(memberName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null && prop.CanRead)
                return prop.GetValue(instance, null) as IList;
            return null;
        }
    }
}
