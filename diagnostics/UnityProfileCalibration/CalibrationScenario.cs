using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Ugevr;
using UnityEngine;

// Shared by the real Unity player and the offline managed camera surface.
internal sealed class CalibrationScenario : IDisposable
{
    readonly InjectorSession session;
    readonly PoseCommands pose = new PoseCommands();
    readonly CameraLifetime cameras = new CameraLifetime(new RenderActivity());
    readonly Func<Camera> create;
    readonly Action<Camera> destroy;
    readonly string directory, receipt, unityVersion;
    readonly string runId;
    readonly DateTime deadline = DateTime.UtcNow.AddSeconds(90);
    readonly RigidPose initial = Sample(null);
    Camera ownedCamera;
    int cameraCount;
    double units = 1;
    bool tilt, enabled = true, cameraWaitRecorded;
    ulong pairs;

    internal CalibrationScenario(Func<Camera> create, Action<Camera> destroy, string unityVersion)
    {
        this.create = create;
        this.destroy = destroy;
        this.unityVersion = unityVersion;
        directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
        if (String.IsNullOrEmpty(directory)) throw new InvalidOperationException("Launch the fixture through the controller.");
        receipt = Path.Combine(directory, "calibration-views.tsv");
        runId = new Guid(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")).ToString("D");
        using (var process = Process.GetCurrentProcess())
            session = new InjectorSession(runId, directory, process.Id);
        session.EnableCalibrationReporting();
        if (!session.ApplyStartupTracking(ref units, ref tilt))
            throw new InvalidOperationException("Expected an explicit launch profile.");
        session.ApplyStartupPoseWait(0);
        session.ApplyStartupSpectator();
        session.EyeTarget = new EyeTargetSize(1200, 1000, Environment.GetEnvironmentVariable("UGEVR_RENDER_SCALE"), 4096);
        pose.Origin.Offset = session.AppliedCamera;
        pose.InitializeCalibration(session, initial);
    }

    static RigidPose Sample(string operation)
    {
        switch (operation)
        {
            case "height": return new RigidPose(new Position(8, 1.5, -9), Orientation.Yaw(.4));
            case "horizontal": return new RigidPose(new Position(-2, 1.8, 7), Orientation.Yaw(-.8));
            case "yaw": return new RigidPose(new Position(9, 8, 6), Orientation.Yaw(Math.PI / 3));
            case "horizon": return new RigidPose(new Position(6, 8, 9), new Orientation(.5, 0, 0, Math.Sqrt(.75)));
            default: return new RigidPose(new Position(1, 2, 3), Orientation.Identity);
        }
    }

    void SelectOwnedCamera()
    {
        ++cameraCount;
        ownedCamera.transform.position = cameraCount == 1 ? new Vector3(1, 2, 3) : new Vector3(11, -2, 5);
        ownedCamera.transform.rotation = new Quaternion(.70710678f, 0, 0, .70710678f);
        if (cameras.Select(ownedCamera) == 0)
            throw new InvalidOperationException("Fixture camera selection failed: " + CameraAdmission());
    }

    string CameraAdmission()
    {
        if (ownedCamera == null) return "camera unavailable";
        var owner = ownedCamera.gameObject;
        return "enabled=" + ownedCamera.enabled + " active=" + owner.activeInHierarchy +
            " sceneValid=" + owner.scene.IsValid() + " sceneLoaded=" + owner.scene.isLoaded;
    }

    void ReleaseCamera()
    {
        if (ownedCamera != null) destroy(ownedCamera);
        ownedCamera = null;
    }

    bool Marker(string name) { return File.Exists(Path.Combine(directory, name)); }

    bool TakeMarker(string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    internal bool Tick()
    {
        if (Marker("fixture-exit")) return false;
        var now = DateTime.UtcNow;
        if (now >= deadline) throw new TimeoutException("Calibration fixture deadline expired.");
        if (cameraCount == 0)
        {
            if (ownedCamera == null) ownedCamera = create();
            // Unity can allocate the camera component before its scene is available.
            // Hold the first pair and all readiness until normal selection accepts it.
            if (!CameraLifetime.DesktopCandidate(ownedCamera))
            {
                if (!cameraWaitRecorded)
                {
                    File.WriteAllText(Path.Combine(directory, "first-camera-wait.txt"), CameraAdmission());
                    cameraWaitRecorded = true;
                }
                return true;
            }
            SelectOwnedCamera();
            RecordPair("startup");
            Publish(now);
            return true;
        }
        var command = session.Poll(now);
        if (command != null)
        {
            enabled = command.Enabled;
            if (!command.NeedsPose || Marker("wrong-calibration-ack")) session.Acknowledge(command);
            else if (pose.ApplySession(session, command, enabled, Sample(command.Recenter), ref units, ref tilt) &&
                command.Camera != null) RecordPair("preset");
        }
        if (TakeMarker("replace-camera"))
        {
            ReleaseCamera();
            ownedCamera = create();
            SelectOwnedCamera();
            pose.InitializeCalibration(session, initial);
            RecordPair("replacement");
        }
        if (TakeMarker("destroy-camera"))
        {
            RecordPair("before-loss");
            ReleaseCamera();
        }
        if (TakeMarker("clear-camera")) cameras.Clear();
        Publish(now);
        return true;
    }

    void Publish(DateTime now)
    {
        long selection = enabled ? cameras.CurrentSelection : 0;
        session.Publish(now, unityVersion, true, true, selection != 0, pairs, true,
            calibrationCameraSelection: selection);
    }

    static string Number(double value) { return value.ToString("R", CultureInfo.InvariantCulture); }
    static string Vector(Position position) { return Number(position.X) + "," + Number(position.Y) + "," + Number(position.Z); }
    static string Rotation(Orientation q) { return Number(q.X) + "," + Number(q.Y) + "," + Number(q.Z) + "," + Number(q.W); }

    void RecordPair(string phase)
    {
        var camera = cameras.Current;
        if (camera == null || !enabled) throw new InvalidOperationException("A pose pair requires a selected camera.");
        var p = camera.transform.position;
        var q = camera.transform.rotation;
        var anchor = new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
        RigidPose Eye(double x) => TrackingMath.ComposeEye(anchor, initial, new RigidPose(new Position(x, 0, 0),
            Orientation.Identity), pose.Origin, units, tilt);
        var left = Eye(-.03);
        var right = Eye(.03);
        ++pairs;
        File.AppendAllText(receipt, String.Join("\t", new[]
        {
            phase, Number(pairs), Number(session.AcknowledgedRevision), Number(cameras.CurrentSelection),
            pose.Origin.Offset.ToString(), Number(units), tilt ? "true" : "false", session.EyeTarget.Scale,
            Number(session.EyeTarget.Width), Number(session.EyeTarget.Height),
            Vector(left.Position), Vector(right.Position), Rotation(left.Rotation), Rotation(right.Rotation)
        }) + "\n");
    }

    public void Dispose()
    {
        cameras.Dispose();
        ReleaseCamera();
    }

    internal void Complete()
    {
        Dispose();
        if (cameraCount == 0) throw new InvalidOperationException("Fixture quit before camera admission.");
        using (var process = Process.GetCurrentProcess())
        using (var stream = new FileStream(Path.Combine(directory, "fixture-completion.yaml"), FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(FormattableString.Invariant(
                $"schema_version: '1'\nrun_id: '{runId}'\nprocess_id: '{process.Id}'\nprocess_start_utc_ticks: '{process.StartTime.ToUniversalTime().Ticks}'\nresult: 'clean'\n"));
        }
    }
}
