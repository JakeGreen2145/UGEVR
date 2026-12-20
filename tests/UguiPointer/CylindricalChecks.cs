using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

static class CylindricalChecks
{
    const double HalfArc = Math.PI/4;

    static RigidPose Ray(double angle,double y=0) =>
        new RigidPose(new Position(0,y,-2),Orientation.Yaw(angle));

    static void Check(bool pass)
    {
        if (!pass) throw new Exception("Cylindrical hit invariant failed.");
    }

    public static void Run()
    {
        var center=new RigidPose(new Position(0,0,0),Orientation.Identity);
        var map=new CylindricalPanelHitMap(center,2,2*HalfArc,2);
        void At(RigidPose ray,double x,double y,CylindricalPanelHitMap surface=null)
        {
            Check((surface ?? map).TryMap(ray,80,60,640,480,out float px,out float py));
            Check(Math.Abs(px-x)<.0001 && Math.Abs(py-y)<.0001);
        }
        At(Ray(0),400,300);
        double pitch=Math.Atan(.25);
        At(new RigidPose(new Position(0,0,-2),new Orientation(-Math.Sin(pitch/2),0,0,Math.Cos(pitch/2))),400,420);
        At(Ray(-HalfArc*.5,-.5),240,180);
        At(Ray(HalfArc*.5,.5),560,420);
        At(Ray(-HalfArc+1e-6,-1),80+320e-6/HalfArc,60);
        At(Ray(HalfArc-1e-6,1-1e-6),720-320e-6/HalfArc,540-240e-6);

        // A parallel off-axis ray intersects the arc at 30 degrees when x=1,
        // independent of how far it travels from its starting z coordinate.
        var offAxis = new RigidPose(new Position(1,.25,-1.5),Orientation.Identity);
        At(offAxis,400+320*(Math.PI/6)/HalfArc,360);
        double exactEdge=Math.Atan2(.5,Math.Sqrt(.75));
        var edgeMap=new CylindricalPanelHitMap(center,2,2*exactEdge,2);
        At(new RigidPose(new Position(-1,0,-2),Orientation.Identity),80,300,edgeMap);
        Check(!edgeMap.TryMap(new RigidPose(new Position(1,0,-2),Orientation.Identity),
            80,60,640,480,out _,out _));
        var rotation=Orientation.Yaw(.6);
        var translation=new Position(3,2,-4);
        var posedCenter=new RigidPose(translation,rotation);
        var posedRay=new RigidPose(translation+rotation.Rotate(offAxis.Position),rotation*offAxis.Rotation);
        At(posedRay,400+320*(Math.PI/6)/HalfArc,360,new CylindricalPanelHitMap(posedCenter,2,2*HalfArc,2));

        var vertical=new Orientation(Math.Sqrt(.5),0,0,Math.Sqrt(.5));
        foreach (var ray in new[]{Ray(HalfArc+.01),Ray(-HalfArc-.01),Ray(0,1),Ray(0,-1.01),Ray(Math.PI),
            new RigidPose(new Position(0,0,-2),vertical),new RigidPose(new Position(0,0,1),Orientation.Yaw(Math.PI)),
            new RigidPose(new Position(0,0,0),Orientation.Identity),
            new RigidPose(new Position(double.NaN,0,0),Orientation.Identity),default})
            Check(!map.TryMap(ray,80,60,640,480,out _,out _));
        Check(!map.TryMap(Ray(0),80,60,0,480,out _,out _));

        var events=EventSystem.current=new EventSystem();
        var caster=new GraphicRaycaster();
        var a=new GameObject("A",caster.Root.transform.gameObject){Handles=true};
        var b=new GameObject("B",caster.Root.transform.gameObject){Handles=true};
        var owner=new object();
        var trace=new List<string>();
        using var pointer=new SyntheticUguiPointer(events,caster);
        bool expectZeroDelta=false;
        ExecuteEvents.Record=(target,data,kind) => {
            if (kind=="enter" && expectZeroDelta) Check(data.delta==Vector2.zero);
            if (kind=="down" || kind=="drag")
            {
                Check(data.pressPosition==new Vector2(240,180) && data.pointerPressRaycast.module==caster);
                Check(data.position==new Vector2(kind=="down"?240:560,180));
            }
            trace.Add(target.Name+kind);
        };
        void Sample(bool pressed,bool moved=false,bool missing=false)
        {
            caster.Leaf=moved?b:a;
            pointer.SampleCurved(caster,owner,map,Ray(missing?Math.PI:moved?HalfArc*.5:-HalfArc*.5,-.5),
                true,true,pressed,default);
        }
        void Trace(string expected)
        {
            var actual=string.Join(" ",trace);
            if (actual!=expected) throw new Exception(actual+" != "+expected);
            trace.Clear();
        }
        Sample(false); Sample(true); Sample(true,true);
        Trace("Aenter Adown Ainit Aexit Benter Abegin Adrag");
        Sample(false,true,true);
        Trace("Aup Aend Bexit");
        expectZeroDelta=true;
        Sample(true);
        expectZeroDelta=false;
        Sample(false);
        Trace("Aenter");
        Sample(true); Sample(false);
        Trace("Adown Ainit Aup Aclick");

        Sample(true); Sample(true,true);
        Trace("Adown Ainit Aexit Benter Abegin Adrag");
        var flat=new PanelHitMap(new[]{new Position(0,0,1),new Position(0,400,1),
            new Position(400,400,1),new Position(400,0,1)},400,400);
        pointer.Sample(caster,owner,flat,new Vector2(300,100),true,true,false,default);
        Trace("Aup Aend Bexit");
        using var ordered=new SyntheticUguiPointer(events,caster,allowDrop:false,orderedInput:true);
        caster.Leaf=a;
        var orderedRay=Ray(-HalfArc*.5,-.5);
        ordered.SampleCurvedOrdered(1,caster,owner,map,orderedRay,true,true,false,default);
        ordered.SampleCurvedOrdered(2,caster,owner,map,orderedRay,true,true,true,default);
        ordered.SampleCurvedOrdered(1,caster,owner,map,orderedRay,false,false,false,default);
        ordered.SampleCurvedOrdered(3,caster,owner,map,orderedRay,true,true,false,default);
        ordered.Dispose();
        Trace("Aenter Adown Ainit Aup Aclick Aexit");
        Console.WriteLine("PASS cylindrical ray center, arc and height edges, pose, misses, event-camera coordinates, ordered samples and capture recovery");
    }
}
