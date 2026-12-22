using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace Ugevr
{
    [Flags]
    public enum SrpPostFxSafetyMask
    {
        None = 0,
        MotionBlur = 1 << 0,
        Vignette = 1 << 1,
        LensDistortion = 1 << 2,
        ChromaticAberration = 1 << 3,
        DepthOfField = 1 << 4,
        FilmGrain = 1 << 5,
        Bloom = 1 << 6,
        DefaultVrComfort = MotionBlur | Vignette | LensDistortion | ChromaticAberration | DepthOfField
    }

    public readonly struct SrpPostFxSafetyGuardConfig
    {
        public const string EnvEnablePostFxGuard = "UGEVR_SRP_POSTFX_GUARD";
        public const int DefaultMaxComponents = 32;
        public const int MaxAllowedComponents = 128;

        public readonly bool Enabled;
        public readonly SrpPostFxSafetyMask Mask;
        public readonly int MaxComponents;

        public SrpPostFxSafetyGuardConfig(
            bool enabled,
            SrpPostFxSafetyMask mask = SrpPostFxSafetyMask.DefaultVrComfort,
            int maxComponents = DefaultMaxComponents)
        {
            Enabled = enabled;
            Mask = mask;
            if (maxComponents < 1) maxComponents = 1;
            else if (maxComponents > MaxAllowedComponents) maxComponents = MaxAllowedComponents;
            MaxComponents = maxComponents;
        }

        public static SrpPostFxSafetyGuardConfig Disabled =>
            new SrpPostFxSafetyGuardConfig(false, SrpPostFxSafetyMask.DefaultVrComfort, DefaultMaxComponents);

        public static SrpPostFxSafetyGuardConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null,
            SrpPostFxSafetyMask mask = SrpPostFxSafetyMask.DefaultVrComfort,
            int maxComponents = DefaultMaxComponents)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnablePostFxGuard), configEnabled);
            return new SrpPostFxSafetyGuardConfig(enabled, mask, maxComponents);
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }

    // Preserves both the primary suppression failure and the rollback restoration failure
    // whenever suppressing a Post-FX VolumeComponent faults and reverse rollback also throws.
    public sealed class SrpPostFxSafetyRollbackException : InvalidOperationException
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        public SrpPostFxSafetyRollbackException(Exception primaryException, Exception rollbackException)
            : base(
                "Stereo Post-FX suppression failed (" +
                (primaryException != null ? primaryException.Message : "unknown") +
                ") and rollback restoration also failed (" +
                (rollbackException != null ? rollbackException.Message : "unknown") + ").",
                primaryException)
        {
            PrimaryException = primaryException;
            RollbackException = rollbackException;
        }
    }

    public readonly struct SrpPostFxSafetyDiagnostics
    {
        public readonly bool Enabled;
        public readonly bool InScope;
        public readonly int ActiveSuppressedCount;
        public readonly SrpPostFxSafetyMask Mask;
        public readonly long ScopesApplied;
        public readonly long ComponentsSuppressed;
        public readonly long DestroyedSkipped;
        public readonly long OverflowRefusals;
        public readonly long RollbacksPerformed;
        public readonly long RollbackFailures;
        public readonly long TypeCacheMisses;

        public SrpPostFxSafetyDiagnostics(
            bool enabled,
            bool inScope,
            int activeSuppressedCount,
            SrpPostFxSafetyMask mask,
            long scopesApplied,
            long componentsSuppressed,
            long destroyedSkipped,
            long overflowRefusals,
            long rollbacksPerformed,
            long rollbackFailures,
            long typeCacheMisses)
        {
            Enabled = enabled;
            InScope = inScope;
            ActiveSuppressedCount = activeSuppressedCount;
            Mask = mask;
            ScopesApplied = scopesApplied;
            ComponentsSuppressed = componentsSuppressed;
            DestroyedSkipped = destroyedSkipped;
            OverflowRefusals = overflowRefusals;
            RollbacksPerformed = rollbacksPerformed;
            RollbackFailures = rollbackFailures;
            TypeCacheMisses = typeCacheMisses;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(224);
            sb.Append("SRP_POSTFX_SAFETY enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" inScope=").Append(InScope ? "true" : "false");
            sb.Append(" activeSuppressed=").Append(ActiveSuppressedCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" mask=").Append(Mask);
            sb.Append(" scopes=").Append(ScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" suppressed=").Append(ComponentsSuppressed.ToString(CultureInfo.InvariantCulture));
            sb.Append(" destroyedSkipped=").Append(DestroyedSkipped.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overflows=").Append(OverflowRefusals.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbacks=").Append(RollbacksPerformed.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbackFailures=").Append(RollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cacheMisses=").Append(TypeCacheMisses.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state VR-comfort guard that reversibly suppresses stereo-breaking
    // URP/HDRP VolumeComponent effects (MotionBlur, Vignette, LensDistortion, ChromaticAberration,
    // DepthOfField, FilmGrain, Bloom) via bounded CLR Type-keyed compiled DynamicMethod accessors.
    // Record-before-mutate transactional StereoPostFxScope restores in reverse order on Dispose(),
    // skips mid-scope destroyed components safely, guards stale Scope copies, retains zero Unity
    // object references after teardown, and preserves RollbackException on double-throw.
    public sealed class SrpPostFxStereoSafetyGuard
    {
        const int TypeCacheCapacity = 16;

        struct ComponentTypeBinding
        {
            public Type ComponentType;
            public SrpPostFxSafetyMask Category;
            public Func<object, bool> GetActive;
            public Action<object, bool> SetActive;
        }

        struct SavedComponentEntry
        {
            public object Component;
            public Action<object, bool> SetActive;
            public bool PriorActive;
            public bool Mutated;
        }

        public struct StereoPostFxScope : IDisposable
        {
            SrpPostFxStereoSafetyGuard owner;
            readonly long generation;
            public readonly bool Active;
            public readonly int SuppressedCount;
            public readonly int EligibleCount;
            public readonly bool Overflowed;

            internal StereoPostFxScope(
                SrpPostFxStereoSafetyGuard owner,
                long generation,
                bool active,
                int suppressedCount,
                int eligibleCount,
                bool overflowed)
            {
                this.owner = owner;
                this.generation = generation;
                Active = active;
                SuppressedCount = suppressedCount;
                EligibleCount = eligibleCount;
                Overflowed = overflowed;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndScope(generation);
                }
            }
        }

        readonly SrpPostFxSafetyGuardConfig config;
        readonly ComponentTypeBinding[] typeCache = new ComponentTypeBinding[TypeCacheCapacity];
        readonly SavedComponentEntry[] savedEntries;

        int typeCacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

        bool inScope;
        bool scanning;
        long scopeGeneration;
        int activeCount;

        long scopesApplied;
        long componentsSuppressed;
        long destroyedSkipped;
        long overflowRefusals;
        long rollbacksPerformed;
        long rollbackFailures;
        long typeCacheMisses;

        public SrpPostFxSafetyGuardConfig Config => config;
        public bool Enabled => config.Enabled;
        public bool IsInScope => inScope;
        public int ActiveSuppressedCount => activeCount;
        public int RetainedComponentRefCount
        {
            get
            {
                if (savedEntries == null) return 0;
                int retained = 0;
                for (int i = 0; i < savedEntries.Length; ++i)
                {
                    if (savedEntries[i].Component != null)
                        ++retained;
                }
                return retained;
            }
        }

        public static SrpPostFxStereoSafetyGuard CreateForUnity(SrpPostFxSafetyGuardConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpPostFxStereoSafetyGuard(config);
        }

        public SrpPostFxStereoSafetyGuard(SrpPostFxSafetyGuardConfig config)
        {
            this.config = config;
            savedEntries = config.Enabled ? new SavedComponentEntry[config.MaxComponents] : null;
        }

        public void ResetStats()
        {
            scopesApplied = 0;
            componentsSuppressed = 0;
            destroyedSkipped = 0;
            overflowRefusals = 0;
            rollbacksPerformed = 0;
            rollbackFailures = 0;
            typeCacheMisses = 0;
        }

        public SrpPostFxSafetyDiagnostics ReadDiagnostics()
        {
            return new SrpPostFxSafetyDiagnostics(
                config.Enabled,
                inScope,
                activeCount,
                config.Mask,
                scopesApplied,
                componentsSuppressed,
                destroyedSkipped,
                overflowRefusals,
                rollbacksPerformed,
                rollbackFailures,
                typeCacheMisses);
        }

        public StereoPostFxScope BeginScope(object[] components, int count)
        {
            if (!config.Enabled || inScope || scanning || savedEntries == null ||
                config.Mask == SrpPostFxSafetyMask.None || components == null || count <= 0)
                return default(StereoPostFxScope);

            int limit = count > components.Length ? components.Length : count;
            return BeginScopeCore(components, null, null, limit);
        }

        public StereoPostFxScope BeginScope(IList components)
        {
            if (!config.Enabled || inScope || scanning || savedEntries == null ||
                config.Mask == SrpPostFxSafetyMask.None || components == null)
                return default(StereoPostFxScope);

            var array = components as object[];
            if (array != null)
                return array.Length > 0 ? BeginScopeCore(array, null, null, array.Length) : default(StereoPostFxScope);

            var objList = components as List<object>;
            if (objList != null)
                return objList.Count > 0 ? BeginScopeCore(null, objList, null, objList.Count) : default(StereoPostFxScope);

            int count = components.Count;
            if (count <= 0)
                return default(StereoPostFxScope);

            return BeginScopeCore(null, null, components, count);
        }

        StereoPostFxScope BeginScopeCore(object[] arraySource, List<object> objListSource, IList listSource, int count)
        {
            // Pass 1: record eligible active matching components before mutating anything.
            // Guarded against reentry; clears all staged entries if preflight throws so zero
            // Unity component references are ever retained on failure.
            // Fails closed with ZERO mutations if more eligible components exist than MaxComponents.
            int eligibleCount = 0;
            int recorded = 0;
            int maxEntries = savedEntries.Length;
            SrpPostFxSafetyMask mask = config.Mask;
            scanning = true;
            try
            {
                for (int i = 0; i < count; ++i)
                {
                    object comp = arraySource != null
                        ? arraySource[i]
                        : (objListSource != null ? objListSource[i] : listSource[i]);
                    if (IsNullOrDestroyed(comp))
                    {
                        ++destroyedSkipped;
                        continue;
                    }

                    int slot = ResolveTypeBindingSlot(comp.GetType());
                    ref ComponentTypeBinding binding = ref typeCache[slot];
                    if (binding.GetActive == null || binding.SetActive == null)
                        continue;
                    if ((binding.Category & mask) == SrpPostFxSafetyMask.None)
                        continue;
                    if (IsAlreadyRecorded(comp, recorded))
                        continue;

                    bool priorActive;
                    try { priorActive = binding.GetActive(comp); }
                    catch { continue; }

                    if (!priorActive)
                        continue;

                    ++eligibleCount;
                    if (recorded < maxEntries)
                    {
                        ref SavedComponentEntry entry = ref savedEntries[recorded++];
                        entry.Component = comp;
                        entry.SetActive = binding.SetActive;
                        entry.PriorActive = true;
                        entry.Mutated = false;
                    }
                }
            }
            catch
            {
                ClearSavedEntries(recorded);
                throw;
            }
            finally
            {
                scanning = false;
            }

            if (eligibleCount > maxEntries)
            {
                ClearSavedEntries(recorded);
                ++overflowRefusals;
                return new StereoPostFxScope(null, 0L, false, 0, eligibleCount, true);
            }

            if (recorded == 0)
                return default(StereoPostFxScope);

            long gen = ++scopeGeneration;
            inScope = true;
            activeCount = recorded;
            ++scopesApplied;

            // Pass 2: mutate recorded components (marking Mutated = true immediately BEFORE calling setter)
            try
            {
                for (int i = 0; i < recorded; ++i)
                {
                    ref SavedComponentEntry entry = ref savedEntries[i];
                    entry.Mutated = true;
                    entry.SetActive(entry.Component, false);
                    ++componentsSuppressed;
                }
                return new StereoPostFxScope(this, gen, true, recorded, eligibleCount, false);
            }
            catch (Exception primaryEx)
            {
                ++rollbacksPerformed;
                Exception firstRollbackEx = RestoreReverse(recorded);
                activeCount = 0;
                inScope = false;
                if (firstRollbackEx != null)
                {
                    ++rollbackFailures;
                    throw new SrpPostFxSafetyRollbackException(primaryEx, firstRollbackEx);
                }
                throw;
            }
        }

        void EndScope(long generation)
        {
            // Ignore stale or copied StereoPostFxScope structs from earlier scopes.
            if (!inScope || generation != scopeGeneration)
                return;

            Exception firstRollbackEx;
            try
            {
                firstRollbackEx = RestoreReverse(activeCount);
            }
            finally
            {
                activeCount = 0;
                inScope = false;
            }

            if (firstRollbackEx != null)
            {
                ++rollbackFailures;
                throw firstRollbackEx;
            }
        }

        Exception RestoreReverse(int count)
        {
            Exception firstError = null;
            for (int i = count - 1; i >= 0; --i)
            {
                var entry = savedEntries[i];
                savedEntries[i] = default(SavedComponentEntry);

                if (!entry.Mutated)
                    continue;

                if (IsNullOrDestroyed(entry.Component))
                {
                    ++destroyedSkipped;
                    continue;
                }

                try
                {
                    entry.SetActive(entry.Component, entry.PriorActive);
                }
                catch (Exception ex)
                {
                    if (firstError == null)
                        firstError = ex;
                }
            }
            return firstError;
        }

        void ClearSavedEntries(int count)
        {
            if (count > 0)
                Array.Clear(savedEntries, 0, count);
        }

        bool IsAlreadyRecorded(object component, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                if (ReferenceEquals(savedEntries[i].Component, component))
                    return true;
            }
            return false;
        }

        int ResolveTypeBindingSlot(Type componentType)
        {
            if (lastHitSlot >= 0 && lastHitSlot < typeCacheCount &&
                ReferenceEquals(typeCache[lastHitSlot].ComponentType, componentType))
                return lastHitSlot;

            for (int i = 0; i < typeCacheCount; ++i)
            {
                if (ReferenceEquals(typeCache[i].ComponentType, componentType))
                {
                    lastHitSlot = i;
                    return i;
                }
            }

            ++typeCacheMisses;
            int slot;
            if (typeCacheCount < TypeCacheCapacity)
            {
                slot = typeCacheCount++;
            }
            else
            {
                slot = nextEvictSlot;
                nextEvictSlot = (nextEvictSlot + 1) % TypeCacheCapacity;
            }

            typeCache[slot] = BuildTypeBinding(componentType);
            lastHitSlot = slot;
            return slot;
        }

        static ComponentTypeBinding BuildTypeBinding(Type componentType)
        {
            SrpPostFxSafetyMask category = ClassifyComponentType(componentType.Name);
            Func<object, bool> getter = null;
            Action<object, bool> setter = null;

            if (category != SrpPostFxSafetyMask.None && !componentType.IsValueType)
                BindBoolMember(componentType, "active", out getter, out setter);

            return new ComponentTypeBinding
            {
                ComponentType = componentType,
                Category = category,
                GetActive = getter,
                SetActive = setter
            };
        }

        static SrpPostFxSafetyMask ClassifyComponentType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return SrpPostFxSafetyMask.None;
            if (ContainsOrdinalIgnoreCase(typeName, "MotionBlur"))
                return SrpPostFxSafetyMask.MotionBlur;
            if (ContainsOrdinalIgnoreCase(typeName, "Vignette"))
                return SrpPostFxSafetyMask.Vignette;
            if (ContainsOrdinalIgnoreCase(typeName, "LensDistortion"))
                return SrpPostFxSafetyMask.LensDistortion;
            if (ContainsOrdinalIgnoreCase(typeName, "ChromaticAberration"))
                return SrpPostFxSafetyMask.ChromaticAberration;
            if (ContainsOrdinalIgnoreCase(typeName, "DepthOfField"))
                return SrpPostFxSafetyMask.DepthOfField;
            if (ContainsOrdinalIgnoreCase(typeName, "FilmGrain") || string.Equals(typeName, "Grain", StringComparison.OrdinalIgnoreCase))
                return SrpPostFxSafetyMask.FilmGrain;
            if (ContainsOrdinalIgnoreCase(typeName, "Bloom"))
                return SrpPostFxSafetyMask.Bloom;
            return SrpPostFxSafetyMask.None;
        }

        static bool ContainsOrdinalIgnoreCase(string haystack, string needle)
        {
            return haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsNullOrDestroyed(object obj)
        {
            if (obj == null) return true;
            var uo = obj as UnityEngine.Object;
            return !ReferenceEquals(uo, null) && uo == null;
        }

        static void BindBoolMember(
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
                "Ugevr_PostFxSafety_SetProp_" + declaringType.Name,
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
                "Ugevr_PostFxSafety_GetFld_" + field.DeclaringType.Name,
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
                "Ugevr_PostFxSafety_SetFld_" + field.DeclaringType.Name,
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
}
