using System;
using UnityEngine;

namespace Ugevr
{
    // Some built-in lighting passes still use the scalar camera FOV when a
    // custom stereo matrix is supplied. Restore it before CameraState restores
    // the desktop projection, including on a failed eye render.
    internal sealed class CameraFieldOfViewScope : IDisposable
    {
        static readonly Func<Camera, bool> getUsePhysicalProperties = BindPhysicalGetter();
        Camera camera;
        float original;
        float expected;
        bool active;

        static Func<Camera, bool> BindPhysicalGetter()
        {
            var property = typeof(Camera).GetProperty("usePhysicalProperties");
            var getter = property == null ? null : property.GetGetMethod(false);
            if (getter == null || getter.IsStatic || getter.ReturnType != typeof(bool)) return null;
            return (Func<Camera, bool>)Delegate.CreateDelegate(typeof(Func<Camera, bool>), getter);
        }

        public CameraFieldOfViewScope() {}

        public CameraFieldOfViewScope(Camera camera)
        {
            Begin(camera);
        }

        public CameraFieldOfViewScope Begin(Camera target)
        {
            if (active) throw new InvalidOperationException("Nested camera FOV override.");
            if (getUsePhysicalProperties != null && getUsePhysicalProperties(target))
                throw new InvalidOperationException("Eye FOV override cannot borrow a physical lens.");
            float fov = target.fieldOfView;
            if (!(fov > 0 && fov < 180))
                throw new InvalidOperationException("Invalid desktop camera FOV.");
            camera = target;
            original = expected = fov;
            active = true;
            return this;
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
            if(!active || camera==null || camera.fieldOfView!=expected)
                throw new InvalidOperationException("Camera FOV changed outside the eye override.");
        }

        public void Dispose()
        {
            if(!active) return;
            try
            {
                Check();
                if(expected==original) return;
                camera.fieldOfView=original;
                expected=original;
                Check();
            }
            finally
            {
                active=false;
                camera=null;
            }
        }
    }
}
