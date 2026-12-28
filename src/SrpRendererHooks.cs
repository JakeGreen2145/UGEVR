using System;
using UnityEngine;

namespace Ugevr
{
    // Installed on the Unity main thread before Injector initialization by a
    // renderer integration. Camera events alone expose neither the result of
    // context.Cull nor a way to omit only the shadow caster pass.
    public sealed class SrpRendererHooks : IDisposable
    {
        static SrpRendererHooks installed;
        readonly object asset;
        internal readonly ISrpCullResultsBridge Cull;
        internal readonly ISrpShadowGlobalBridge Globals;
        internal readonly ISrpShadowPassSuppressor Shadows;
        internal readonly ISrpSingleContextStereoBridge SingleContext;

        public SrpRendererHooks(object pipelineAsset, ISrpCullResultsBridge cull,
            ISrpShadowGlobalBridge globals, ISrpShadowPassSuppressor shadows,
            ISrpSingleContextStereoBridge singleContext = null)
        {
            var kind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
                throw new ArgumentException("Expected a URP or HDRP asset.");
            if ((globals == null) != (shadows == null))
                throw new ArgumentException("Shadow hooks require both atlas access and generation-only suppression.");
            if (installed != null) throw new InvalidOperationException("SRP hooks already installed.");
            asset = pipelineAsset;
            Cull = cull;
            Globals = globals;
            Shadows = shadows;
            SingleContext = singleContext;
            installed = this;
        }

        internal bool Current => ReferenceEquals(installed, this) && UnityPipelineAccess.GetPipeline != null &&
            UnityPipelineAccess.IsCurrent(asset);

        internal static SrpRendererHooks CurrentHooks => installed != null && installed.Current ? installed : null;

        public void Dispose()
        {
            if (ReferenceEquals(installed, this)) installed = null;
        }
    }

    // Explicit consumer contract for right-eye stereo culling handoff (e.g. SRP
    // ScriptableRenderContext reusing Left eye's CullingResults). Shared stereo culling
    // stays inactive unless a real right-eye consumer is wired.
    public interface ISrpRightEyeCullConsumer
    {
        bool ConsumeCullToken(ulong cullToken);
    }

    // Reusable, zero-allocation transactional culling sink targeting UnityEngine.Camera.cullingMatrix.
    // Snapshots prior culling matrix (including automatic vs explicit override state) in BeginUpdate()
    // and restores exact prior state on partial failure, downstream Post-FX failure, or EyeScope.Dispose().
    public sealed class UnityCameraCullingSink : ISrpCullingParametersSink
    {
        Camera target;
        bool hasSnapshot;
        bool wasAutomatic;
        Matrix4x4 savedCulling;
        int lastPlaneCount;

        public int LastPlaneCount => lastPlaneCount;
        public bool HasActiveSnapshot => hasSnapshot;

        public void Bind(Camera camera)
        {
            if (hasSnapshot)
                throw new InvalidOperationException("Cannot rebind UnityCameraCullingSink while a snapshot is active.");
            target = camera;
        }

        public void BeginUpdate()
        {
            if (target == null)
                throw new InvalidOperationException("UnityCameraCullingSink is not bound to a Camera.");
            if (hasSnapshot)
                throw new InvalidOperationException("Nested UnityCameraCullingSink.BeginUpdate() is not supported.");

            savedCulling = target.cullingMatrix;
            target.ResetCullingMatrix();
            wasAutomatic = UnityValue.ExactFiniteMatrixEqual(savedCulling, target.cullingMatrix);
            if (!wasAutomatic)
                target.cullingMatrix = savedCulling;
            hasSnapshot = true;
        }

        public void SetCullingPlaneCount(int count)
        {
            lastPlaneCount = count;
        }

        public void SetCullingPlane(int index, CullingPlane plane)
        {
            // Camera.cullingMatrix encodes the 6 frustum planes for Built-in/SRP Camera.Render().
        }

        public void SetCullingMatrix(float[] m)
        {
            if (target == null || !hasSnapshot)
                throw new InvalidOperationException("UnityCameraCullingSink.BeginUpdate() must precede SetCullingMatrix().");
            if (m == null || m.Length < 16)
                throw new ArgumentException("Expected 16-element column-major culling matrix.");

            var mat = new Matrix4x4();
            for (int col = 0; col < 4; ++col)
                for (int row = 0; row < 4; ++row)
                    mat[row, col] = m[row + 4 * col];
            target.cullingMatrix = mat;
        }

        public void Restore()
        {
            if (!hasSnapshot) return;
            hasSnapshot = false;
            if (target == null) return;
            if (wasAutomatic)
                target.ResetCullingMatrix();
            else
                target.cullingMatrix = savedCulling;
        }
    }
}
