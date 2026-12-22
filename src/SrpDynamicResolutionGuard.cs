using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    public readonly struct SrpDynamicResolutionDiagnostics
    {
        public readonly bool DynamicResolutionSuppressed;
        public readonly bool RenderScaleMismatchDetected;
        public readonly float ObservedRenderScale;
        public readonly long TotalScopes;
        public readonly long SuppressionsApplied;
        public readonly long RollbacksPerformed;
        public readonly long RollbackFailures;
        public readonly long GameMutatedCount;
        public readonly long RenderScaleMismatchCount;

        public SrpDynamicResolutionDiagnostics(
            bool dynamicResolutionSuppressed,
            bool renderScaleMismatchDetected,
            float observedRenderScale,
            long totalScopes,
            long suppressionsApplied,
            long rollbacksPerformed,
            long gameMutatedCount,
            long renderScaleMismatchCount,
            long rollbackFailures = 0)
        {
            DynamicResolutionSuppressed = dynamicResolutionSuppressed;
            RenderScaleMismatchDetected = renderScaleMismatchDetected;
            ObservedRenderScale = observedRenderScale;
            TotalScopes = totalScopes;
            SuppressionsApplied = suppressionsApplied;
            RollbacksPerformed = rollbacksPerformed;
            RollbackFailures = rollbackFailures;
            GameMutatedCount = gameMutatedCount;
            RenderScaleMismatchCount = renderScaleMismatchCount;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(160);
            sb.Append("SRP_DYNRES_GUARD suppressed=").Append(DynamicResolutionSuppressed ? "true" : "false");
            sb.Append(" renderScale=").Append(ObservedRenderScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" scaleMismatch=").Append(RenderScaleMismatchDetected ? "true" : "false");
            sb.Append(" scopes=").Append(TotalScopes.ToString(CultureInfo.InvariantCulture));
            sb.Append(" suppressions=").Append(SuppressionsApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbacks=").Append(RollbacksPerformed.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbackFailures=").Append(RollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" gameMutated=").Append(GameMutatedCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" scaleMismatches=").Append(RenderScaleMismatchCount.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Preserves both the primary suppression failure and the rollback restoration failure
    // whenever allowDynamicResolution suppression faults and rollback also throws.
    public sealed class SrpDynamicResolutionRollbackException : InvalidOperationException
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        public SrpDynamicResolutionRollbackException(Exception primaryException, Exception rollbackException)
            : base(
                "allowDynamicResolution suppression failed (" +
                (primaryException != null ? primaryException.Message : "unknown") +
                ") and rollback restoration also failed (" +
                (rollbackException != null ? rollbackException.Message : "unknown") + ").",
                primaryException)
        {
            PrimaryException = primaryException;
            RollbackException = rollbackException;
        }
    }

    // Zero-hard-reference, zero-alloc-steady-state guard that reversibly suppresses per-camera
    // `allowDynamicResolution` during stereo eye rendering (recording prior state BEFORE mutating
    // so mutate-then-throw setters roll back cleanly) and detects/reports URP
    // `UniversalRenderPipelineAsset.renderScale != 1.0` without mutating shared project assets.
    public sealed class SrpDynamicResolutionGuard
    {
        const string UrpAssetTypeName =
            "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset, Unity.RenderPipelines.Universal.Runtime";
        const float RenderScaleEpsilon = 0.001f;
        static readonly Func<object> DefaultPipelineAssetProvider = UnityPipelineAccess.GetPipeline ?? (() => null);

        public struct Scope : IDisposable
        {
            SrpDynamicResolutionGuard owner;
            readonly long generation;
            public readonly bool Active;
            public readonly bool SuppressedDynamicResolution;
            public readonly bool HasRenderScaleMismatch;
            public readonly float ObservedRenderScale;

            internal Scope(
                SrpDynamicResolutionGuard owner,
                long generation,
                bool suppressedDynamicResolution,
                bool hasRenderScaleMismatch,
                float observedRenderScale)
            {
                this.owner = owner;
                this.generation = generation;
                Active = true;
                SuppressedDynamicResolution = suppressedDynamicResolution;
                HasRenderScaleMismatch = hasRenderScaleMismatch;
                ObservedRenderScale = observedRenderScale;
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

        readonly Func<object, bool> getAllowDynamicResolution;
        readonly Action<object, bool> setAllowDynamicResolution;
        readonly Type urpAssetType;
        readonly Func<object, float> getUrpRenderScale;
        readonly Func<object> getActivePipelineAsset;
        readonly bool hasCameraBinding;
        readonly bool hasRenderScaleBinding;
        Type lastCheckedAssetType;
        bool lastCheckedAssetIsUrp;

        bool inScope;
        long scopeGeneration;
        object activeCamera;
        bool savedAllowDynamicResolution;
        bool suppressedInScope;
        bool lastRenderScaleMismatch;
        float lastObservedRenderScale = 1.0f;

        long totalScopes;
        long suppressionsApplied;
        long rollbacksPerformed;
        long rollbackFailures;
        long gameMutatedCount;
        long renderScaleMismatchCount;

        public bool IsCameraBindingValid => hasCameraBinding;
        public bool IsRenderScaleBindingValid => hasRenderScaleBinding;
        public bool IsInScope => inScope;
        public bool IsSuppressedInScope => inScope && suppressedInScope;
        public long SuppressionsApplied => suppressionsApplied;
        public long RollbackFailures => rollbackFailures;

        public static SrpDynamicResolutionGuard CreateForUnity()
        {
            var urpType = Type.GetType(UrpAssetTypeName, false);
            return new SrpDynamicResolutionGuard(
                typeof(Camera),
                urpType,
                DefaultPipelineAssetProvider);
        }

        public SrpDynamicResolutionGuard(
            Type cameraType,
            Type urpAssetType = null,
            Func<object> getActivePipelineAsset = null)
        {
            this.urpAssetType = urpAssetType;
            this.getActivePipelineAsset = getActivePipelineAsset;

            if (cameraType != null)
                BindBoolMember(cameraType, "allowDynamicResolution", out getAllowDynamicResolution, out setAllowDynamicResolution);

            if (urpAssetType != null && getActivePipelineAsset != null)
                getUrpRenderScale = BindFloatGetter(urpAssetType, "renderScale");

            hasCameraBinding = getAllowDynamicResolution != null && setAllowDynamicResolution != null;
            hasRenderScaleBinding = this.urpAssetType != null && getUrpRenderScale != null && this.getActivePipelineAsset != null;
        }

        public SrpDynamicResolutionGuard(
            Func<object, bool> getAllowDynamicResolution,
            Action<object, bool> setAllowDynamicResolution,
            Type urpAssetType = null,
            Func<object, float> getUrpRenderScale = null,
            Func<object> getActivePipelineAsset = null)
        {
            this.getAllowDynamicResolution = getAllowDynamicResolution;
            this.setAllowDynamicResolution = setAllowDynamicResolution;
            this.urpAssetType = urpAssetType;
            this.getUrpRenderScale = getUrpRenderScale;
            this.getActivePipelineAsset = getActivePipelineAsset;
            hasCameraBinding = getAllowDynamicResolution != null && setAllowDynamicResolution != null;
            hasRenderScaleBinding = urpAssetType != null && getUrpRenderScale != null && getActivePipelineAsset != null;
        }

        public void ResetStats()
        {
            totalScopes = 0;
            suppressionsApplied = 0;
            rollbacksPerformed = 0;
            rollbackFailures = 0;
            gameMutatedCount = 0;
            renderScaleMismatchCount = 0;
        }

        public SrpDynamicResolutionDiagnostics ReadDiagnostics()
        {
            return new SrpDynamicResolutionDiagnostics(
                inScope && suppressedInScope,
                lastRenderScaleMismatch,
                lastObservedRenderScale,
                totalScopes,
                suppressionsApplied,
                rollbacksPerformed,
                gameMutatedCount,
                renderScaleMismatchCount,
                rollbackFailures);
        }

        public Scope BeginScope(object camera)
        {
            if (inScope || !IsCameraBindingValid || IsNullOrDestroyed(camera))
                return default(Scope);

            // Read-only URP renderScale inspection (never mutates shared RenderPipelineAsset).
            float observedScale = 1.0f;
            bool scaleMismatch = false;
            if (IsRenderScaleBindingValid)
            {
                try
                {
                    object asset = getActivePipelineAsset();
                    if (asset != null)
                    {
                        Type assetType = asset.GetType();
                        bool isUrpAsset;
                        if (ReferenceEquals(assetType, urpAssetType))
                        {
                            isUrpAsset = true;
                        }
                        else if (ReferenceEquals(assetType, lastCheckedAssetType))
                        {
                            isUrpAsset = lastCheckedAssetIsUrp;
                        }
                        else
                        {
                            isUrpAsset = urpAssetType.IsInstanceOfType(asset);
                            lastCheckedAssetType = assetType;
                            lastCheckedAssetIsUrp = isUrpAsset;
                        }

                        if (isUrpAsset)
                        {
                            observedScale = getUrpRenderScale(asset);
                            if (float.IsNaN(observedScale) || float.IsInfinity(observedScale) ||
                                Math.Abs(observedScale - 1.0f) > RenderScaleEpsilon)
                            {
                                scaleMismatch = true;
                                ++renderScaleMismatchCount;
                            }
                        }
                    }
                }
                catch
                {
                    observedScale = 1.0f;
                    scaleMismatch = false;
                }
            }
            lastObservedRenderScale = observedScale;
            lastRenderScaleMismatch = scaleMismatch;

            bool prior;
            try
            {
                prior = getAllowDynamicResolution(camera);
            }
            catch
            {
                return default(Scope);
            }

            // Record prior state BEFORE mutating so a mutate-then-throw setter still rolls back cleanly.
            long gen = ++scopeGeneration;
            inScope = true;
            activeCamera = camera;
            savedAllowDynamicResolution = prior;
            suppressedInScope = false;
            ++totalScopes;

            if (prior)
            {
                suppressedInScope = true;
                try
                {
                    setAllowDynamicResolution(camera, false);
                    ++suppressionsApplied;
                }
                catch (Exception primaryEx)
                {
                    ++rollbacksPerformed;
                    Exception rollbackEx = null;
                    try
                    {
                        if (!IsNullOrDestroyed(camera))
                            setAllowDynamicResolution(camera, prior);
                    }
                    catch (Exception ex)
                    {
                        rollbackEx = ex;
                        ++rollbackFailures;
                    }
                    finally
                    {
                        activeCamera = null;
                        savedAllowDynamicResolution = false;
                        suppressedInScope = false;
                        inScope = false;
                    }
                    if (rollbackEx != null)
                        throw new SrpDynamicResolutionRollbackException(primaryEx, rollbackEx);
                    throw;
                }
            }

            return new Scope(this, gen, suppressedInScope, scaleMismatch, observedScale);
        }

        void EndScope(long generation)
        {
            // Ignore stale or copied Scope structs from earlier scopes.
            if (!inScope || generation != scopeGeneration)
                return;

            try
            {
                if (suppressedInScope && !IsNullOrDestroyed(activeCamera))
                {
                    bool current = false;
                    bool readOk = false;
                    try
                    {
                        current = getAllowDynamicResolution(activeCamera);
                        readOk = true;
                    }
                    catch { }

                    if (readOk && current)
                    {
                        // Game explicitly re-enabled allowDynamicResolution mid-eye; relinquish ownership.
                        ++gameMutatedCount;
                    }
                    else
                    {
                        setAllowDynamicResolution(activeCamera, savedAllowDynamicResolution);
                    }
                }
            }
            finally
            {
                activeCamera = null;
                savedAllowDynamicResolution = false;
                suppressedInScope = false;
                inScope = false;
            }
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

        static Func<object, float> BindFloatGetter(Type type, string memberName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            var prop = type.GetProperty(memberName, flags);
            if (prop != null && prop.PropertyType == typeof(float) && prop.CanRead)
            {
                var gm = prop.GetGetMethod(false);
                if (gm != null && !gm.IsStatic)
                    return SrpReflection.BindGetter<float>(prop.DeclaringType, prop);
            }

            var field = type.GetField(memberName, flags);
            if (field != null && field.FieldType == typeof(float))
            {
                var dm = new DynamicMethod(
                    "Ugevr_DynRes_GetFloat_" + field.DeclaringType.Name,
                    typeof(float),
                    new[] { typeof(object) },
                    field.DeclaringType,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, field.DeclaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, float>)dm.CreateDelegate(typeof(Func<object, float>));
            }
            return null;
        }

        static Action<object, bool> CompileBoolPropertySetter(Type declaringType, MethodInfo setMethod)
        {
            var dm = new DynamicMethod(
                "Ugevr_DynRes_SetProp_" + declaringType.Name,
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
                "Ugevr_DynRes_GetFld_" + field.DeclaringType.Name,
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
                "Ugevr_DynRes_SetFld_" + field.DeclaringType.Name,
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
