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
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableOverlayStereo), configEnabled);
            return enabled
                ? new SrpOverlayStackStereoConfig(true, maxOverlays)
                : new SrpOverlayStackStereoConfig(false, maxOverlays);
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

    // Preserves both the primary setup failure and the rollback restoration failure
    // whenever configuring an Overlay camera faults and reverse rollback also throws.
    public sealed class SrpOverlayStereoRollbackException : InvalidOperationException
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        public SrpOverlayStereoRollbackException(Exception primaryException, Exception rollbackException)
            : base(
                "Overlay stack stereo setup failed (" +
                (primaryException != null ? primaryException.Message : "unknown") +
                ") and rollback restoration also failed (" +
                (rollbackException != null ? rollbackException.Message : "unknown") + ").",
                primaryException)
        {
            PrimaryException = primaryException;
            RollbackException = rollbackException;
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
    public sealed class SrpOverlayStackStereoCoordinator
    {
        struct SavedOverlayState
        {
            public Camera Camera;
            public Vector3 Position;
            public Quaternion Rotation;
            public Matrix4x4 Projection;
            public Matrix4x4 View;
            public SrpOverlayMatrixRestoreMode ProjectionRestoreMode;
            public SrpOverlayMatrixRestoreMode ViewRestoreMode;
            public bool MutatedTransform;
            public bool MutatedProjection;
            public bool MutatedView;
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
                    current.EndEye(generation);
                }
            }
        }

        readonly SrpOverlayStackStereoConfig config;
        readonly SrpCameraStackClassifier classifier;
        readonly Camera[] scratchStack;
        readonly SavedOverlayState[] savedStates;

        bool inScope;
        long scopeGeneration;
        int activeCount;
        int lastRequiredOverlayCount;
        bool lastOverflowed;

        long scopesStarted;
        long overlaysConfigured;
        long disabledOverlaysSkipped;
        long destroyedOverlaysSkipped;
        long stackOverflows;
        long rollbacksPerformed;
        long rollbackFailures;

        public SrpOverlayStackStereoConfig Config => config;
        public SrpCameraStackClassifier Classifier => classifier;
        public bool Enabled => config.Enabled;
        public bool IsInScope => inScope;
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
            rollbacksPerformed = 0;
            rollbackFailures = 0;
        }

        public SrpOverlayStackStereoDiagnostics ReadDiagnostics()
        {
            return new SrpOverlayStackStereoDiagnostics(
                config.Enabled,
                inScope,
                activeCount,
                lastRequiredOverlayCount,
                lastOverflowed,
                scopesStarted,
                overlaysConfigured,
                disabledOverlaysSkipped,
                destroyedOverlaysSkipped,
                stackOverflows,
                rollbacksPerformed,
                rollbackFailures);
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
            if (!config.Enabled || inScope || classifier == null || IsNullOrDestroyed(baseCamera))
                return default(EyeScope);
            if (!IsValidRestoreMode(projectionRestoreMode))
                return default(EyeScope);
            if (applyWorldToCameraMatrix && !IsValidRestoreMode(viewRestoreMode))
                return default(EyeScope);

            int writtenCount;
            int requiredCount;
            bool truncated;
            bool stackOk = classifier.TryReadOverlayStack(
                baseCamera,
                scratchStack,
                out writtenCount,
                out requiredCount,
                out truncated);

            lastRequiredOverlayCount = requiredCount;
            lastOverflowed = truncated;

            if (!stackOk)
            {
                ClearScratchStack(writtenCount);
                if (truncated)
                {
                    ++stackOverflows;
                    return new EyeScope(null, 0L, false, 0, requiredCount, true);
                }
                return default(EyeScope);
            }

            if (writtenCount <= 0)
                return default(EyeScope);

            long gen = ++scopeGeneration;
            inScope = true;
            activeCount = 0;
            ++scopesStarted;

            try
            {
                for (int i = 0; i < writtenCount; ++i)
                {
                    Camera overlay = scratchStack[i];
                    scratchStack[i] = null;

                    if (IsNullOrDestroyed(overlay))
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

                    // Record prior state BEFORE any mutating write so a mutate-then-throw
                    // setter still rolls back only the properties actually mutated.
                    int slot = activeCount;
                    var tr = overlay.transform;
                    Vector3 savedPos = tr.position;
                    Quaternion savedRot = tr.rotation;
                    Matrix4x4 savedProj = projectionRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix
                        ? overlay.projectionMatrix
                        : default(Matrix4x4);
                    Matrix4x4 savedView = applyWorldToCameraMatrix && viewRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix
                        ? overlay.worldToCameraMatrix
                        : default(Matrix4x4);

                    savedStates[slot] = new SavedOverlayState
                    {
                        Camera = overlay,
                        Position = savedPos,
                        Rotation = savedRot,
                        Projection = savedProj,
                        View = savedView,
                        ProjectionRestoreMode = projectionRestoreMode,
                        ViewRestoreMode = viewRestoreMode,
                        MutatedTransform = false,
                        MutatedProjection = false,
                        MutatedView = false
                    };
                    activeCount = slot + 1;

                    // Apply per-eye stereo pose, projection, and optional view matrix,
                    // marking each mutation flag immediately BEFORE calling its setter.
                    savedStates[slot].MutatedTransform = true;
                    tr.position = eyePosition;
                    tr.rotation = eyeRotation;

                    savedStates[slot].MutatedProjection = true;
                    overlay.projectionMatrix = eyeProjection;

                    if (applyWorldToCameraMatrix)
                    {
                        savedStates[slot].MutatedView = true;
                        overlay.worldToCameraMatrix = eyeWorldToCamera;
                    }

                    ++overlaysConfigured;
                }

                if (activeCount == 0)
                {
                    inScope = false;
                    return default(EyeScope);
                }

                return new EyeScope(this, gen, true, activeCount, requiredCount, false);
            }
            catch (Exception primaryEx)
            {
                ClearScratchStack(writtenCount);
                ++rollbacksPerformed;
                Exception firstRollbackEx = RestoreRecordedOverlaysReverse(activeCount);
                activeCount = 0;
                inScope = false;
                if (firstRollbackEx != null)
                {
                    ++rollbackFailures;
                    throw new SrpOverlayStereoRollbackException(primaryEx, firstRollbackEx);
                }
                throw;
            }
        }

        void EndEye(long generation)
        {
            if (!inScope || generation != scopeGeneration)
                return;

            Exception firstRollbackEx;
            try
            {
                firstRollbackEx = RestoreRecordedOverlaysReverse(activeCount);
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

        // Restores recorded overlays in reverse acquisition order, isolating per-property and
        // per-overlay failures so one throwing camera never skips restoring earlier overlays.
        Exception RestoreRecordedOverlaysReverse(int count)
        {
            Exception firstError = null;
            for (int i = count - 1; i >= 0; --i)
            {
                var state = savedStates[i];
                savedStates[i] = default(SavedOverlayState);

                if (IsNullOrDestroyed(state.Camera))
                {
                    ++destroyedOverlaysSkipped;
                    continue;
                }

                if (state.MutatedView)
                {
                    try
                    {
                        if (state.ViewRestoreMode == SrpOverlayMatrixRestoreMode.ResetToAutomatic)
                            state.Camera.ResetWorldToCameraMatrix();
                        else if (state.ViewRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix)
                            state.Camera.worldToCameraMatrix = state.View;
                    }
                    catch (Exception ex)
                    {
                        if (firstError == null) firstError = ex;
                    }
                }

                if (state.MutatedProjection)
                {
                    try
                    {
                        if (state.ProjectionRestoreMode == SrpOverlayMatrixRestoreMode.ResetToAutomatic)
                            state.Camera.ResetProjectionMatrix();
                        else if (state.ProjectionRestoreMode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix)
                            state.Camera.projectionMatrix = state.Projection;
                    }
                    catch (Exception ex)
                    {
                        if (firstError == null) firstError = ex;
                    }
                }

                if (state.MutatedTransform)
                {
                    try
                    {
                        var tr = state.Camera.transform;
                        if (tr != null)
                        {
                            tr.rotation = state.Rotation;
                            tr.position = state.Position;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (firstError == null) firstError = ex;
                    }
                }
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

        void ClearScratchStack(int count)
        {
            if (scratchStack == null) return;
            int limit = count > scratchStack.Length ? scratchStack.Length : count;
            for (int i = 0; i < limit; ++i)
                scratchStack[i] = null;
        }

        static bool IsValidRestoreMode(SrpOverlayMatrixRestoreMode mode)
        {
            return mode == SrpOverlayMatrixRestoreMode.ResetToAutomatic ||
                   mode == SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix;
        }

        static bool IsNullOrDestroyed(Camera camera)
        {
            return camera == null;
        }
    }
}
