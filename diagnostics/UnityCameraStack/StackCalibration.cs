using System;
using System.Reflection;
using UnityEngine;

// Feed raw OpenVR samples at the runtime boundary. Load the built DLL only
// in the disposable player so the editor never imports injector plugins.
sealed class StackCalibration
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    readonly object eye, pose, zero;
    readonly MethodInfo projection;

    static object Matrix(Type type, float[] entries)
    {
        var value = Activator.CreateInstance(type);
        for(int i=0;i<12;i++) type.GetField("m"+i).SetValue(value,entries[i]);
        return value;
    }

    public StackCalibration(Assembly assembly, int side, bool canted)
    {
        var matrix = assembly.GetType("Valve.VR.HmdMatrix34_t",true);
        var eyeType = assembly.GetType("Ugevr.StereoOptics+Eye",true);
        var tracking = assembly.GetType("Ugevr.TrackingMath",true);
        var read = assembly.GetType("Ugevr.StereoOptics",true)
                           .GetMethod("Pose",BindingFlags.Static|BindingFlags.NonPublic);
        var origin = Activator.CreateInstance(assembly.GetType("Ugevr.TrackingOrigin",true));
        zero = Activator.CreateInstance(assembly.GetType("Ugevr.Position",true));
        projection = assembly.GetType("Ugevr.EyeCameraProjection",true)
                             .GetMethod("Projection",BindingFlags.Static|BindingFlags.NonPublic);
        float sign = side==0 ? -1 : 1;
        float sin = canted ? -sign*.087155744f : 0;
        float cos = canted ? .9961947f : 1;
        float dx = side==0 ? -.0625f : .03125f;
        float dy = !canted ? 0 : side==0 ? .0625f : -.03125f;
        var transform = Matrix(matrix,new float[]{cos,0,sin,sign*.032f, 0,1,0,0, -sin,0,cos,0});
        eye = Activator.CreateInstance(eyeType,Instance,null,
            new object[]{-1+dx,1+dx,-1+dy,1+dy,transform},null);
        var identity = new float[]{1,0,0,0, 0,1,0,0, 0,0,1,0};
        var anchor = read.Invoke(null,new[]{Matrix(matrix,identity)});
        if(canted) { identity[3]=.016f; identity[7]=.012f; }
        var head = read.Invoke(null,new[]{Matrix(matrix,identity)});
        pose = tracking.GetMethod("ComposeEye").Invoke(null,new object[]{
            anchor,head,eyeType.GetField("EyeToHead",Instance).GetValue(eye),origin,canted?.875:1.0,true});
    }

    static float Component(object value,string name)
    {
        return (float)(double)value.GetType().GetField(name).GetValue(value);
    }

    public void Apply(Transform camera)
    {
        var p=pose.GetType().GetField("Position").GetValue(pose);
        var q=pose.GetType().GetField("Rotation").GetValue(pose);
        camera.position=new Vector3(Component(p,"X"),Component(p,"Y"),Component(p,"Z"));
        camera.rotation=new Quaternion(Component(q,"X"),Component(q,"Y"),Component(q,"Z"),Component(q,"W"));
    }

    public Matrix4x4 Projection(float near,float far)
    {
        return (Matrix4x4)projection.Invoke(null,new object[]{eye,near,far,null,zero,0.0});
    }
}
