using System;
using UnityEngine;

namespace Ugevr
{
    // Borrow one observable desktop sample for both eyes. A change to focal
    // length, depth mapping or obliqueness is not a jitter sample.
    internal sealed class EyeJitterScope : IDisposable
    {
        Camera camera;
        readonly Camera.CameraCallback observeCallback;
        Matrix4x4 desktop;
        float dx,dy;
        Matrix4x4 stable,jittered;
        bool watching,changed,borrowed,disposed;
        int callbacks;

        internal EyeJitterScope()
        {
            observeCallback=Observe;
            disposed=true;
        }

        public EyeJitterScope(Camera camera,int width,int height)
        {
            observeCallback=Observe;
            Initialize(camera,width,height);
        }

        internal EyeJitterScope Begin(Camera camera,int width,int height)
        {
            if(!disposed) throw new InvalidOperationException("An eye jitter pass cannot overlap.");
            Initialize(camera,width,height);
            return this;
        }

        void Initialize(Camera targetCamera,int width,int height)
        {
            int sourceWidth=targetCamera.pixelWidth,sourceHeight=targetCamera.pixelHeight;
            if(sourceWidth<=0 || sourceHeight<=0 || width<=0 || height<=0)
                throw new InvalidOperationException("Projection jitter requires positive desktop and eye dimensions.");
            var baseMatrix=targetCamera.nonJitteredProjectionMatrix;
            var sample=targetCamera.projectionMatrix;
            RequirePerspective(ref baseMatrix);
            RequirePerspective(ref sample);
#if NET35
            if(baseMatrix.m00!=sample.m00 || baseMatrix.m10!=sample.m10 || baseMatrix.m20!=sample.m20 || baseMatrix.m30!=sample.m30 ||
               baseMatrix.m01!=sample.m01 || baseMatrix.m11!=sample.m11 || baseMatrix.m21!=sample.m21 || baseMatrix.m31!=sample.m31 ||
               baseMatrix.m22!=sample.m22 || baseMatrix.m32!=sample.m32 ||
               baseMatrix.m03!=sample.m03 || baseMatrix.m13!=sample.m13 || baseMatrix.m23!=sample.m23 || baseMatrix.m33!=sample.m33)
                throw new InvalidOperationException("Desktop projection differs outside the two perspective jitter terms.");
            dx=Scale(sample.m02,baseMatrix.m02,sourceWidth,width);
            dy=Scale(sample.m12,baseMatrix.m12,sourceHeight,height);
#else
            for(int i=0;i<16;i++)
                if(i!=8 && i!=9 && baseMatrix[i]!=sample[i])
                    throw new InvalidOperationException("Desktop projection differs outside the two perspective jitter terms.");
            dx=Scale(sample[0,2],baseMatrix[0,2],sourceWidth,width);
            dy=Scale(sample[1,2],baseMatrix[1,2],sourceHeight,height);
#endif
            camera=targetCamera;
            desktop=baseMatrix;
            watching=false;
            changed=false;
            borrowed=false;
            disposed=false;
            callbacks=0;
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

        static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

        static void RequirePerspective(ref Matrix4x4 m)
        {
#if NET35
            if(!Finite(m.m00) || !Finite(m.m01) || !Finite(m.m02) || !Finite(m.m03) ||
               !Finite(m.m10) || !Finite(m.m11) || !Finite(m.m12) || !Finite(m.m13) ||
               !Finite(m.m20) || !Finite(m.m21) || !Finite(m.m22) || !Finite(m.m23) ||
               !Finite(m.m30) || !Finite(m.m31) || !Finite(m.m32) || !Finite(m.m33))
                throw new InvalidOperationException("Projection jitter requires finite matrices.");
            if(m.m00<=0 || m.m11<=0 || m.m30!=0 || m.m31!=0 || m.m32!=-1 || m.m33!=0)
                throw new InvalidOperationException("Projection jitter requires a perspective camera and a retained non-jittered projection.");
#else
            for(int i=0;i<16;i++)
                if(!Finite(m[i]))
                    throw new InvalidOperationException("Projection jitter requires finite matrices.");
            if(m[0,0]<=0 || m[1,1]<=0 || m[3,0]!=0 || m[3,1]!=0 || m[3,2]!=-1 || m[3,3]!=0)
                throw new InvalidOperationException("Projection jitter requires a perspective camera and a retained non-jittered projection.");
#endif
        }

        public void Apply(Matrix4x4 stableEye,Camera separateUi=null)
        {
            if(disposed || watching) throw new InvalidOperationException("An eye jitter pass cannot overlap or reuse a disposed scope.");
            RequirePerspective(ref stableEye);
            if(separateUi!=null)
            {
                if(separateUi==camera) throw new InvalidOperationException("The jittered scene cannot double as the stable UI camera.");
                // CopyFrom may have inherited the last eye's baseline. The UI
                // projection can also have a different, oblique depth row.
                separateUi.nonJitteredProjectionMatrix=separateUi.projectionMatrix;
            }
            stable=jittered=stableEye;
#if NET35
            jittered.m02+=dx;
            jittered.m12+=dy;
#else
            jittered[0,2]+=dx;
            jittered[1,2]+=dy;
#endif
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
            return UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix, jittered) &&
                   UnityValue.ExactFiniteMatrixEqual(camera.nonJitteredProjectionMatrix, stable);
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
            camera=null;
            borrowed=false;
        }
    }
}
