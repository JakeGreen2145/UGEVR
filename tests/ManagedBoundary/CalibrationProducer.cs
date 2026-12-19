using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class CalibrationProducer
{
    static Camera CameraInScene(int handle)
    {
        var camera = new Camera { enabled = true };
        camera.gameObject.scene = new Scene { handle = handle, Valid = true, isLoaded = true };
        return camera;
    }

    static RigidPose Sample(string operation)
    {
        switch (operation)
        {
            case "height": return new RigidPose(new Position(8,1.5,-9),Orientation.Yaw(.4));
            case "horizontal": return new RigidPose(new Position(-2,1.8,7),Orientation.Yaw(-.8));
            case "yaw": return new RigidPose(new Position(9,8,6),Orientation.Yaw(Math.PI/3));
            case "horizon": return new RigidPose(new Position(6,8,9),
                Orientation.Yaw(.2)*new Orientation(.5,0,0,Math.Sqrt(.75)));
            default: return new RigidPose(new Position(1,2,3),Orientation.Identity);
        }
    }

    internal static void Run()
    {
        var directory=Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
        var session=new InjectorSession(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID"),
            directory,Process.GetCurrentProcess().Id);
        var pose=new PoseCommands();
        using var cameras=new CameraLifetime(new RenderActivity());
        var initial=Sample(null);
        session.EnableCalibrationReporting();
        session.EyeTarget=new EyeTargetSize(1200,1000,Environment.GetEnvironmentVariable("UGEVR_RENDER_SCALE"),4096);
        double units=1;
        bool tilt=false, enabled=true;
        session.ApplyStartupTracking(ref units,ref tilt);
        pose.InitializeCalibration(session,initial);
        cameras.Select(CameraInScene(1));
        var replacement=Path.Combine(directory,"replace-camera");
        var destroy=Path.Combine(directory,"destroy-camera");
        var clear=Path.Combine(directory,"clear-camera");
        var wrongAck=Path.Combine(directory,"wrong-calibration-ack");
        var limit=DateTime.UtcNow.AddSeconds(45);
        while(DateTime.UtcNow<limit && !File.Exists(Path.Combine(directory,"fixture-exit")))
        {
            var now=DateTime.UtcNow;
            var command=session.Poll(now);
            if (command!=null)
            {
                enabled=command.Enabled;
                if(!command.NeedsPose || File.Exists(wrongAck)) session.Acknowledge(command);
                else pose.ApplySession(session,command,enabled,Sample(command.Recenter),ref units,ref tilt);
            }
            if(File.Exists(replacement))
            {
                File.Delete(replacement);
                var eye=new RigidPose(new Position(.03,0,0),Orientation.Identity);
                var before=TrackingMath.ComposeEye(initial,initial,eye,pose.Origin,units,tilt);
                cameras.Clear();
                cameras.Select(CameraInScene(2));
                var movedAnchor=new RigidPose(new Position(11,-2,5),Orientation.Identity);
                pose.InitializeCalibration(session,movedAnchor);
                var after=TrackingMath.ComposeEye(movedAnchor,initial,eye,pose.Origin,units,tilt);
                var delta=after.Position-before.Position;
                if (Math.Abs(delta.X-10)>1e-8 || Math.Abs(delta.Y+4)>1e-8 || Math.Abs(delta.Z-2)>1e-8 ||
                    !before.Rotation.Equals(after.Rotation))
                    throw new InvalidOperationException("Replacement anchor displaced the tracking calibration.");
            }
            if(File.Exists(destroy))
            {
                File.Delete(destroy);
                UnityEngine.Object.Destroy(cameras.Current);
            }
            if(File.Exists(clear))
            {
                File.Delete(clear);
                cameras.Clear();
            }
            session.Publish(now,"offline-calibration",true,true,enabled,8,true,
                calibrationCameraSelection:enabled?cameras.CurrentSelection:0);
            Thread.Sleep(50);
        }
    }
}
