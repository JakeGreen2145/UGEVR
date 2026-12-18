using System;
using Valve.VR;

namespace Ugevr
{
    // A pair owns its calibration. Unity callbacks between passes may run
    // before the next headset update, so never re-query for the UI slice.
    internal struct StereoOptics
    {
        internal struct Eye
        {
            readonly float left,right,top,bottom;
            internal readonly RigidPose EyeToHead;

            internal Eye(float left,float right,float top,float bottom,HmdMatrix34_t transform)
            {
                this.left=left; this.right=right; this.top=top; this.bottom=bottom;
                EyeToHead=Pose(transform);
            }

            internal EyeFrustum Frustum(double near,double far)
            {
                return EyeProjection.FromOpenVrRaw(left,right,top,bottom,near,far);
            }
        }

        readonly Eye left,right;

        static Eye Read(CVRSystem runtime,EVREye side)
        {
            float l=0,r=0,t=0,b=0;
            runtime.GetProjectionRaw(side,ref l,ref r,ref t,ref b);
            return new Eye(l,r,t,b,runtime.GetEyeToHeadTransform(side));
        }

        internal StereoOptics(CVRSystem runtime)
        {
            left=Read(runtime,EVREye.Eye_Left);
            right=Read(runtime,EVREye.Eye_Right);
        }

        internal Eye this[int index]
        {
            get
            {
                if(index==0) return left;
                if(index==1) return right;
                throw new ArgumentOutOfRangeException("index");
            }
        }

        // TrackingMath consumes all twelve values synchronously and returns
        // a value type. No matrix data survives in a captured eye.
        [ThreadStatic] static double[] matrix;
        internal static RigidPose Pose(HmdMatrix34_t m)
        {
            if(matrix==null) matrix=new double[12];
            matrix[0]=m.m0;matrix[1]=m.m1;matrix[2]=m.m2;matrix[3]=m.m3;
            matrix[4]=m.m4;matrix[5]=m.m5;matrix[6]=m.m6;matrix[7]=m.m7;
            matrix[8]=m.m8;matrix[9]=m.m9;matrix[10]=m.m10;matrix[11]=m.m11;
            return TrackingMath.FromOpenVr(matrix);
        }
    }
}
