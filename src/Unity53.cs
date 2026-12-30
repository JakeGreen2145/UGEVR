#if UGEVR_UNITY53
using System;

namespace UnityEngine
{
    internal static class Unity53
    {
        // This engine exposes only automatic camera culling. A pass that
        // requires reading or overriding culling must refuse before drawing.
        extension(Camera camera)
        {
            public Matrix4x4 cullingMatrix
            {
                get => throw new NotSupportedException("Culling matrix inspection requires Unity 5.4.");
                set => throw new NotSupportedException("Culling matrix overrides require Unity 5.4.");
            }
        }

        public static void ResetCullingMatrix(this Camera camera) =>
            throw new NotSupportedException("Culling matrix reset requires Unity 5.4.");

        internal static void ValidateOpenVr(bool useEyeCullingMatrix, int poseWaitMs)
        {
            if (useEyeCullingMatrix) throw new NotSupportedException("UseEyeCullingMatrix requires Unity 5.4.");
            if (poseWaitMs != 0) throw new NotSupportedException("PoseCompletionWaitMs requires GL.Flush in Unity 5.4.");
        }

        internal static bool Flat(RenderTexture target) =>
            !target.isCubemap && !target.isVolume && target.volumeDepth == 1;

        internal static void RequireMono(Camera camera)
        {
            if (camera.stereoEnabled)
                throw new NotSupportedException("The Unity player is already rendering stereoscopically.");
        }

        extension(Graphics)
        {
            public static void CopyTexture(RenderTexture source, RenderTexture destination) =>
                throw new NotSupportedException("Texture copies require Unity 5.4.");
        }
    }
}
#endif
