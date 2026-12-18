using System;
using UnityEngine;

namespace Ugevr
{
    // Some built-in lighting passes still use the scalar camera FOV when a
    // custom stereo matrix is supplied. Restore it before CameraState restores
    // the desktop projection, including on a failed eye render.
    internal sealed class CameraFieldOfViewScope : IDisposable
    {
        static readonly System.Reflection.PropertyInfo physical =
            typeof(Camera).GetProperty("usePhysicalProperties");
        readonly Camera camera;
        readonly float original;
        float expected;

        public CameraFieldOfViewScope(Camera camera)
        {
            this.camera=camera;
            if(physical!=null && (bool)physical.GetValue(camera,null))
                throw new InvalidOperationException("Eye FOV override cannot borrow a physical lens.");
            original=expected=camera.fieldOfView;
            if(!(original>0 && original<180))
                throw new InvalidOperationException("Invalid desktop camera FOV.");
        }

        public void Apply(EyeFrustum eye)
        {
            // Enclose both edges of a vertically asymmetric projection.
            double tangent=Math.Max(Math.Abs(eye.Bottom),Math.Abs(eye.Top))/eye.Near;
            float value=(float)(360/Math.PI*Math.Atan(tangent));
            if(!(value>=1 && value<=179))
                throw new InvalidOperationException("Unsupported eye FOV.");
            Check();
            if(value==expected) return;
            expected=value;
            camera.fieldOfView=value;
            Check();
        }

        void Check()
        {
            if(camera==null || camera.fieldOfView!=expected)
                throw new InvalidOperationException("Camera FOV changed outside the eye override.");
        }

        public void Dispose()
        {
            Check();
            if(expected==original) return;
            camera.fieldOfView=original;
            expected=original;
            Check();
        }
    }
}
