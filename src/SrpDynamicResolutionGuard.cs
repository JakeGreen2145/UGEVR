using System;
using System.Globalization;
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

    // Zero-hard-reference, zero-alloc-steady-state guard that reversibly suppresses per-camera
    // `allowDynamicResolution` during stereo eye rendering (recording prior state BEFORE mutating
    // so mutate-then-throw setters roll back cleanly) and detects/reports URP
    // `UniversalRenderPipelineAsset.renderScale != 1.0` without mutating shared project assets.
    public sealed class SrpDynamicResolutionGuard : ISrpEyeFeature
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
                    current.lifetime.End(current, EyeFeature.DynamicResolution, generation);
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

        SrpFeatureLifetime lifetime;
        object activeCamera;
        bool suppressedInScope;
        bool lastRenderScaleMismatch;
        float lastObservedRenderScale = 1.0f;

        long totalScopes;
        long suppressionsApplied;
        long gameMutatedCount;
        long renderScaleMismatchCount;

        public bool IsCameraBindingValid => hasCameraBinding;
        public bool IsRenderScaleBindingValid => hasRenderScaleBinding;
        public bool IsInScope => lifetime.Busy;
        public bool IsSuppressedInScope => lifetime.Busy && suppressedInScope;
        public long SuppressionsApplied => suppressionsApplied;
        public long RollbackFailures => lifetime.Failures;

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
                SrpReflection.BindBoolMember(cameraType, "allowDynamicResolution", out getAllowDynamicResolution, out setAllowDynamicResolution, compiledOnly: true);

            if (urpAssetType != null && getActivePipelineAsset != null)
                getUrpRenderScale = SrpReflection.BindMemberGetter<float>(urpAssetType, "renderScale", false);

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
            lifetime.Rollbacks = 0;
            lifetime.Failures = 0;
            gameMutatedCount = 0;
            renderScaleMismatchCount = 0;
        }

        public SrpDynamicResolutionDiagnostics ReadDiagnostics()
        {
            return new SrpDynamicResolutionDiagnostics(
                lifetime.Busy && suppressedInScope,
                lastRenderScaleMismatch,
                lastObservedRenderScale,
                totalScopes,
                suppressionsApplied,
                lifetime.Rollbacks,
                gameMutatedCount,
                renderScaleMismatchCount,
                lifetime.Failures);
        }

        public Scope BeginScope(object camera)
        {
            if (lifetime.Busy || !IsCameraBindingValid || SrpGuardBindings.IsNullOrDestroyed(camera))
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
            long gen = lifetime.Begin();
            activeCamera = camera;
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
                    lifetime.End(this, EyeFeature.DynamicResolution, gen, primaryEx);
                    throw;
                }
            }
            return new Scope(this, gen, suppressedInScope, scaleMismatch, observedScale);
        }

        Exception ISrpEyeFeature.Restore(bool rollback)
        {
            var camera = activeCamera;
            activeCamera = null;
            bool suppressed = suppressedInScope;
            suppressedInScope = false;
            if (!suppressed || SrpGuardBindings.IsNullOrDestroyed(camera)) return null;
            // Only an originally enabled camera can have been suppressed.
            if (!rollback)
            {
                try
                {
                    if (getAllowDynamicResolution(camera))
                    {
                        ++gameMutatedCount;
                        return null;
                    }
                }
                catch { }
            }
            setAllowDynamicResolution(camera, true);
            return null;
        }
    }
}
