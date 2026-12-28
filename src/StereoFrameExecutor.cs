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

        internal SrpCoordinatorRuntimeHost.EyeLease BeginEye(int index, Camera camera)
        {
            if (!pair.Active || !host.Active) return default(SrpCoordinatorRuntimeHost.EyeLease);
            return BeginEye(host, index, camera, !requireShadowBridge || host.ShadowBridgeReady, disableOcclusion);
        }

        // HDRP must enter the same scope later, on its prepared camera.
        internal static SrpCoordinatorRuntimeHost.EyeLease BeginEye(SrpCoordinatorRuntimeHost host,
            int index, Camera camera, bool shadows, bool disableOcclusion)
        {
            return host.BeginEye(index, camera, Time.frameCount,
                shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                0UL, shadows && QualitySettings.shadows != ShadowQuality.Disable, disableOcclusion);
        }

        public void Dispose() { pair.Dispose(); }
    }
}
