using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Records distinct Built-in stereo content for the v7 fixture. Execution
    // belongs to the host that owns the state-tracked producer command stream.
    internal static class UnityD3D12OpenVRFixturePattern
    {
        internal static void Record(CommandBuffer commands, RenderTexture left, RenderTexture right,
            ulong frame, RenderTargetIdentifier restoreTarget)
        {
            UnityD3D12Scheduler.RequireIssuer();
            if (commands == null || frame == 0 || !Eligible(left) || !Eligible(right) ||
                left == right || left.width != right.width || left.height != right.height)
                throw new ArgumentException("The fixture requires distinct, equal-size private linear RGBA eyes.");
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ||
                UnityPipelineAccess.GetPipeline == null || UnityPipelineAccess.GetPipeline() != null)
                throw new NotSupportedException("The fixture requires Built-in D3D12.");
            var leftPointer = left.GetNativeTexturePtr();
            var rightPointer = right.GetNativeTexturePtr();
            if (leftPointer == IntPtr.Zero || rightPointer == IntPtr.Zero || leftPointer == rightPointer)
                throw new InvalidOperationException("The fixture eyes do not have independent resources.");

            // Keep the dominant channel eye-specific and encode a changing
            // fiducial so replay can distinguish consecutive fixture frames.
            float fiducial = (frame % 251 + 1) / 255f;
            commands.SetRenderTarget(left);
            commands.ClearRenderTarget(false, true, new Color(1f, 0f, fiducial, 1f));
            commands.SetRenderTarget(right);
            commands.ClearRenderTarget(false, true, new Color(0f, 1f, fiducial, 1f));
            commands.SetRenderTarget(restoreTarget);
        }

        static bool Eligible(RenderTexture texture)
        {
            return texture && texture.IsCreated() && texture.width > 0 && texture.height > 0 &&
                texture.dimension == TextureDimension.Tex2D && texture.antiAliasing == 1 &&
                !texture.useMipMap && !texture.sRGB && texture.format == RenderTextureFormat.ARGB32;
        }
    }
}
