using System;
using UnityEngine;

namespace Ugevr
{
    internal static class EyeCameraProjection
    {
        internal static Matrix4x4 Projection(StereoOptics.Eye eye,float near,float far,CameraFieldOfViewScope eyeFov=null,Position sliceNormal=default(Position),double sliceDepth=0)
        {
            if (Single.IsNaN(near) || Single.IsInfinity(near) || near<=0 || Single.IsNaN(far) || Single.IsInfinity(far) || far<=near)
                throw new InvalidOperationException("Camera clip distances must be finite, with 0 < near < far. Use an explicit profile remedy for invalid clipping.");
            EyeFrustum bounds=eye.Frustum(near,far);
            if(eyeFov!=null) eyeFov.Apply(bounds);
#if UGEVR_LEGACY_UNITY
            var projection=MonolithicUnity.Frustum(bounds,false);
#else
            var projection=Matrix4x4.Frustum((float)bounds.Left,(float)bounds.Right,(float)bounds.Bottom,(float)bounds.Top,near,far);
#endif
            if(sliceDepth>0 && (sliceNormal.X!=0 || sliceNormal.Y!=0))
            {
                // Preserve scene X/Y and W. Unity's camera space looks toward -Z.
                double slope=OverlayPanelGeometry.ClipSlope(sliceNormal,bounds);
                projection[2,0]=(float)(slope*sliceNormal.X);
                projection[2,1]=(float)(slope*sliceNormal.Y);
                projection[2,2]=(float)(-slope*sliceNormal.Z);
                projection[2,3]=(float)(-slope*sliceDepth);
            }
            return projection;
        }
    }
}
