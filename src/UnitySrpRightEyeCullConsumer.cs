using System;

namespace Ugevr
{
    // Low-level bridge for capturing Left-eye widened-frustum CullingResults (e.g. via
    // ScriptableRenderContext.Cull / SRP cull cache) and rebinding them for Right-eye rendering.
    // Implementations must keep steady-state capture/bind/restore/release paths allocation-free.
    public interface ISrpCullResultsBridge
    {
        bool IsValid { get; }
        bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle);
        bool TryBindRightEyeCull(ulong cullToken, object capturedHandle);
        void RestoreRightEyeCull();
        void ReleaseCullHandle(ref object capturedHandle);
    }

    // Concrete, zero-alloc-steady-state ISrpRightEyeCullConsumer for URP/HDRP/Custom SRP
    // shared stereo culling. Strictly validates cullToken identity (preventing stale or
    // cross-frame reuse), restores prior right-eye cull state on mid-bind failure or release,
    // and fails closed without faking SharedCullHits when capture or bind is rejected.
    public sealed class UnitySrpRightEyeCullConsumer : ISrpRightEyeCullConsumer, IDisposable
    {
        readonly ISrpCullResultsBridge bridge;

        object capturedHandle;
        ulong capturedCullToken;
        int capturedCullingMask;
        bool hasCapturedCull;
        bool hasBoundRightEye;
        bool disposed;

        long captureCount;
        long consumeCount;
        long rejectCount;
        long releaseCount;
        long faultCount;

        public bool IsReady => !disposed && bridge != null && bridge.IsValid;
        public bool HasCapturedCullResults => !disposed && hasCapturedCull && capturedCullToken != 0UL && capturedHandle != null;
        public bool HasBoundRightEye => !disposed && hasBoundRightEye;
        public ulong CapturedCullToken => capturedCullToken;
        public int CapturedCullingMask => capturedCullingMask;
        public long CaptureCount => captureCount;
        public long ConsumeCount => consumeCount;
        public long RejectCount => rejectCount;
        public long ReleaseCount => releaseCount;
        public long FaultCount => faultCount;

        public UnitySrpRightEyeCullConsumer(ISrpCullResultsBridge bridge)
        {
            this.bridge = bridge ?? throw new ArgumentNullException("bridge");
        }

        // Captures Left-eye widened-frustum CullingResults associated with `cullToken`.
        // Fails closed (returns false and clears captured state) on invalid token or bridge error.
        public bool CaptureLeftEyeCullResults(ulong cullToken, int cullingMask)
        {
            if (!IsReady || cullToken == 0UL)
            {
                ClearCapturedState();
                return false;
            }

            if (hasBoundRightEye)
                ReleaseCapturedCullResults();

            try
            {
                if (!bridge.TryCaptureLeftEyeCull(cullToken, cullingMask, ref capturedHandle) ||
                    capturedHandle == null)
                {
                    ClearCapturedState();
                    return false;
                }

                capturedCullToken = cullToken;
                capturedCullingMask = cullingMask;
                hasCapturedCull = true;
                ++captureCount;
                return true;
            }
            catch
            {
                ++faultCount;
                ClearCapturedState();
                return false;
            }
        }

        // ISrpRightEyeCullConsumer: binds captured Left-eye CullingResults for Right-eye rendering
        // ONLY when `cullToken` matches the active captured token. Restores right-eye cull state
        // and returns false on any mismatch or bridge fault so SharedCullHits is never faked.
        public bool ConsumeCullToken(ulong cullToken)
        {
            if (!IsReady || !hasCapturedCull || capturedHandle == null ||
                cullToken == 0UL || cullToken != capturedCullToken)
            {
                ++rejectCount;
                return false;
            }

            if (hasBoundRightEye)
                return true;

            try
            {
                if (!bridge.TryBindRightEyeCull(cullToken, capturedHandle))
                {
                    ++rejectCount;
                    try { bridge.RestoreRightEyeCull(); }
                    catch { ++faultCount; }
                    hasBoundRightEye = false;
                    return false;
                }

                hasBoundRightEye = true;
                ++consumeCount;
                return true;
            }
            catch
            {
                ++faultCount;
                ++rejectCount;
                try { bridge.RestoreRightEyeCull(); }
                catch { ++faultCount; }
                hasBoundRightEye = false;
                return false;
            }
        }

        // Restores Right-eye cull override (if bound) and invalidates the active cull token
        // while retaining the reusable handle slot until Dispose() for 0 B steady-state reuse.
        public void ReleaseCapturedCullResults()
        {
            bool hadState = hasCapturedCull || hasBoundRightEye;

            if (hasBoundRightEye)
            {
                hasBoundRightEye = false;
                try
                {
                    if (bridge != null)
                        bridge.RestoreRightEyeCull();
                }
                catch
                {
                    ++faultCount;
                }
            }

            hasCapturedCull = false;
            capturedCullToken = 0UL;
            capturedCullingMask = 0;

            if (hadState)
                ++releaseCount;
        }

        public void Dispose()
        {
            if (disposed) return;
            try
            {
                ReleaseCapturedCullResults();
            }
            finally
            {
                disposed = true;
                try
                {
                    if (bridge != null)
                        bridge.ReleaseCullHandle(ref capturedHandle);
                }
                catch
                {
                    ++faultCount;
                    capturedHandle = null;
                }
            }
        }

        void ClearCapturedState()
        {
            hasCapturedCull = false;
            capturedCullToken = 0UL;
            capturedCullingMask = 0;
        }
    }
}
