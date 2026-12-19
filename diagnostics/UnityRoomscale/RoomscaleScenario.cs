using System;
using System.IO;
using UnityEngine;
using Ugevr;
using Ugevr.Roomscale;

public sealed class RoomscaleScenario : MonoBehaviour
{
    [Serializable]
    sealed class Receipt
    {
        public string step, status;
        public Vector3 before, after, requested, accepted, view, interaction, other;
    }

    CharacterController local, other;
    CharacterControllerRoomscale roomscale;
    TrackingOrigin origin = new TrackingOrigin();
    Orientation yaw = Orientation.Identity;
    Position lastViewSample;
    string output;
    ulong phase;

    void Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-ugevr-roomscale-receipt");
        if (index < 0) return;
        try
        {
            output = args[index + 1];
            using (File.Open(output, FileMode.CreateNew)) { }
            Run();
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
        finally { roomscale?.Dispose(); }
    }

    void Run()
    {
        var platform = new GameObject("Platform frame");
        local = Body("Local", new Vector3(0, 1, 0));
        local.transform.SetParent(platform.transform, true);
        other = Body("Other player", new Vector3(12, 1, 0));
        var door = new GameObject("Door");
        door.transform.position = new Vector3(1.6f, 1, 0);
        door.AddComponent<BoxCollider>().size = new Vector3(.2f, 10, 20);
        Physics.SyncTransforms();

        origin.RecenterPosition(new Position(0, 1.6, 0));
        Record("opt-out", 0, new Position(.5, 1.9, 0));
        roomscale = new CharacterControllerRoomscale(local);
        try
        {
            using (new CharacterControllerRoomscale(local)) { }
            throw new Exception("Duplicate owner acquired");
        }
        catch (InvalidOperationException) { }

        Record("baseline", ++phase, new Position(0, 1.6, 0));
        Record("free", ++phase, new Position(.5, 1.9, 0));
        Record("duplicate", phase, new Position(2.5, 1.9, 0));
        Record("partial", ++phase, new Position(2.5, 1.9, 0));
        Record("blocked", ++phase, new Position(3, 1.9, 0));
        door.SetActive(false);
        Physics.SyncTransforms();
        Record("door-open", ++phase, new Position(3, 1.9, 0));
        Record("reverse", ++phase, new Position(2.75, 1.9, 0));
        local.Move(new Vector3(0, -.25f, 0));
        Record("gravity", ++phase, new Position(2.75, 1.9, 0));
        platform.transform.position += Vector3.forward * 2;
        Physics.SyncTransforms();
        Record("platform", ++phase, new Position(2.75, 1.9, 0));
        Record("lost", ++phase, null);
        Record("reacquire", ++phase, new Position(8, 1.9, 0));
        Record("reacquired-step", ++phase, new Position(8.25, 1.9, 0));
        yaw = Orientation.Yaw(Math.PI / 2);
        Record("turn", ++phase, new Position(9, 1.9, 0), Transition.Rebase);
        Record("turned-step", ++phase, new Position(9.25, 1.9, 0));
        local.transform.position = new Vector3(-4, 2, 3);
        Physics.SyncTransforms();
        Record("teleport", ++phase, new Position(10, 1.9, 0), Transition.Rebase);
        origin.Recenter("horizontal", new RigidPose(new Position(11, 1.9, 0), Orientation.Identity));
        Record("recenter", ++phase, new Position(11, 1.9, 0), Transition.Recenter);
        Record("recentered-step", ++phase, new Position(11.25, 1.9, 0));
        roomscale.Dispose();
        local.gameObject.SetActive(false);
        local = Body("Respawned local", new Vector3(0, 1, 0));
        roomscale = new CharacterControllerRoomscale(local);
        origin.Recenter("horizontal", new RigidPose(new Position(12, 1.9, 0), Orientation.Identity));
        Record("respawn", 0, new Position(12, 1.9, 0));
        Record("respawned-step", 1, new Position(12.25, 1.9, 0));
    }

    static CharacterController Body(string name, Vector3 position)
    {
        var body = new GameObject(name);
        body.transform.position = position;
        var controller = body.AddComponent<CharacterController>();
        controller.height = 2;
        controller.radius = .25f;
        controller.skinWidth = .02f;
        controller.stepOffset = 0;
        controller.minMoveDistance = 0;
        return controller;
    }

    void Record(string step, ulong token, Position? sample, Transition transition = Transition.None)
    {
        Vector3 before = local.transform.position;
        PhaseResult result = roomscale == null ? default(PhaseResult)
            : roomscale.Step(token, sample, yaw, 1, transition);
        Vector3 after = local.transform.position;
        var anchor = new RigidPose(new Position(after.x, after.y, after.z), yaw);
        if (sample.HasValue) lastViewSample = sample.Value;
        Position view = TrackingMath.ComposeEye(anchor,
            new RigidPose(lastViewSample, Orientation.Identity),
            new RigidPose(default(Position), Orientation.Identity), origin, 1, false).Position
            + result.ViewCorrection;
        File.AppendAllText(output, JsonUtility.ToJson(new Receipt
        {
            step = step, status = roomscale == null ? "OptOut" : result.Status.ToString(),
            before = before, after = after, requested = Vector(result.Requested),
            accepted = Vector(result.Accepted), view = Vector(view),
            interaction = local.transform.TransformPoint(Vector3.up * .75f),
            other = other.transform.position
        }) + Environment.NewLine);
    }

    static Vector3 Vector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);
}
