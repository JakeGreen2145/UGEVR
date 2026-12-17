using System;
using UnityEngine;
using Ugevr;

static class RootEyeChecks
{
    public static void Run(Action<bool,string> check)
    {
        var scope = new RootEyeCamera("ActualCamera/henry");
        var parent = new Transform {name="henry",childCount=3};
        var shift = new Vector3(855.4876f,169.0653f,1202.25525f);
        var target = new Vector3(16.41073666f,502,-5.59884489f);
        var measured = (target-shift)+shift;
        var t = new Transform {parent=parent, localScale=new Vector3(1,1,1),
            localPosition=measured, localRotation=new Quaternion(0,0,0,1)};
        t.SetSiblingIndex(1);
        check(scope.Begin(t,target,t.rotation,1.25)==null && t.parent==parent, "Skip unmatched eye camera");
        t.name="ActualCamera";
        check(Math.Abs(measured.z-target.z)>2e-5,"Recorded parent shift loses precision");
        try
        {
            using(scope.Begin(t,target,t.rotation,1.25))
            {
                check(t.parent==null && t.position.Equals(target), "Root eye reaches exact float target");
                throw new ApplicationException();
            }
        }
        catch(ApplicationException) {}
        check(t.parent==parent && t.GetSiblingIndex()==1 && parent.childCount==3 &&
              t.position.Equals(measured), "Restore parent, order and eye after exception");
        var saved = new Quaternion(-7.355589e-8f, .04362556f, 1.7550321e-6f, .999047935f);
        var normalized = new Quaternion(-7.3555896e-8f, .043625563f, 1.7550323e-6f, .999047995f);
        t.localRotation = saved;
        t.LocalRotationSetter = q => t.parent==null ? normalized : q;
        check(!saved.Equals(normalized), "Distinguish adjacent rotation values");
        using (scope.Begin(t,target,saved,1.25)) {}
        check(t.localRotation.Equals(saved), "World setter recovers the exact owned local quaternion");
        t.LocalRotationSetter = null;
        bool refused=false;
        try { using(scope.Begin(t,target,t.rotation,1.25)) t.position=new Vector3(1,2,3); }
        catch(InvalidOperationException) { refused=true; }
        check(refused && t.parent==parent && t.position.Equals(new Vector3(1,2,3)), "Keep foreign pose");
        t.position=measured;
        var other=new Transform();
        refused=false;
        try { using(scope.Begin(t,target,t.rotation,1.25)) t.SetParent(other,true); }
        catch(InvalidOperationException) { refused=true; }
        check(refused && t.parent==other, "Keep foreign parent");
    }
}
