using System;
using UnityEngine;

namespace Ugevr
{
    // All pair diagnostics use the same lease, including explicit checks on two
    // cameras and automatic snapshots of a camera repurposed between eyes.
    internal sealed class SrpPairValidation
    {
        internal readonly SrpMsaaAndHdrTargetGuard Msaa;
        internal readonly SrpSinglePassStereoCapabilityDetector Capability;
        internal readonly SrpRenderScaleAndViewportGuard Scale;
        internal readonly SrpStereoProjectionParityGuard Projection;
        internal readonly SrpEyeTargetParityValidator Targets = new SrpEyeTargetParityValidator();
        SrpEyeTargetCameraExpectation targetExpectation;
        internal SrpMsaaAndHdrCheckResult LastMsaa { get; private set; }
        internal SrpSinglePassCapabilitySnapshot LastCapability { get; private set; }
        internal SrpRenderScaleCheckResult LastScale { get; private set; }
        bool leftObserved;
        SrpRenderScaleAndViewportGuard.Viewport leftViewport;
        SrpStereoProjectionParityGuard.Eye leftProjection;
        internal SrpStereoProjectionParityResult LastProjection { get; private set; }

        internal SrpPairValidation(SrpCoordinatorConfig config, SrpMsaaAndHdrTargetGuard msaaAndHdrTargetGuard,
            SrpSinglePassStereoCapabilityDetector singlePassStereoDetector, SrpRenderScaleAndViewportGuard renderScaleGuard,
            SrpStereoProjectionParityGuard projectionParityGuard)
        {
            if (config.EnableMsaaAndHdrGuard)
                Msaa = msaaAndHdrTargetGuard ??
                    SrpMsaaAndHdrTargetGuard.CreateForUnity(new SrpMsaaAndHdrTargetGuardConfig(true));
            if (config.EnableSinglePassStereoProbe)
                Capability = singlePassStereoDetector ??
                    SrpSinglePassStereoCapabilityDetector.CreateForUnity(new SrpSinglePassStereoProbeConfig(true));
            if (config.EnableRenderScaleGuard)
                Scale = renderScaleGuard ??
                    SrpRenderScaleAndViewportGuard.CreateForUnity(new SrpRenderScaleGuardConfig(true));
            if (config.EnableProjectionParityGuard)
                Projection = projectionParityGuard ??
                    SrpStereoProjectionParityGuard.CreateForUnity(new SrpStereoProjectionParityConfig(true));
        }

        internal void Expect(Camera source, RenderPipelineKind kind)
        {
            if (Msaa != null) targetExpectation = new SrpEyeTargetCameraExpectation(source.allowHDR, source.allowMSAA, kind);
        }

        internal bool Probe(in SrpCoordinatorRuntimeHost.PairLease pair)
        {
            if (Capability == null) return true;
            var result = Capability.Probe();
            if (!pair.Current) return false;
            LastCapability = result;
            return true;
        }

        internal bool CheckFrameTargets(in SrpCoordinatorRuntimeHost.PairLease pair, RenderTexture left, RenderTexture right)
        {
            if (Msaa == null) return true;
            var parity = Targets.Validate(SrpEyeTargetParityValidator.Describe(left),
                SrpEyeTargetParityValidator.Describe(right), targetExpectation);
            return AcceptTargets(pair, parity);
        }

        // Before admission the lease identifies the idle boundary. During rendering
        // the same check must still refer to the active pair after a pipeline getter.
        internal bool AcceptTargets(in SrpCoordinatorRuntimeHost.PairLease pair, in SrpEyeTargetParityResult parity)
        {
            if (Msaa == null) return parity.IsValid;
            var result = Msaa.CheckTargets(parity);
            if (!pair.Current) return false;
            LastMsaa = result;
            return parity.IsValid && result.IsOk;
        }

        // The same camera may be repurposed for the second eye. Read only enabled
        // diagnostics and compare each left snapshot at most once within its pair.
        internal bool ObserveEye(in SrpCoordinatorRuntimeHost.PairLease pair, int index, Camera camera)
        {
            if (Scale == null && Projection == null) return true;
            if (index != 0 && (index != 1 || !leftObserved)) return true;
            var viewport = Scale == null ? default : new SrpRenderScaleAndViewportGuard.Viewport(camera);
            var projection = Projection == null ? default : new SrpStereoProjectionParityGuard.Eye(camera);
            if (!pair.Current) return false;
            leftObserved = index == 0;
            if (leftObserved)
            {
                leftViewport = viewport;
                leftProjection = projection;
                return true;
            }

            if (Scale != null)
            {
                var result = Scale.Validate(leftViewport, viewport);
                if (!pair.Current) return false;
                LastScale = result;
            }
            if (Projection != null)
                LastProjection = Projection.Validate(leftProjection, projection);
            return true;
        }

        internal bool CheckProjection(in SrpCoordinatorRuntimeHost.PairLease pair, Camera left, Camera right,
            float? units, out SrpStereoProjectionParityResult result)
        {
            result = default;
            if (!pair.Current || Projection == null) return false;
            try
            {
                var value = units.HasValue ? Projection.ValidateCameras(left, right, units.Value) :
                    Projection.ValidateCameras(left, right);
                if (!pair.Current) return false;
                result = LastProjection = value;
                return value.IsOk;
            }
            catch (Exception error) { pair.Fault("CheckPairStereoProjectionParity", error); return false; }
        }

        internal bool CheckScale(in SrpCoordinatorRuntimeHost.PairLease pair, Camera left, Camera right,
            out SrpRenderScaleCheckResult result)
        {
            result = default;
            if (!pair.Current || Scale == null) return false;
            try
            {
                var value = Scale.Validate(left, right);
                if (!pair.Current) return false;
                result = LastScale = value;
                return value.IsOk;
            }
            catch (Exception error) { pair.Fault("CheckPairRenderScaleAndViewport", error); return false; }
        }

        internal void EndPair() => leftObserved = false;

        internal void Reset()
        {
            LastMsaa = default;
            LastCapability = default;
            LastScale = default;
            LastProjection = default;
        }
    }
}
