using System;

namespace Ugevr
{
    public abstract class SrpRollbackException : InvalidOperationException
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        internal SrpRollbackException(string operation, Exception primary, Exception rollback)
            : base(operation + " failed (" + (primary?.Message ?? "unknown") +
                ") and rollback restoration also failed (" + (rollback?.Message ?? "unknown") + ").", primary)
        {
            PrimaryException = primary;
            RollbackException = rollback;
        }
    }

    public sealed class SrpDynamicResolutionRollbackException : SrpRollbackException
    {
        public SrpDynamicResolutionRollbackException(Exception primaryException, Exception rollbackException)
            : base("allowDynamicResolution suppression", primaryException, rollbackException) { }
    }

    public sealed class SrpOverlayStereoRollbackException : SrpRollbackException
    {
        public SrpOverlayStereoRollbackException(Exception primaryException, Exception rollbackException)
            : base("Overlay stack stereo setup", primaryException, rollbackException) { }
    }

    public sealed class SrpPostFxSafetyRollbackException : SrpRollbackException
    {
        public SrpPostFxSafetyRollbackException(Exception primaryException, Exception rollbackException)
            : base("Stereo Post-FX suppression", primaryException, rollbackException) { }
    }

    public sealed class SrpShaderStateRollbackException : Exception
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        public SrpShaderStateRollbackException(Exception primaryException, Exception rollbackException)
            : base(
                "Shader global state rollback failed after primary exception: " +
                (rollbackException != null ? rollbackException.Message : "unknown"),
                rollbackException)
        {
            PrimaryException = primaryException;
            RollbackException = rollbackException;
        }
    }

    internal enum EyeFeature { DynamicResolution, Pipeline, Reuse, ShaderState, PostFxSafety, OverlayStereo, Neutralization }

    // One typed slot per feature per host. The live slots form the restore stack,
    // including optional effects acquired by callbacks in arbitrary order.
    internal abstract class SrpEyeSlot
    {
        internal readonly EyeFeature Feature;
        internal readonly bool Primary;
        internal bool Active { get; private set; }
        SrpEyeSlot previous;

        protected SrpEyeSlot(EyeFeature feature, bool primary)
        {
            Feature = feature;
            Primary = primary;
        }

        protected void Push(ref SrpEyeSlot top)
        {
            previous = top;
            Active = true;
            top = this;
        }

        internal static void Pop(ref SrpEyeSlot top)
        {
            var slot = top;
            top = slot.previous;
            slot.previous = null;
            slot.Active = false;
            slot.Release();
        }

        protected abstract void Release();
    }

    internal sealed class SrpEyeSlot<T> : SrpEyeSlot where T : struct, IDisposable
    {
        internal T Scope { get; private set; }

        internal SrpEyeSlot(EyeFeature feature, bool primary = false) : base(feature, primary) { }

        internal void Push(ref SrpEyeSlot top, T scope)
        {
            if (Active) throw new InvalidOperationException("Stereo feature already active: " + Feature);
            Scope = scope;
            base.Push(ref top);
        }

        protected override void Release()
        {
            // Game setters can reenter teardown. Detach before invoking them.
            var scope = Scope;
            Scope = default;
            scope.Dispose();
        }
    }

    internal interface ISrpEyeFeature
    {
        // Restore every recorded mutation and report the first error.
        Exception Restore(bool rollback);
    }

    // Stored in the feature, never in a copied lease. Retire the generation before
    // invoking game setters, but block new acquisitions until all restores finish.
    internal struct SrpFeatureLifetime
    {
        long generation;
        internal bool Busy { get; private set; }
        internal long Rollbacks, Failures;

        internal long Begin()
        {
            Busy = true;
            return ++generation;
        }

        internal bool Current(long token) => Busy && token == generation;

        internal void End(ISrpEyeFeature owner, EyeFeature feature, long token, Exception primary = null)
        {
            if (!Current(token)) return;
            ++generation;
            if (primary != null) ++Rollbacks;
            Exception error;
            try { error = owner.Restore(primary != null); }
            catch (Exception ex) { error = ex; }
            finally { Busy = false; }
            if (error == null) return;
            ++Failures;
            throw Combine(feature, primary, error);
        }

        internal static Exception Combine(EyeFeature feature, Exception primary, Exception error)
        {
            if (primary == null) return error;
            switch (feature)
            {
                case EyeFeature.ShaderState: return new SrpShaderStateRollbackException(primary, error);
                case EyeFeature.PostFxSafety: return new SrpPostFxSafetyRollbackException(primary, error);
                case EyeFeature.OverlayStereo: return new SrpOverlayStereoRollbackException(primary, error);
                case EyeFeature.DynamicResolution: return new SrpDynamicResolutionRollbackException(primary, error);
                case EyeFeature.Neutralization: return new PostFxScopeException(
                    "PostFxNeutralizer scope acquisition failed and cleanup also threw.", primary, error);
                default: return new PostFxScopeException("Stereo " + feature + " cleanup failed.", primary, error);
            }
        }
    }
}
