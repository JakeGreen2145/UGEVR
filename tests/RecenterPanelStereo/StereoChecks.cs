using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    public static void Main() => new Injector().CheckPanel();

    readonly CVRSystem system = new(), compositor = new();
    readonly PoseCommands poseCommands = new();
    readonly RenderTexture[] eyes = { new(), new() };
    readonly object universal = null, highDefinition = null;
    ulong generation = 4, frameId;
    double now;
    bool eligible = true;
    bool ShortcutEligible() => eligible;
    double InputClock() => now;
    static class Logger
    {
        public static void LogWarning(string message) {}
        public static void LogInfo(string message) {}
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public void CheckPanel()
    {
        var prior = RenderTexture.active = new RenderTexture();
        var optics = new StereoOptics(system);
        var opening = new RigidPose(new Position(3,1,5), Orientation.Yaw(Math.PI/2));
        var head = opening;
        var sample = new ControlledPanelPointer { Exclusive=true, Source=3, OriginEpoch=2, Aim=opening };
        ReadControlledPanelPointer read = (g,f,h) => {
            sample.Generation=g;
            sample.Frame=f;
            return sample;
        };
        void Step(ETrackingResult tracking=ETrackingResult.Running_OK)
        {
            ++frameId;
            now += .01;
            GL.vertices.Clear();
            SamplePanel(head,tracking);
            DrawPanel(optics,head);
            CheckRestored();
        }
        void CheckRestored()
        {
            Check(RenderTexture.active==prior && !GL.sRGBWrite && GL.invertCulling &&
                !GL.drawing && GL.stack==0 && !RenderTexture.scratch,"render state leaked");
        }
        void Open()
        {
            head=opening;
            sample.Down=true;
            Check(OpenControlledPanel(read) && !OpenControlledPanel(read),"exclusive registration");
            Step();
            Check(GL.vertices.Count==8,"open stereo");
            sample.Down=false;
            Step();
        }
        void Closed()
        {
            Check(panelReader==null && !panel.Visible && !poseCommands.HasShortcut &&
                Material.last.destroyed && Material.last.mainTexture.destroyed,"close and dispose");
        }
        Check(!OpenControlledPanel(read),"default off");
        panelThread=Thread.CurrentThread;
        Check(!Task.Run(()=>OpenControlledPanel(read)).Result,"foreign thread");
        ViewmodelPass.BuiltIn=false;
        Check(!OpenControlledPanel(read),"SRP");
        ViewmodelPass.BuiltIn=true;
        Shader.stripped=true;
        Check(!OpenControlledPanel(read),"stripped shader");
        Shader.stripped=false;
        Check(!OpenControlledPanel(read+read),"multicast");
        Open();
        head.Position.Z-=.08; // 8 cm to the right in the opening head's frame
        sample.Down=true;
        Step();
        Check(Material.last.mainTexture.visible[159*600+35]==new Color32(255,203,93,255),"pressed texture");
        for(int i=0;i<8;i++)
        {
            var p=GL.vertices[i];
            int sign=i<4?-1:1;
            double u=i%4>=2?1:0, v=i%4==1 || i%4==2?1:0;
            double x=.6*u-.3-.08-sign*.032, z=.99;
            double s=Math.Sin(sign*.1), c=Math.Cos(.1);
            Check(p.target==eyes[i/4] && p.u==u && p.v==v &&
                Math.Abs(p.x-(c*x-s*z))<1e-6 && Math.Abs(p.y-(.2*v-.1))<1e-6 &&
                Math.Abs(p.z+(s*x+c*z))<1e-6,"eye corner "+i);
            Check(Math.Abs(p.bounds.left/p.bounds.near-(-1+.2*sign))<1e-6 &&
                Math.Abs(p.bounds.top/p.bounds.near-1.1)<1e-6,"asymmetric projection");
        }
        head.Rotation=Orientation.Yaw(.6);
        sample.Down=false;
        Step();
        var origin=new TrackingOrigin();
        Check(GL.vertices.Count==0 && poseCommands.ApplyShortcut(now,true,origin,head,out bool keyboard) &&
            !keyboard && origin.Center.Z==head.Position.Z && Math.Abs(origin.Yaw.Y-Math.Sin(.3))<1e-6,"latest head");
        Closed();
        Open();
        sample.Aim.Position.Z-=.2;
        sample.Down=true; Step();
        sample.Down=false; Step(); Closed();
        sample.Aim=opening;
        foreach(var loss in new Action[] {
            ()=>sample.Exclusive=false, ()=>sample.Source++, ()=>sample.OriginEpoch++, ()=>generation++,
            ()=>frameId++, ()=>now+=.3, ()=>eligible=false, ()=>system.available=false,
            ()=>OnApplicationFocus(false), ()=>CloseControlledPanel(read)
        })
        {
            Open(); sample.Down=true; Step(); loss(); sample.Down=false; Step(); Closed();
            sample.Exclusive=eligible=system.available=true;
        }
        Open(); Step(ETrackingResult.Running_OutOfRange); Closed();
        Check(OpenControlledPanel((g,f,h)=>sample),"stale reader"); Step(); Closed();
        ReadControlledPanelPointer interrupt=null;
        interrupt=(g,f,h)=> {
            CloseControlledPanel(interrupt);
            Check(!OpenControlledPanel(read),"reentrant open");
            return sample;
        };
        Check(OpenControlledPanel(interrupt),"interrupted reader"); Step(); Closed();
        Open(); poseCommands.RequestShortcut(now,true,true); Step();
        Check(poseCommands.ApplyShortcut(now,true,origin,head,out keyboard) && keyboard,"keyboard priority");
        Closed();
        Check(OpenControlledPanel((g,f,h)=>throw new Exception()),"fault reader"); Step(); Closed();
        Open(); GL.failAt=5;
        try { Step(); throw new Exception("missed draw failure"); }
        catch(InvalidOperationException error) when(error.Message=="second eye") { ResetPanel(); }
        CheckRestored(); Closed();
        Console.WriteLine("PASS controlled panel stereo, pointer, applied recenter, dismissal, interruptions and draw failure");
    }
}
