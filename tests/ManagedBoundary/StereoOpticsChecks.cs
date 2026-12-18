using System;
using System.Runtime.InteropServices;
using Ugevr;
using Valve.VR;

static class StereoOpticsChecks
{
    public static void Run(Action<bool,string> check)
    {
        int raw=0,poses=0;
        float scale=1;
        var table=new IVRSystem();
        table.GetProjectionRaw=(EVREye side,ref float l,ref float r,ref float top,ref float bottom)=>
        {
            ++raw;
            l=side==EVREye.Eye_Left?-2*scale:-scale;
            r=side==EVREye.Eye_Left?scale:2*scale;
            top=-.75f;bottom=1.25f;
        };
        table.GetEyeToHeadTransform=side=>
        {
            ++poses;
            float sign=side==EVREye.Eye_Left?-1:1;
            return new HmdMatrix34_t {m0=.9961947f,m2=sign*.087155744f,m3=sign*.032f*scale,
                m5=1,m7=.01f,m8=-sign*.087155744f,m10=.9961947f,m11=.02f};
        };
        var ptr=Marshal.AllocHGlobal(Marshal.SizeOf<IVRSystem>());
        try
        {
            Marshal.StructureToPtr(table,ptr,false);
            var runtime=new CVRSystem(ptr);
            var first=new StereoOptics(runtime);
            var panel=first[0].Frustum(1,2);
            scale=2;
            var scene=first[0].Frustum(.25,100);
            var slice=first[0].Frustum(2,3);
            var right=first[1].Frustum(1,2);
            check(panel.Left==-2 && scene.Left==-.5 && scene.Far==100 && slice.Left==-4 &&
                  slice.Bottom==-1.5 && slice.Top==2.5 && slice.Far==3,"Independent clip planes share signed eye tangents");
            check(right.Left==-1 && right.Right==2 && panel.Right==1,"Asymmetric right and left frusta");
            check(first[0].EyeToHead.Rotation.Y>0 && first[1].EyeToHead.Rotation.Y<0 &&
                  first[0].EyeToHead.Position.Z==-(double).02f && first[1].EyeToHead.Position.Y==(double).01f,
                  "Canted OpenVR rotation and reflected translation");
            check(raw==2 && poses==2,"One projection and pose query per eye across all passes");
            var second=new StereoOptics(runtime);
            check(raw==4 && poses==4 && second[1].Frustum(1,2).Right==4 &&
                  second[0].EyeToHead.Position.X==-(double).064f && first[0].EyeToHead.Position.X==-(double).032f,
                  "New calibration visible next pair without modifying earlier pose");
            bool invalid=false;
            try {second[1].Frustum(3,2);} catch(ArgumentException) {invalid=true;}
            check(invalid,"Refuse reversed slice clipping even after valid scene projection");
            var bad=new HmdMatrix34_t {m0=1,m5=1,m10=1,m11=float.NaN};
            invalid=false;
            try {StereoOptics.Pose(bad);} catch(ArgumentException) {invalid=true;}
            check(invalid,"Reject nonfinite pose after matrix storage reuse");
            long start=GC.GetAllocatedBytesForCurrentThread();
            var warm=new StereoOptics(runtime);
            long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
            check(warm[0].EyeToHead.Position.Z==-(double).02f && allocated==0,
                  "Warm calibration overwrites invalid storage without allocating pose arrays");
        }
        finally
        {
            GC.KeepAlive(table);
            Marshal.DestroyStructure<IVRSystem>(ptr);
            Marshal.FreeHGlobal(ptr);
        }
    }
}
