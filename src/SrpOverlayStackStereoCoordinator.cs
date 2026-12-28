using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    // Explicit matrix restore policy for Overlay cameras. Callers must declare how each
    // mutated matrix should be restored rather than inferring automatic mode from matrix equality
    // (an explicit override can match Unity's automatic matrix at capture time).
    public enum SrpOverlayMatrixRestoreMode
    {
        Unspecified = 0,
        ResetToAutomatic = 1,
        RestoreCapturedMatrix = 2
    }

    public readonly struct SrpOverlayStackStereoConfig
    {
        public const string EnvEnableOverlayStereo = "UGEVR_SRP_OVERLAY_STEREO";
        public const int DefaultMaxOverlays = 16;
        public const int MaxAllowedOverlays = 64;

        public readonly bool Enabled;
        public readonly int MaxOverlays;

        public SrpOverlayStackStereoConfig(bool enabled, int maxOverlays = DefaultMaxOverlays)
        {
            Enabled = enabled;
            if (maxOverlays < 1) maxOverlays = 1;
            else if (maxOverlays > MaxAllowedOverlays) maxOverlays = MaxAllowedOverlays;
            MaxOverlays = maxOverlays;
        }

        public static SrpOverlayStackStereoConfig Disabled => new SrpOverlayStackStereoConfig(false, DefaultMaxOverlays);

        public static SrpOverlayStackStereoConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null,
            int maxOverlays = DefaultMaxOverlays)
        {
            bool enabled = RuntimeSettings.Flag(EnvEnableOverlayStereo, configEnabled, getEnv);
            return enabled
                ? new SrpOverlayStackStereoConfig(true, maxOverlays)
                : new SrpOverlayStackStereoConfig(false, maxOverlays);
        }
    }

    public readonly struct SrpOverlayStackStereoDiagnostics
    {
        public readonly bool Enabled;
        public readonly bool InScope;
        public readonly int ActiveOverlayCount;
        public readonly int LastRequiredOverlayCount;
        public readonly bool LastOverflowed;
        public readonly long ScopesStarted;
        public readonly long OverlaysConfigured;
        public readonly long DisabledOverlaysSkipped;
        public readonly long DestroyedOverlaysSkipped;
        public readonly long StackOverflows;
        public readonly long RollbacksPerformed;
        public readonly long RollbackFailures;

        public SrpOverlayStackStereoDiagnostics(
            bool enabled,
            bool inScope,
            int activeOverlayCount,
            int lastRequiredOverlayCount,
            bool lastOverflowed,
            long scopesStarted,
            long overlaysConfigured,
            long disabledOverlaysSkipped,
            long destroyedOverlaysSkipped,
            long stackOverflows,
            long rollbacksPerformed,
            long rollbackFailures)
        {
            Enabled = enabled;
            InScope = inScope;
            ActiveOverlayCount = activeOverlayCount;
            LastRequiredOverlayCount = lastRequiredOverlayCount;
            LastOverflowed = lastOverflowed;
            ScopesStarted = scopesStarted;
            OverlaysConfigured = overlaysConfigured;
            DisabledOverlaysSkipped = disabledOverlaysSkipped;
            DestroyedOverlaysSkipped = destroyedOverlaysSkipped;
            StackOverflows = stackOverflows;
            RollbacksPerformed = rollbacksPerformed;
            RollbackFailures = rollbackFailures;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(192);
            sb.Append("SRP_OVERLAY_STEREO enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" inScope=").Append(InScope ? "true" : "false");
            sb.Append(" activeOverlays=").Append(ActiveOverlayCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" requiredOverlays=").Append(LastRequiredOverlayCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overflowed=").Append(LastOverflowed ? "true" : "false");
            sb.Append(" scopes=").Append(ScopesStarted.ToString(CultureInfo.InvariantCulture));
            sb.Append(" configured=").Append(OverlaysConfigured.ToString(CultureInfo.InvariantCulture));
            sb.Append(" disabledSkipped=").Append(DisabledOverlaysSkipped.ToString(CultureInfo.InvariantCulture));
            sb.Append(" destroyedSkipped=").Append(DestroyedOverlaysSkipped.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overflows=").Append(StackOverflows.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbacks=").Append(RollbacksPerformed.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbackFailures=").Append(RollbackFailures.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state coordinator for per-eye stereo pose/projection setup
    // across a URP Base camera's active Overlay camera stack.
    // Composes SrpCameraStackClassifier for bounded URP stack discovery, records every
    // overlay camera's prior transform/view/projection state BEFORE mutating, fails closed
    // on stack overflow without partial mutation, skips disabled/destroyed overlays safely,
    // and restores in reverse acquisition order while preserving double-throw exceptions.
    public sealed class SrpOverlayStackStereoCoordinator : ISrpEyeFeature
    {
        struct SavedOverlayState
        {
            public Camera Camera;
            public Transform Transform;
            public Vector3 Position;
            public Quaternion Rotation;
            public Matrix4x4 Projection;
            public Matrix4x4 View;
            public SrpOverlayMatrixRestoreMode ProjectionRestoreMode;
            public SrpOverlayMatrixRestoreMode ViewRestoreMode;
        }

        public struct EyeScope : IDisposable
        {
            SrpOverlayStackStereoCoordinator owner;
            readonly long generation;
            public readonly bool Active;
            public readonly int ConfiguredOverlayCount;
            public readonly int RequiredOverlayCount;
            public readonly bool Overflowed;

            internal EyeScope(
                SrpOverlayStackStereoCoordinator owner,
                long generation,
                bool active,
                int configuredOverlayCount,
                int requiredOverlayCount,
                bool overflowed)
            {
                this.owner = owner;
                this.generation = generation;
                Active = active;
                ConfiguredOverlayCount = configuredOverlayCount;
                RequiredOverlayCount = requiredOverlayCount;
                Overflowed = overflowed;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.lifetime.End(current, EyeFeature.OverlayStereo, generation);
                }
            }
        }

        readonly SrpOverlayStackStereoConfig config;
        readonly SrpCameraStackClassifier classifier;
        readonly Camera[] scratchStack;
        readonly SavedOverlayState[] savedStates;

        SrpFeatureLifetime lifetime;
        ViewmodelPass.Eye alignedChild;
        int activeCount;
        int lastRequiredOverlayCount;
        bool lastOverflowed;

        long scopesStarted;
        long overlaysConfigured;
        long disabledOverlaysSkipped;
        long destroyedOverlaysSkipped;
        long stackOverflows;

        public SrpOverlayStackStereoConfig Config => config;
        public SrpCameraStackClassifier Classifier => classifier;
        public bool Enabled => config.Enabled;
        public bool IsInScope => lifetime.Busy;
        internal long ScopesStarted => scopesStarted;
        internal long RollbackFailures => lifetime.Failures;
        public int ActiveOverlayCount => activeCount;

        public static SrpOverlayStackStereoCoordinator CreateForUnity(
            SrpOverlayStackStereoConfig config,
            SrpCameraStackClassifier classifier = null)
        {
            if (!config.Enabled) return null;
            return new SrpOverlayStackStereoCoordinator(
                config,
                classifier ?? SrpCameraStackClassifier.CreateForUnity());
        }

        public SrpOverlayStackStereoCoordinator(
            SrpOverlayStackStereoConfig config,
            SrpCameraStackClassifier classifier)
        {
            this.config = config;
            this.classifier = classifier;
            int cap = config.MaxOverlays > 0 ? config.MaxOverlays : SrpOverlayStackStereoConfig.DefaultMaxOverlays;
            scratchStack = config.Enabled ? new Camera[cap] : null;
            savedStates = config.Enabled ? new SavedOverlayState[cap] : null;
        }

        public void ResetStats()
        {
            lastRequiredOverlayCount = 0;
            lastOverflowed = false;
            scopesStarted = 0;
            overlaysConfigured = 0;
            disabledOverlaysSkipped = 0;
            destroyedOverlaysSkipped = 0;
            stackOverflows = 0;
            lifetime.Rollbacks = 0;
            lifetime.Failures = 0;
        }

        public SrpOverlayStackStereoDiagnostics ReadDiagnostics()
        {
            return new SrpOverlayStackStereoDiagnostics(
                config.Enabled,
                lifetime.Busy,
                activeCount,
                lastRequiredOverlayCount,
                lastOverflowed,
                scopesStarted,
                overlaysConfigured,
                disabledOverlaysSkipped,
                destroyedOverlaysSkipped,
                stackOverflows,
                lifetime.Rollbacks,
                lifetime.Failures);
        }

        bool TryReadStack(Camera camera, out int count, out EyeScope refused)
        {
            count = 0;
            refused = default;
            if (!config.Enabled || lifetime.Busy || classifier == null || camera == null) return false;
            if (classifier.TryReadOverlayStack(camera, scratchStack, out count,
                out lastRequiredOverlayCount, out lastOverflowed)) return count != 0;
            Array.Clear(scratchStack, 0, count);
            if (lastOverflowed)
            {
                ++stackOverflows;
                refused = new EyeScope(null, 0, false, 0, lastRequiredOverlayCount, true);
            }
            return false;
        }

        // Aligned children already follow the base transform. Adopt the existing
        // camera borrow so early eye teardown can unwind it without a second pose write.
        internal EyeScope TrackAligned(Camera camera, Camera child, ViewmodelPass.Eye eye)
        {
            if (!TryReadStack(camera, out int count, out var refused)) return refused;
            bool exact = count == 1 && ReferenceEquals(scratchStack[0], child);
            Array.Clear(scratchStack, 0, count);
            if (!exact) return default;
            alignedChild = eye;
            activeCount = 1;
            ++scopesStarted;
            ++overlaysConfigured;
            return new EyeScope(this, lifetime.Begin(), true, 1, 1, false);
        }

        // Begins a reversible per-eye stereo pose/projection scope across all active, non-destroyed
        // Overlay cameras in baseCamera's URP cameraStack.
        // Callers must supply explicit restore modes for every matrix being mutated
        // (projectionRestoreMode, and viewRestoreMode when applyWorldToCameraMatrix is true).
        // Fails closed (returns inactive EyeScope with zero mutations) when disabled, nested,
        // non-URP, baseCamera is null/destroyed, restore mode is Unspecified, or stack overflows.
        public EyeScope BeginEye(
            Camera baseCamera,
            Vector3 eyePosition,
            Quaternion eyeRotation,
            Matrix4x4 eyeProjection,
            SrpOverlayMatrixRestoreMode projectionRestoreMode,
            bool applyWorldToCameraMatrix = false,
            Matrix4x4 eyeWorldToCamera = default(Matrix4x4),
            SrpOverlayMatrixRestoreMode viewRestoreMode = SrpOverlayMatrixRestoreMode.Unspecified)
        {
            if (!IsValidRestoreMode(projectionRestoreMode) ||
                (applyWorldToCameraMatrix && !IsValidRestoreMode(viewRestoreMode))) return default;
            if (!TryReadStack(baseCamera, out int writtenCount, out var refused)) return refused;

            long gen = lifetime.Begin();
            activeCount = 0;
            ++scopesStarted;

            try
            {
                for (int i = 0; i < writtenCount; ++i)
                {
                    Camera overlay = scratchStack[i];
                    scratchStack[i] = null;

                    if (overlay == null)
                    {
                        ++destroyedOverlaysSkipped;
                        continue;
                    }
                    if (!overlay.enabled)
                    {
                        ++disabledOverlaysSkipped;
                        continue;
                    }
                    if (IsAlreadyRecorded(overlay, activeCount))
                        continue;

                    // Publish only after snapshotting. Mark each matrix immediately
                    // before its setter so a setter that mutates then throws is undone.
                    var tr = overlay.transform;
                    ref var state = ref savedStates[activeCount];
                    state = new SavedOverlayState
                    {
                        Camera = overlay, Transform = tr, Position = tr.position, Rotation = tr.rotation,
                        Projection = projectionRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix
                            ? overlay.projectionMatrix : default,
                        View = applyWorldToCameraMatrix && viewRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix
                            ? overlay.worldToCameraMatrix : default
                    };
                    ++activeCount;
                    tr.position = eyePosition;
                    tr.rotation = eyeRotation;
                    state.ProjectionRestoreMode = projectionRestoreMode;
                    overlay.projectionMatrix = eyeProjection;
                    if (applyWorldToCameraMatrix)
                    {
                        state.ViewRestoreMode = viewRestoreMode;
                        overlay.worldToCameraMatrix = eyeWorldToCamera;
                    }
                    ++overlaysConfigured;
                }

                if (activeCount == 0)
                {
                    lifetime.End(this, EyeFeature.OverlayStereo, gen);
                    return default(EyeScope);
                }

                return new EyeScope(this, gen, true, activeCount, writtenCount, false);
            }
            catch (Exception primaryEx)
            {
                Array.Clear(scratchStack, 0, writtenCount);
                lifetime.End(this, EyeFeature.OverlayStereo, gen, primaryEx);
                throw;
            }
        }

        Exception ISrpEyeFeature.Restore(bool rollback)
        {
            int count = activeCount;
            activeCount = 0;
            if (alignedChild != null)
            {
                var eye = alignedChild;
                alignedChild = null;
                eye.Dispose();
                return null;
            }
            Exception firstError = null;
            for (int i = count - 1; i >= 0; --i)
            {
                ref SavedOverlayState state = ref savedStates[i];
                Camera cam = state.Camera;
                Transform tr = state.Transform;
                state.Camera = null;
                state.Transform = null;

                if (cam == null)
                {
                    ++destroyedOverlaysSkipped;
                    continue;
                }

                try
                {
                    if (state.ViewRestoreMode == SrpOverlayMatrixRestoreMode.ResetToAutomatic)
                        cam.ResetWorldToCameraMatrix();
                    else if (state.ViewRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix)
                        cam.worldToCameraMatrix = state.View;
                }
                catch (Exception ex) { firstError = firstError ?? ex; }
                try
                {
                    if (state.ProjectionRestoreMode == SrpOverlayMatrixRestoreMode.ResetToAutomatic)
                        cam.ResetProjectionMatrix();
                    else if (state.ProjectionRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix)
                        cam.projectionMatrix = state.Projection;
                }
                catch (Exception ex) { firstError = firstError ?? ex; }
                if (tr == null) continue;
                try { tr.rotation = state.Rotation; }
                catch (Exception ex) { firstError = firstError ?? ex; }
                try { tr.position = state.Position; }
                catch (Exception ex) { firstError = firstError ?? ex; }
            }
            return firstError;
        }

        bool IsAlreadyRecorded(Camera overlay, int count)
        {
            for (int j = 0; j < count; ++j)
            {
                if (ReferenceEquals(savedStates[j].Camera, overlay))
                    return true;
            }
            return false;
        }

        static bool IsValidRestoreMode(SrpOverlayMatrixRestoreMode mode)
        {
            return mode == SrpOverlayMatrixRestoreMode.ResetToAutomatic ||
                   mode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix;
        }
    }
}
