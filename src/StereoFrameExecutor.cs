namespace Ugevr
{
    using System;

    // Native resources may change while Unity keeps the same texture objects.
    // The transport decides when to sample them, outside the SRP feature loop.
    internal struct StereoHandles
    {
        internal readonly IntPtr Left, Right;

        internal StereoHandles(IntPtr left, IntPtr right)
        {
            Left = left;
            Right = right;
        }

        internal bool Valid { get { return Left != IntPtr.Zero && Right != IntPtr.Zero && Left != Right; } }

        internal bool Matches(IntPtr left, IntPtr right)
        {
            return Valid && Left == left && Right == right;
        }

#if !UGEVR_DIRECT_IL2CPP
        internal StereoHandles(UnityEngine.RenderTexture left, UnityEngine.RenderTexture right)
            : this(left.GetNativeTexturePtr(), right.GetNativeTexturePtr()) { }

        internal bool Current(UnityEngine.RenderTexture left, UnityEngine.RenderTexture right)
        {
            return left && right && left.IsCreated() && right.IsCreated() &&
                Matches(left.GetNativeTexturePtr(), right.GetNativeTexturePtr());
        }
#endif
    }

    // Unity cameras and direct IL2CPP targets use the same admission points.
    // Keep both the owner and mutable pass on the stack across callbacks.
    internal interface IStereoPair<T>
    {
        bool Ready(ref T state);
        bool Draw(ref T state, int index);
    }

    internal static class StereoPair
    {
        internal static bool Execute<TOwner, T>(ref TOwner owner, ref T state)
            where TOwner : struct, IStereoPair<T>
        {
            return owner.Ready(ref state) &&
                owner.Draw(ref state, 0) && owner.Ready(ref state) &&
                owner.Draw(ref state, 1) && owner.Ready(ref state);
        }
    }
}

#if !UGEVR_DIRECT_IL2CPP
namespace Ugevr
{
    using System;
    using UnityEngine;

    // One Unity producer, at most one outstanding pair. Queuing render-thread
    // work does not commit a pair. Only a matching native success can do that.
    // Retiring the session drops both pending work and its published identity.
    internal struct StereoSubmission
    {
        ulong generation, number;
        long displayTime;
        internal ulong ConfirmedGeneration { get; private set; }
        internal ulong ConfirmedFrame { get; private set; }
        internal bool Pending { get { return number != 0; } }

        internal void Schedule(ulong owner, ulong frame, long predictedTime = 0)
        {
            if (owner == 0 || frame == 0)
                throw new InvalidOperationException("Missing stereo submission identity.");
            generation = owner;
            number = frame;
            displayTime = predictedTime;
        }

        internal bool Matches(ulong owner, ulong frame)
        {
            return Pending && generation == owner && number == frame;
        }

        internal bool TryCommit(ulong owner, ulong frame, out long predictedTime)
        {
            predictedTime = 0;
            if (!Matches(owner, frame)) return false;
            number = 0;
            if (ConfirmedGeneration == owner && ConfirmedFrame >= frame) return false;
            ConfirmedGeneration = owner;
            ConfirmedFrame = frame;
            predictedTime = displayTime;
            return true;
        }

        internal void Discard() { number = 0; }
    }

#if !UGEVR_UNITY_EARLY
    internal interface IStereoWorkTiming
    {
        void BeginStereoFrameWork();
        bool CompleteStereoFrameWork();
        void CancelStereoFrameWork();
    }

    // Bind the timer to the original session even when callbacks stop or
    // replace it. Discard every unfinished sample, including early returns.
    internal struct StereoFrameWork : IDisposable
    {
        IStereoWorkTiming timer;

        internal StereoFrameWork(IStereoWorkTiming timer)
        {
            this.timer = timer;
            if (timer != null) timer.BeginStereoFrameWork();
        }

        internal void Submitted()
        {
            var current = timer;
            timer = null;
            if (current != null) current.CompleteStereoFrameWork();
        }

        public void Dispose()
        {
            var current = timer;
            timer = null;
            if (current != null) current.CancelStereoFrameWork();
        }
    }

    // Implementations own camera-specific state. The executor alone decides
    // whether a second eye may run and whether the pair may be submitted.
    internal interface IStereoEyePass
    {
        bool Current { get; }
        bool Draw(int index, RenderTexture target, StereoFrameExecutor frame);
    }

    public enum SrpSingleContextOutcome
    {
        NotAttempted = 0,
        NotArmed = 1,
        CompletedBothEyes = 2,
        LeftEyeOnlyFallback = 3,
        FailedMidPair = 4
    }

    // Optional adapter. Standalone hosts only need the Built-in camera surface.
    internal interface IOpenXRSrpEyes : IDisposable
    {
        bool Current { get; }
        RenderPipelineKind Kind { get; }
        void BeginPair(RenderTexture left, RenderTexture right);
        Camera Draw(Camera source, Camera view, int index, StereoDrawFeatures features, StereoFrameExecutor frame,
            bool requestMotion = false);
    }

    internal interface IOpenXRSingleContextEyes : IOpenXRSrpEyes
    {
        SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, Camera left, Camera right,
            StereoDrawFeatures features, StereoFrameExecutor frame);
    }

    internal interface ISingleContextEyePass : IStereoEyePass
    {
        SrpSingleContextOutcome TryRenderSingleContextPair(RenderTexture left, RenderTexture right, StereoFrameExecutor frame);
    }

    // The camera strategy prepares its view first. Only the actual rendering
    // camera participates in the lease, including private SRP history cameras.
    internal interface IStereoCameraDraw<T>
    {
        bool Render(int index, T state, SrpCoordinatorRuntimeHost.EyeLease lease);
    }

    internal enum StereoPairProgress { None, Left, Both, Failed }

    // Bind draw-only commands to the actual rendering camera, which may be a
    // private history camera. Retire them before checking or committing the eye.
    internal struct StereoDrawFeatures
    {
        internal readonly HiddenAreaMeshPass Mask;
        internal readonly D3D11VrsCamera Vrs;

        internal StereoDrawFeatures(HiddenAreaMeshPass mask, D3D11VrsCamera vrs)
        {
            Mask = mask;
            Vrs = vrs;
        }

        internal struct Scope : IDisposable
        {
            internal HiddenAreaMeshPass.Scope Mask;
            internal D3D11VrsCamera.Lease Shading;

            public void Dispose()
            {
                try { Shading.Dispose(); }
                finally { Mask.Dispose(); }
            }
        }

        internal Scope Begin(Camera camera, RenderTexture target, int index, Matrix4x4 projection,
            Camera ignoredSibling = null, bool alreadyBegun = false)
        {
            var scope = new Scope();
            if (Mask != null) scope.Mask = Mask.Begin(camera, target, index);
            try
            {
                if (Vrs != null) scope.Shading = Vrs.Begin(camera, index, projection, ignoredSibling, alreadyBegun);
                return scope;
            }
            catch { scope.Mask.Dispose(); throw; }
        }
    }

    // Capture the coordinator at pair entry. A camera callback may invalidate it
    // or install a different host, which must never inherit the previous eye.
    internal partial struct StereoFrameExecutor : IDisposable
    {
        readonly SrpCoordinatorRuntimeHost host;
        readonly bool disableOcclusion;
        readonly bool requireShadowBridge;
        SrpCoordinatorRuntimeHost.PairLease pair;
        RenderTexture checkedLeft;
        RenderTexture checkedRight;
        bool targetsAccepted;
        internal bool RequireEyeDepthTargets;

        internal StereoFrameExecutor(SrpCoordinatorRuntimeHost host, Camera camera,
            RigidPose left, EyeFrustum leftBounds, RigidPose right, EyeFrustum rightBounds,
            bool disableOcclusion = false, bool requireShadowBridge = false)
        {
            this.host = host;
            this.disableOcclusion = disableOcclusion;
            this.requireShadowBridge = requireShadowBridge;
            pair = default(SrpCoordinatorRuntimeHost.PairLease);
            checkedLeft = null;
            checkedRight = null;
            targetsAccepted = false;
            RequireEyeDepthTargets = false;
            if (host == null || !host.Active) return;
            bool shadows = !requireShadowBridge || host.ShadowBridgeReady;
            pair = host.BeginPair(Time.frameCount, camera, left, leftBounds, right, rightBounds,
                shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                disableOcclusion);
        }

        // Built-in-only adapters omit the optional SRP policies. Check the
        // generation without repeating pipeline getters or target diagnostics.
        partial void CheckTargets(RenderTexture left, RenderTexture right, ref bool accepted);
        partial void CheckGeneration(ref bool current);

        bool PairCurrent()
        {
            bool current = true;
            CheckGeneration(ref current);
            return current;
        }

        static bool Ready(RenderTexture left, RenderTexture right)
        {
            return left && right && left.IsCreated() && right.IsCreated();
        }

        // Shared target admission check (parity + MSAA/HDR target guard + created targets).
        // Cached per exact (left, right) target pair so single-context fallback never double-counts checks.
        internal bool AcceptTargets(RenderTexture left, RenderTexture right)
        {
            if (left == right) return false;
            if (checkedLeft != null && ReferenceEquals(left, checkedLeft) && ReferenceEquals(right, checkedRight))
                return targetsAccepted && Ready(left, right);
            bool accepted = true;
            CheckTargets(left, right, ref accepted);
            checkedLeft = left;
            checkedRight = right;
            targetsAccepted = accepted;
            return accepted && Ready(left, right);
        }

        // The caller owns the pair lease around any route-specific preparation.
        // Constrained calls keep mutable eye state on the stack without boxing.
        internal bool Execute<T>(ref T pass, RenderTexture left, RenderTexture right,
            StereoPairProgress progress = StereoPairProgress.None)
            where T : struct, IStereoEyePass
        {
            if (!AcceptTargets(left, right)) return false;
            var targets = new UnityPair<T> { frame = this, left = left, right = right };
            // A paired renderer may have already drawn one or both eyes. Its
            // result is subject to the same admission checks as separate draws.
            switch (progress)
            {
                case StereoPairProgress.None: return StereoPair.Execute(ref targets, ref pass);
                case StereoPairProgress.Left:
                    return targets.Ready(ref pass) && targets.Draw(ref pass, 1) && targets.Ready(ref pass);
                case StereoPairProgress.Both: return targets.Ready(ref pass);
                default: return false;
            }
        }

        internal bool ExecuteSingleContext<T>(ref T pass, RenderTexture left, RenderTexture right)
            where T : struct, ISingleContextEyePass
        {
            if (!AcceptTargets(left, right)) return false;
            var targets = new UnityPair<T> { frame = this, left = left, right = right };
            if (!targets.Ready(ref pass)) return false;
            var outcome = pass.TryRenderSingleContextPair(left, right, this);
            switch (outcome)
            {
                case SrpSingleContextOutcome.NotAttempted:
                case SrpSingleContextOutcome.NotArmed:
                    return StereoPair.Execute(ref targets, ref pass);
                case SrpSingleContextOutcome.LeftEyeOnlyFallback:
                    return targets.Ready(ref pass) && targets.Draw(ref pass, 1) && targets.Ready(ref pass);
                case SrpSingleContextOutcome.CompletedBothEyes:
                    return targets.Ready(ref pass);
                default:
                    return false;
            }
        }

        struct UnityPair<T> : IStereoPair<T> where T : struct, IStereoEyePass
        {
            internal StereoFrameExecutor frame;
            internal RenderTexture left, right;

            public bool Ready(ref T pass)
            {
                return pass.Current && left && right && left.IsCreated() && right.IsCreated() && frame.PairCurrent();
            }

            public bool Draw(ref T pass, int index)
            {
                return pass.Draw(index, index == 0 ? left : right, frame);
            }
        }

        // A copied executor must not acquire a later pair's renderer hooks.
        internal SrpCoordinatorRuntimeHost Host { get { return pair.Active && PairCurrent() ? host : null; } }
        internal bool SingleContextReady { get { return Host != null && host.SingleContextStereoReady; } }
        internal bool DisableOcclusion { get { return disableOcclusion; } }
        internal bool ShadowsEnabled
        {
            get
            {
#if UGEVR_LIMITED_QUALITY_SETTINGS
                return false;
#else
                return UseShadows && QualitySettings.shadows != ShadowQuality.Disable;
#endif
            }
        }
        internal bool UseShadows { get { return !requireShadowBridge || (host != null && host.ShadowBridgeReady); } }

        internal bool RenderCamera<TDraw, TState>(ref TDraw draw, TState state, int index,
            Camera camera, bool preparedCamera = false) where TDraw : IStereoCameraDraw<TState>
        {
            using (var lease = BeginEye(index, camera, preparedCamera))
            {
                if (!draw.Render(index, state, lease)) return false;
                if (lease.Active) lease.CommitLeftEyeIfAuthorized();
                return true;
            }
        }

        internal SrpCoordinatorRuntimeHost.EyeLease BeginEye(int index, Camera camera, bool preparedCamera = false)
        {
            if (Host == null) return default(SrpCoordinatorRuntimeHost.EyeLease);
            bool shadows = UseShadows;
            return host.BeginEye(index, camera, Time.frameCount,
                shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                0UL, ShadowsEnabled, disableOcclusion && !preparedCamera);
        }

        public void Dispose() { pair.Dispose(); }
    }
#endif
}
#endif
