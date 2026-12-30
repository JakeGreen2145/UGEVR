#if UGEVR_LEGACY_UNITY
using UnityEngine;

namespace Ugevr
{
    // The monolithic engine predates Matrix4x4.Frustum and the scaled Blit
    // overload. Camera ownership and projection bounds stay with the common path.
    internal static class MonolithicUnity
    {
        internal static Matrix4x4 Frustum(EyeFrustum bounds, bool flipY)
        {
            var projection = new Matrix4x4();
            bounds.ProjectionTerms(flipY, out projection.m00, out projection.m11, out projection.m02,
                out projection.m12, out projection.m22, out projection.m32, out projection.m23);
            return projection;
        }

#if !UGEVR_UNITY_EARLY
        internal static void Blit(Texture source, RenderTexture destination, Vector2 scale, Vector2 offset)
        {
            if (scale.x == 1 && scale.y == 1 && offset.x == 0 && offset.y == 0)
            {
                Graphics.Blit(source, destination);
                return;
            }
            using (new RenderTargetScope(pushMatrix: true))
            {
                RenderTexture.active = destination;
                GL.LoadPixelMatrix(0, 1, 1, 0);
                Graphics.DrawTexture(new Rect(0, 0, 1, 1), source,
                    new Rect(offset.x, offset.y, scale.x, scale.y), 0, 0, 0, 0);
            }
        }
#endif
    }
}
#endif
