using System;
using UnityEngine;

namespace Ugevr
{
    // Keep the scalar camera clip and the eye projection in agreement.
    internal struct EyeNearClipScope : IDisposable
    {
        readonly Camera camera;
        readonly float original,limit;
        readonly bool active;
        bool changed;
        internal float EffectiveNear { get { return active && limit < original ? limit : original; } }

        public EyeNearClipScope(Camera camera,double meters,double unitsPerMeter)
        {
            this.camera=camera;
            original=camera.nearClipPlane;
            limit=(float)(meters*unitsPerMeter);
            if(!(original>0 && original<camera.farClipPlane && limit>0 && limit<=Single.MaxValue))
                throw new InvalidOperationException("Invalid near clip or tracking scale.");
            active=true;
            changed=false;
        }

        public void Apply()
        {
            if(!active) return;
            Check();
            if(changed || original<=limit) return;
            changed=true;
            camera.nearClipPlane=limit;
            Check();
        }

        void Check()
        {
            if(camera==null || camera.nearClipPlane!=(changed?limit:original))
                throw new InvalidOperationException("Camera near clip changed outside the eye override.");
        }

        public void Dispose()
        {
            if(!active) return;
            Check();
            if(!changed) return;
            camera.nearClipPlane=original;
            changed=false;
            Check();
        }
    }
}
