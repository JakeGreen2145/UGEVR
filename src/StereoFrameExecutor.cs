using System;
using UnityEngine;

namespace Ugevr
{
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

    // Capture the coordinator at pair entry. A camera callback may invalidate it
    // or install a different host, which must never inherit the previous eye.
    internal struct StereoFrameExecutor : IDisposable
    {
        readonly SrpCoordinatorRuntimeHost host;
        readonly bool disableOcclusion;
        readonly bool requireShadowBridge;
        SrpCoordinatorRuntimeHost.PairLease pair;

        internal StereoFrameExecutor(SrpCoordinatorRuntimeHost host, Camera camera,
            RigidPose left, EyeFrustum leftBounds, RigidPose right, EyeFrustum rightBounds,
            bool disableOcclusion = false, bool requireShadowBridge = false)
        {
            this.host = host;
            this.disableOcclusion = disableOcclusion;
            this.requireShadowBridge = requireShadowBridge;
            pair = default(SrpCoordinatorRuntimeHost.PairLease);
            if (host == null || !host.Active) return;
            bool shadows = !requireShadowBridge || host.ShadowBridgeReady;
            pair = host.BeginPair(Time.frameCount, camera, left, leftBounds, right, rightBounds,
                shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                disableOcclusion);
        }

        // The caller owns the pair lease around any route-specific preparation.
        // Constrained calls keep mutable eye state on the stack without boxing.
        internal bool Execute<T>(ref T pass, RenderTexture left, RenderTexture right)
            where T : struct, IStereoEyePass
        {
            if (left == right || !Ready(left, right)) return false;
            for (int index = 0; index < 2; ++index)
            {
                if (!pass.Draw(index, index == 0 ? left : right, this)) return false;
                if (!pass.Current || !Ready(left, right)) return false;
            }
            return true;
        }

        static bool Ready(RenderTexture left, RenderTexture right)
        {
            return left && right && left.IsCreated() && right.IsCreated();
        }

        internal SrpCoordinatorRuntimeHost Host { get { return host; } }
        internal bool PairActive { get { return pair.Active && host != null && host.Active; } }
        internal bool SingleContextReady { get { return PairActive && host.SingleContextStereoReady; } }
        internal bool DisableOcclusion { get { return disableOcclusion; } }
        internal bool UseShadows { get { return !requireShadowBridge || (host != null && host.ShadowBridgeReady); } }

        internal SrpCoordinatorRuntimeHost.EyeLease BeginEye(int index, Camera camera, bool preparedCamera = false)
        {
            if (!pair.Active || !host.Active) return default(SrpCoordinatorRuntimeHost.EyeLease);
            bool shadows = !requireShadowBridge || host.ShadowBridgeReady;
            return host.BeginEye(index, camera, Time.frameCount,
                shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                0UL, shadows && QualitySettings.shadows != ShadowQuality.Disable, disableOcclusion && !preparedCamera);
        }

        public void Dispose() { pair.Dispose(); }
    }
}
