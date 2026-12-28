using System;

namespace Ugevr
{
    // Device acquisition is deferred until Unity owns a live D3D11 eye texture.
    public sealed class D3D11NvapiVrsRuntimeHost : IEyeTrackedVrsSink, IDisposable
    {
        readonly D3D11NvapiVrsBridge bridge;
        readonly Action<string> warn;
        uint preset;
        bool stopped, hasCenters, legacyPackets;
        float dirtyThreshold;
        EyeGazeFoveation left, right;

        public bool EyeTrackingActive { get { return !stopped && !legacyPackets && preset != 0 && hasCenters && (left.Tracking || right.Tracking); } }

        internal void SetEyeCenters(EyeGazeFoveation leftEye, EyeGazeFoveation rightEye, float threshold)
        {
            left = leftEye;
            right = rightEye;
            dirtyThreshold = threshold;
            hasCenters = true;
        }

        public bool IsAvailable { get { return !stopped; } }
        public bool NeedsTexture { get { return !stopped && !bridge.Initialized; } }
        public IntPtr Callback { get { return bridge.Callback; } }
        public IntPtr LastCallback { get { return bridge.LastCallback; } }
        public bool IsCleanupPending { get { return bridge.IsCleanupPending; } }
        public SrpVrsTierApplyMode ApplyMode { get { return SrpVrsTierApplyMode.PresetOnly; } }

        D3D11NvapiVrsRuntimeHost(FoveatedRenderingPreset value, Action<string> warning, ID3D11NvapiVrsTransport transport)
        {
            preset = (uint)value;
            warn = warning;
            bridge = new D3D11NvapiVrsBridge(transport);
        }

        public static D3D11NvapiVrsRuntimeHost TryStart(FoveatedRenderingPreset value, bool d3d11,
            Action<string> warning, ID3D11NvapiVrsTransport transport = null)
        {
            if (!d3d11 || value == FoveatedRenderingPreset.Off || (uint)value > 3) return null;
            return new D3D11NvapiVrsRuntimeHost(value, warning, transport);
        }

        public bool TryApplyTier(SrpFoveationTier tier, float innerRadius, float middleRadius)
        {
            if (stopped || (uint)tier > 3) return false;
            preset = (uint)tier;
            return true;
        }

        public bool QueueEye(IntPtr texture, ref D3D11VrsEye eye, out int ticket)
        {
            ticket = 0;
            if (stopped || preset == 0) return false;
            eye.Preset = preset;
            if (hasCenters && !legacyPackets) (eye.Eye == 0 ? left : right).Apply(ref eye, dirtyThreshold);
            var status = NeedsTexture ? bridge.Initialize(texture) : NvVrsStatus.Ok;
            if (status == NvVrsStatus.Ok)
            {
                if (legacyPackets) { eye.Version = 1; eye.GazeValid = 0; }
                status = bridge.QueueEye(ref eye, out ticket);
                if (status == NvVrsStatus.InvalidInput && eye.Version == 2)
                {
                    // Older VRS DLLs reject v2 before reserving a ticket.
                    eye.Version = 1;
                    eye.GazeValid = 0;
                    status = bridge.QueueEye(ref eye, out ticket);
                    legacyPackets = status == NvVrsStatus.Ok;
                }
            }
            if (status == NvVrsStatus.Ok && ticket > 0) return true;
            if (status != NvVrsStatus.Busy)
            {
                Dispose();
                if (warn != null) warn("D3D11_VRS_UNAVAILABLE reason=" + status);
            }
            return false;
        }

        public void Dispose()
        {
            stopped = true;
            bridge.Dispose();
        }
    }
}
