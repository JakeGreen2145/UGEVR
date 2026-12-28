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

            internal Eye(RigidPose pose, EyeFrustum unit)
            {
                EyeToHead = pose;
                left = (float)unit.Left;
                right = (float)unit.Right;
                top = (float)unit.Bottom;
                bottom = (float)unit.Top;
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

        internal StereoOptics(Eye first, Eye second) { left = first; right = second; }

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

        internal static RigidPose Pose(HmdMatrix34_t m)
        {
            return TrackingMath.FromOpenVr(
                m.m0, m.m1, m.m2, m.m3,
                m.m4, m.m5, m.m6, m.m7,
                m.m8, m.m9, m.m10, m.m11);
        }
    }
}
