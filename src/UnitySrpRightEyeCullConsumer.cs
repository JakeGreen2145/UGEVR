using System;
using System.Reflection;
using UnityEngine;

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
        internal ISrpCullResultsBridge Bridge => bridge;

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

    // Production ISrpCullResultsBridge verifying Unity's SRP culling APIs
    // (ScriptableRenderContext.Cull, CullingResults, ScriptableCullingParameters,
    // Camera.TryGetCullingParameters) via reflection at startup. Fails closed
    // (IsValid == false) if any required Unity SRP culling API is absent, and
    // reuses a single handle slot for 0 B steady-state allocations.
    public sealed class UnitySrpCullResultsBridge : ISrpCullResultsBridge
    {
        sealed class CullHandleSlot
        {
            public ulong Token;
            public int CullingMask;
            public object Payload;
        }

        readonly Func<ulong, int, object> captureCallback;
        readonly Func<ulong, object, bool> bindCallback;
        readonly Action restoreCallback;
        readonly bool valid;

        bool rightEyeBound;
        ulong activeBoundToken;

        public bool IsValid => valid;
        public bool IsRightEyeBound => rightEyeBound;
        public ulong ActiveBoundToken => activeBoundToken;

        public static UnitySrpCullResultsBridge CreateForUnity(
            Func<ulong, int, object> captureCallback = null,
            Func<ulong, object, bool> bindCallback = null,
            Action restoreCallback = null)
        {
            var coreAsm = typeof(Camera).Assembly;
            Type contextType = coreAsm.GetType("UnityEngine.Rendering.ScriptableRenderContext", false) ??
                               Type.GetType("UnityEngine.Rendering.ScriptableRenderContext, UnityEngine.CoreModule", false) ??
                               Type.GetType("UnityEngine.Rendering.ScriptableRenderContext, UnityEngine", false);
            Type resultsType = coreAsm.GetType("UnityEngine.Rendering.CullingResults", false) ??
                               Type.GetType("UnityEngine.Rendering.CullingResults, UnityEngine.CoreModule", false) ??
                               Type.GetType("UnityEngine.Rendering.CullingResults, UnityEngine", false);
            Type paramsType = coreAsm.GetType("UnityEngine.Rendering.ScriptableCullingParameters", false) ??
                              Type.GetType("UnityEngine.Rendering.ScriptableCullingParameters, UnityEngine.CoreModule", false) ??
                              Type.GetType("UnityEngine.Rendering.ScriptableCullingParameters, UnityEngine", false);

            return new UnitySrpCullResultsBridge(
                contextType,
                resultsType,
                paramsType,
                typeof(Camera),
                captureCallback,
                bindCallback,
                restoreCallback);
        }

        public UnitySrpCullResultsBridge(
            Type scriptableRenderContextType,
            Type cullingResultsType,
            Type cullingParametersType,
            Type cameraType,
            Func<ulong, int, object> captureCallback = null,
            Func<ulong, object, bool> bindCallback = null,
            Action restoreCallback = null)
        {
            this.captureCallback = captureCallback;
            this.bindCallback = bindCallback;
            this.restoreCallback = restoreCallback;

            if (scriptableRenderContextType == null || cullingResultsType == null ||
                cullingParametersType == null || cameraType == null)
                return;

            try
            {
                const BindingFlags pubInst = BindingFlags.Public | BindingFlags.Instance;
                var refParamsType = cullingParametersType.MakeByRefType();

                var cullMethod = scriptableRenderContextType.GetMethod(
                    "Cull", pubInst, null, new[] { refParamsType }, null);
                var tryGetParamsSingle = cameraType.GetMethod(
                    "TryGetCullingParameters", pubInst, null, new[] { refParamsType }, null);
                var tryGetParamsStereo = cameraType.GetMethod(
                    "TryGetCullingParameters", pubInst, null, new[] { typeof(bool), refParamsType }, null);

                // Fail-closed: require Unity's SRP culling APIs AND real capture/bind/restore callbacks
                // proving Left-eye CullingResults are actually captured and consumed on Right eye.
                valid = cullMethod != null &&
                        cullMethod.ReturnType == cullingResultsType &&
                        (tryGetParamsSingle != null || tryGetParamsStereo != null) &&
                        captureCallback != null &&
                        bindCallback != null &&
                        restoreCallback != null;
            }
            catch
            {
                valid = false;
            }
        }

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
        {
            if (!valid || cullToken == 0UL || captureCallback == null) return false;
            object payload = captureCallback(cullToken, cullingMask);
            if (payload == null) return false;
            var slot = capturedHandle as CullHandleSlot;
            if (slot == null)
            {
                slot = new CullHandleSlot();
                capturedHandle = slot;
            }
            slot.Token = cullToken;
            slot.CullingMask = cullingMask;
            slot.Payload = payload;
            return true;
        }

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
        {
            if (!valid || cullToken == 0UL) return false;
            var slot = capturedHandle as CullHandleSlot;
            if (slot == null || slot.Token != cullToken || slot.Payload == null)
                return false;

            if (bindCallback != null && !bindCallback(cullToken, slot.Payload))
                return false;

            rightEyeBound = true;
            activeBoundToken = cullToken;
            return true;
        }

        public void RestoreRightEyeCull()
        {
            rightEyeBound = false;
            activeBoundToken = 0UL;
            if (restoreCallback != null)
                restoreCallback();
        }

        public void ReleaseCullHandle(ref object capturedHandle)
        {
            var slot = capturedHandle as CullHandleSlot;
            if (slot != null)
            {
                slot.Token = 0UL;
                slot.CullingMask = 0;
                slot.Payload = null;
            }
            capturedHandle = null;
        }
    }
}
