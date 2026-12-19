using System;
using System.IO;
using Ugevr;
using Ugevr.Roomscale;
using Ugevr.Turning;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class TurningScenario : MonoBehaviour
{
    [Serializable]
    sealed class Receipt
    {
        public string step, status, contactBefore, contactAfter, invalidated, roomscale, unity, graphics;
        public Vector3 before, after, headBefore, headAfter, forwardBefore, forwardAfter;
        public Vector3 remoteBefore, remoteAfter, remoteForwardBefore, remoteForwardAfter;
        public Vector3 viewBefore, viewAfter, anchorBefore, anchorAfter;
        public int gameYawWrites, yawWrites, pivotWrites, anchorWrites, rebases;
        public bool batch;
    }

    sealed class Motor : ITurnMotor, IDisposable
    {
        public readonly CharacterController Body;
        public readonly Transform Head = new GameObject("Composed HMD").transform;
        public readonly HeadContact Contact;
        readonly CharacterControllerRoomscale roomscale;
        Vector3 anchorCorrection, roomscaleCorrection;
        public int YawWrites, PivotWrites, AnchorWrites, Rebases;
        public string Invalidated, Roomscale;
        public float YawFraction = 1;
        public bool InvalidHead;
        public float TrackedX = 1;
        public Vector3 AnchorCorrection => anchorCorrection;
        public Vector3 RoomscaleCorrection => roomscaleCorrection;

        public Motor(CharacterController body)
        {
            Body = body;
            roomscale = new CharacterControllerRoomscale(body);
            Contact = new HeadContact(roomscale, 1 << 8, .10f, .20f);
        }

        public Position BodyPosition => ToPosition(Body.transform.position);
        public double BodyYawRadians => Math.Atan2(Body.transform.forward.x, Body.transform.forward.z);
        public Position ComposedHeadPosition => InvalidHead ? new Position(double.NaN, 0, 0) : ToPosition(ComposeHead());

        public Vector3 ComposeHead()
        {
            Head.position = Body.transform.TransformPoint(new Vector3(TrackedX, 1.6f, 0))
                + anchorCorrection + roomscaleCorrection;
            return Head.position;
        }

        public void ApplyYaw(double radians)
        {
            YawWrites++;
            Body.transform.Rotate(0, (float)(radians * Mathf.Rad2Deg) * YawFraction, 0, Space.World);
            Physics.SyncTransforms();
        }

        public void SweepPivot(Position displacement)
        {
            PivotWrites++;
            Body.Move(ToVector(displacement));
        }

        public void TranslateTrackingAnchor(Position displacement)
        {
            AnchorWrites++;
            anchorCorrection += ToVector(displacement);
        }

        public void RebaseRoomscaleAndInvalidateContact(ulong tick)
        {
            Rebases++;
            UpdateRoomscale(tick, Transition.Rebase);
            Contact.Invalidate();
            Invalidated = Contact.Read(tick, Body.gameObject.scene).Status.ToString();
        }

        public void UpdateRoomscale(ulong tick, Transition transition)
        {
            var result = roomscale.Step(tick, new Position(TrackedX, 1.6, 0),
                Orientation.Yaw(BodyYawRadians), 1, transition);
            Roomscale = result.Status.ToString();
            roomscaleCorrection = ToVector(result.ViewCorrection);
        }

        public void Dispose()
        {
            roomscale.Dispose();
            Body.gameObject.SetActive(false);
        }
    }

    CharacterController remote;
    StreamWriter output;
    int gameYawWrites;

    void Start()
    {
        try
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-ugevr-turning-receipt");
            if (index < 0 || index + 1 >= args.Length || !Application.isBatchMode
                || Application.unityVersion != "2019.4.31f1" || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                throw new InvalidOperationException("Expected the pinned headless turning invocation.");
            using (var file = new FileStream(args[index + 1], FileMode.CreateNew))
            using (output = new StreamWriter(file))
                Run();
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
    }

    void Run()
    {
        remote = Body("Remote actor", Vector3.right * 12);
        using (var motor = new Motor(Body("Clear local actor", Vector3.zero)))
        {
            var binding = new TurnBinding(motor.Body, new object(), 1);
            var turning = new LocalTurning();
            Record("game-default", motor, turning, binding, 1, 1, selected: false);
            // The default game route deliberately integrates one 90-degree turn.
            // Start controlled pivot observations from an independent origin.
        }

        using (var motor = new Motor(Body("Smooth local actor", Vector3.zero)))
        {
            var binding = new TurnBinding(motor.Body, new object(), 1);
            var turning = new LocalTurning();
            motor.TrackedX = .75f;
            Record("smooth-neutral", motor, turning, binding, 1, 0, roomscale: true);
            Record("roomscale-seed", motor, turning, binding, 2, 0, roomscale: true, trackedX: 1);
            Record("clear", motor, turning, binding, 3, 1);
            Record("duplicate", motor, turning, binding, 3, 0);
            Record("stale", motor, turning, binding, 4, 1, sampleTick: 3);
            Record("held-after-stale", motor, turning, binding, 5, 1);
            Record("remote", motor, turning, new TurnBinding(remote, new object(), 1), 6, 1, local: false);
            motor.InvalidHead = true;
            Record("invalid-neutral", motor, turning, binding, 7, 0);
            Record("invalid-head", motor, turning, binding, 8, 1);
            motor.InvalidHead = false;
            Record("held-after-invalid", motor, turning, binding, 9, 1);
        }

        var wall = Box("Pivot collision wall", new Vector3(0, 0, .7f), new Vector3(20, 10, .2f), 0);
        var marker = Box("Head contact marker", new Vector3(1, 1.6f, 0), Vector3.one * .08f, 8);
        using (var motor = new Motor(Body("Snap local actor", Vector3.zero)))
        {
            motor.YawFraction = .5f;
            var binding = new TurnBinding(motor.Body, new object(), 1);
            var snap = new LocalTurning(TurnMode.Snap, snapRadians: Math.PI);
            Record("snap-neutral", motor, snap, binding, 1, 0, roomscale: true);
            Record("blocked", motor, snap, binding, 2, 1);
            wall.SetActive(false);
            marker.SetActive(false);
            Physics.SyncTransforms();
            Record("wall-open-held", motor, snap, binding, 3, 1, roomscale: true);
            Record("tracking-loss", motor, snap, binding, 4, 0, tracked: false);
            Record("held-after-loss", motor, snap, binding, 5, -1);
            var rebound = new TurnBinding(motor.Body, new object(), 2);
            Record("old-source", motor, snap, rebound, 6, 0, sampleBinding: binding);
            Record("held-after-rebind", motor, snap, rebound, 7, -1);
            Record("fresh-neutral", motor, snap, rebound, 8, 0);
            Record("reverse", motor, snap, rebound, 9, -1);
        }
    }

    void Record(string step, Motor motor, LocalTurning turning, TurnBinding binding, ulong tick, double axis,
        bool selected = true, bool local = true, bool tracked = true, bool roomscale = false,
        ulong? sampleTick = null, TurnBinding? sampleBinding = null, float? trackedX = null)
    {
        Physics.SyncTransforms();
        motor.Invalidated = "";
        motor.Roomscale = "";
        var body = motor.Body.transform;
        var scene = body.gameObject.scene;
        var row = new Receipt
        {
            step = step, before = body.position, forwardBefore = body.forward,
            headBefore = motor.ComposeHead(), remoteBefore = remote.transform.position,
            remoteForwardBefore = remote.transform.forward, unity = Application.unityVersion,
            graphics = SystemInfo.graphicsDeviceType.ToString(), batch = Application.isBatchMode,
            viewBefore = motor.RoomscaleCorrection, anchorBefore = motor.AnchorCorrection
        };
        row.contactBefore = motor.Contact.Sample(tick, scene, row.headBefore).Status.ToString();
        if (trackedX.HasValue) motor.TrackedX = trackedX.Value;
        if (local && !LocalTurning.OwnsTurn(selected, local, binding))
        {
            gameYawWrites++;
            body.Rotate(0, (float)axis * 90, 0);
        }
        var result = turning.Step(tick, 1, selected, local, binding,
            new TurnSample(sampleBinding ?? binding, sampleTick ?? tick, axis), tracked, motor);
        if (roomscale) motor.UpdateRoomscale(tick, Transition.None);
        row.status = result.Status.ToString();
        row.after = body.position;
        row.forwardAfter = body.forward;
        row.headAfter = motor.ComposeHead();
        row.viewAfter = motor.RoomscaleCorrection;
        row.anchorAfter = motor.AnchorCorrection;
        row.remoteAfter = remote.transform.position;
        row.remoteForwardAfter = remote.transform.forward;
        row.contactAfter = motor.Contact.Sample(tick, scene, row.headAfter).Status.ToString();
        row.invalidated = motor.Invalidated;
        row.roomscale = motor.Roomscale;
        row.gameYawWrites = gameYawWrites;
        row.yawWrites = motor.YawWrites;
        row.pivotWrites = motor.PivotWrites;
        row.anchorWrites = motor.AnchorWrites;
        row.rebases = motor.Rebases;
        output.WriteLine(JsonUtility.ToJson(row));
    }

    static CharacterController Body(string name, Vector3 position)
    {
        var actor = new GameObject(name);
        actor.transform.position = position;
        var motor = actor.AddComponent<CharacterController>();
        motor.height = 1;
        motor.radius = .25f;
        motor.skinWidth = .01f;
        motor.stepOffset = 0;
        motor.minMoveDistance = 0;
        return motor;
    }

    static GameObject Box(string name, Vector3 position, Vector3 size, int layer)
    {
        var box = new GameObject(name);
        box.transform.position = position;
        box.layer = layer;
        box.AddComponent<BoxCollider>().size = size;
        return box;
    }

    static Position ToPosition(Vector3 p) => new Position(p.x, p.y, p.z);
    static Vector3 ToVector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);
}
