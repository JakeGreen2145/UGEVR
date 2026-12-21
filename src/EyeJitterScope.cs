using System;
using UnityEngine;

namespace Ugevr
{
    // Borrow one observable desktop sample for both eyes. A change to focal
    // length, depth mapping or obliqueness is not a jitter sample.
    internal sealed class EyeJitterScope : IDisposable
    {
        readonly Camera camera;
        readonly Camera.CameraCallback observeCallback;
        readonly Matrix4x4 desktop;
        readonly float dx,dy;
        Matrix4x4 stable,jittered;
        bool watching,changed,borrowed,disposed;
        int callbacks;

        public EyeJitterScope(Camera camera,int width,int height)
        {
            this.camera=camera;
            this.observeCallback=Observe;
            int sourceWidth=camera.pixelWidth,sourceHeight=camera.pixelHeight;
            if(sourceWidth<=0 || sourceHeight<=0 || width<=0 || height<=0)
                throw new InvalidOperationException("Projection jitter requires positive desktop and eye dimensions.");
            desktop=camera.nonJitteredProjectionMatrix;
            var sample=camera.projectionMatrix;
            RequirePerspective(desktop);
            RequirePerspective(sample);
            for(int i=0;i<16;i++)
                if(i!=8 && i!=9 && desktop[i]!=sample[i])
                    throw new InvalidOperationException("Desktop projection differs outside the two perspective jitter terms.");
            dx=Scale(sample[0,2],desktop[0,2],sourceWidth,width);
            dy=Scale(sample[1,2],desktop[1,2],sourceHeight,height);
        }

        static float Scale(float sample,float baseline,int source,int target)
        {
            // The NDC span is two units. Keep the matrix sign convention on
            // both sides and allow only float rounding at the one-pixel bound.
            double pixels=((double)sample-baseline)*source*.5;
            if(Math.Abs(pixels)>1.0001)
                throw new InvalidOperationException("Desktop projection shift exceeds one pixel. Check lens and temporal overrides.");
            return (float)(2*pixels/target);
        }

        static void RequirePerspective(Matrix4x4 m)
        {
            for(int i=0;i<16;i++)
                if(float.IsNaN(m[i]) || float.IsInfinity(m[i]))
                    throw new InvalidOperationException("Projection jitter requires finite matrices.");
            if(m[0,0]<=0 || m[1,1]<=0 || m[3,0]!=0 || m[3,1]!=0 || m[3,2]!=-1 || m[3,3]!=0)
                throw new InvalidOperationException("Projection jitter requires a perspective camera and a retained non-jittered projection.");
        }

        public void Apply(Matrix4x4 stableEye,Camera separateUi=null)
        {
            if(disposed || watching) throw new InvalidOperationException("An eye jitter pass cannot overlap or reuse a disposed scope.");
            RequirePerspective(stableEye);
            if(separateUi!=null)
            {
                if(separateUi==camera) throw new InvalidOperationException("The jittered scene cannot double as the stable UI camera.");
                // CopyFrom may have inherited the last eye's baseline. The UI
                // projection can also have a different, oblique depth row.
                separateUi.nonJitteredProjectionMatrix=separateUi.projectionMatrix;
            }
            stable=jittered=stableEye;
            jittered[0,2]+=dx;
            jittered[1,2]+=dy;
            borrowed=true;
            camera.projectionMatrix=jittered;
            camera.nonJitteredProjectionMatrix=stable;
            callbacks=0;
            changed=false;
            Camera.onPreRender+=observeCallback;
            watching=true;
        }

        bool Matches()
        {
            var a=camera.projectionMatrix;
            var b=camera.nonJitteredProjectionMatrix;
            for(int i=0;i<16;i++) if(a[i]!=jittered[i] || b[i]!=stable[i]) return false;
            return true;
        }

        void Observe(Camera rendering)
        {
            if(rendering==null || rendering!=camera) return;
            ++callbacks;
            try { changed|=!Matches(); }
            catch(Exception) { changed=true; }
        }

        void Stop()
        {
            if(!watching) return;
            Camera.onPreRender-=observeCallback;
            watching=false;
        }

        public void Verify()
        {
            if(!watching) throw new InvalidOperationException("No pending eye jitter pass.");
            Stop();
            if(callbacks!=1 || changed || camera==null || !Matches())
                throw new InvalidOperationException("Eye projection jitter requires one unchanged scene camera pre-render callback.");
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            Stop();
            // CameraState restores the regular projection first.
            if(borrowed && camera!=null) camera.nonJitteredProjectionMatrix=desktop;
        }
    }
}
