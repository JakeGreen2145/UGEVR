using System;
using System.IO;
using UnityEngine;
using Ugevr;
using Ugevr.Gameplay;
using Ugevr.Roomscale;

public sealed class LocalGameplayScenario : MonoBehaviour
{
    sealed class Motor
    {
        public CharacterController Body { get; }
        public int Calls { get; private set; }
        public Vector3 Request { get; private set; }
        public Ray Shot { get; private set; }
        public string Hit { get; private set; }

        public Motor(string name, Vector3 position)
        {
            var body = new GameObject(name);
            body.transform.position = position;
            Body = body.AddComponent<CharacterController>();
            Body.minMoveDistance = 0;
        }

        // The actual authored recipient turns the delivered local stick into
        // a world request and fires the delivered gameplay ray before moving.
        public void Receive(GameplayIntent intent)
        {
            Calls++;
            Shot = new Ray(Vector(intent.RayOrigin), Vector(intent.RayDirection));
            Hit = Physics.Raycast(Shot, out RaycastHit hit, 8, 1 << 8, QueryTriggerInteraction.Ignore)
                ? hit.collider.name : "miss";
            Request = Body.transform.TransformDirection(new Vector3((float)intent.Right, 0, (float)intent.Forward)) * .25f;
            if (Request != Vector3.zero) Body.Move(Request);
        }
    }

    [Serializable]
    sealed class Receipt
    {
        public string step, effectiveAim, hit;
        public bool delivered;
        public int calls, otherCalls;
        public Vector3 request, rayOrigin, rayDirection, body, other, roomscale;
    }

    readonly object source = new object();
    ulong generation = 16;
    Motor local, other;
    string output;
    double tick;

    void Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-ugevr-local-gameplay-receipt");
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
    }

    void Run()
    {
        local = new Motor("Local", Vector3.up);
        other = new Motor("Remote", new Vector3(12, 1, 0));
        Target("east", new Vector3(4, 1.5f, 0));
        Target("west", new Vector3(-4, 1.5f, 0));
        Target("north", new Vector3(0, 1.5f, 4));
        Target("south", new Vector3(0, 1.5f, -4));
        Target("ceiling", new Vector3(0, 5.5f, 0));

        using (var roomscale = new CharacterControllerRoomscale(local.Body))
        {
            roomscale.Step(0, default(Position), Orientation.Identity, 1, Transition.None);
            using (var game = Bind(GameplayAim.Game, GameplayMovement.Game))
                Deliver("default-and-roomscale", game, local, Sample(), roomscale);
            Case("head-aim-left-move", GameplayAim.Head, GameplayMovement.LeftHand);
            Case("left-aim-head-move", GameplayAim.LeftHand, GameplayMovement.Head, 90);
            Case("right-aim-game-move", GameplayAim.RightHand, GameplayMovement.Game, 90);
            using (var vertical = Bind(GameplayAim.Head, GameplayMovement.Game))
            {
                var overhead = Sample();
                overhead.Head = new RigidPose(default(Position), new Orientation(-Math.Sqrt(.5), 0, 0, Math.Sqrt(.5)));
                Deliver("vertical-aim", vertical, local, overhead);
            }

            OwnedGameplayTick retired;
            using (var two = Bind(GameplayAim.TwoHandRightPrimary, GameplayMovement.LeftHand))
            {
                Deliver("two-hands", two, local, Sample());
                var missingSupport = Sample();
                missingSupport.LeftHand = null;
                Deliver("support-loss-neutral-move", two, local, missingSupport);
                var missingPrimary = Sample();
                missingPrimary.RightHand = null;
                Deliver("primary-loss-game-aim", two, local, missingPrimary);
                var coincident = Sample();
                coincident.LeftHand = Pose(default(Position), -90);
                Deliver("coincident-hands", two, local, coincident);
                var fresh = Sample();
                Deliver("fresh", two, local, fresh);
                Deliver("duplicate", two, local, fresh);
                var stale = Sample();
                stale.Tick -= 1;
                Deliver("stale", two, local, stale);
                var remote = Sample();
                Deliver("remote-recipient", two, other, remote);
                remote = Sample();
                remote.Recipient = other;
                Deliver("wrong-routed-recipient", two, local, remote);
                var foreign = Sample();
                foreign.PairedSource = new object();
                Deliver("foreign-source", two, local, foreign);
                var oldGeneration = Sample();
                oldGeneration.Generation--;
                Deliver("old-generation", two, local, oldGeneration);
                var menu = Sample();
                menu.IsLocalGameplay = false;
                Deliver("menu", two, local, menu);
                two.Dispose();
                retired = Sample();
                Deliver("revoked", two, local, retired);
                try
                {
                    using (new LocalGameplayInput(local, source, generation)) { }
                    throw new Exception("Retired recipient admission reopened.");
                }
                catch (InvalidOperationException) { }
            }
            using (var replacement = Bind(GameplayAim.Game, GameplayMovement.Game))
            {
                Deliver("old-after-rebind", replacement, local, retired);
                Deliver("fresh-generation", replacement, local, Sample());
            }
        }
    }

    OwnedGameplayTick Sample(double yaw = 0) => new OwnedGameplayTick
    {
        Recipient = local, PairedSource = source, Generation = generation, Tick = ++tick,
        IsLocalGameplay = true, BodyYaw = yaw, Forward = 1,
        GameMuzzle = Pose(new Position(0, 1.5, 0), 0),
        Head = Pose(default(Position), 90), LeftHand = Pose(new Position(0, 0, 1), -90),
        RightHand = Pose(default(Position), 180)
    };

    LocalGameplayInput Bind(GameplayAim aim, GameplayMovement movement) =>
        new LocalGameplayInput(local, source, ++generation, aim, movement);

    void Case(string step, GameplayAim aim, GameplayMovement move, double yaw = 0)
    {
        using (var binding = Bind(aim, move))
            Deliver(step, binding, local, Sample(yaw));
    }

    void Deliver(string step, LocalGameplayInput binding, Motor recipient, OwnedGameplayTick sample,
        CharacterControllerRoomscale roomscale = null)
    {
        local.Body.transform.SetPositionAndRotation(Vector3.up, Quaternion.Euler(0, (float)sample.BodyYaw, 0));
        Physics.SyncTransforms();
        int calls = local.Calls, otherCalls = other.Calls;
        bool delivered = binding.TryConsume(recipient, tick, sample, out GameplayIntent intent);
        if (delivered) recipient.Receive(intent);
        Vector3 body = local.Body.transform.position;
        Position room = roomscale == null ? default(Position) : roomscale.Step(1,
            new Position(.125, 0, 0), Orientation.Identity, 1, Transition.None).Accepted;
        File.AppendAllText(output, JsonUtility.ToJson(new Receipt
        {
            step = step, delivered = delivered, calls = local.Calls - calls, otherCalls = other.Calls - otherCalls,
            effectiveAim = delivered ? intent.EffectiveAim.ToString() : "none",
            hit = delivered ? recipient.Hit : "",
            request = delivered ? recipient.Request : Vector3.zero,
            rayOrigin = delivered ? recipient.Shot.origin : Vector3.zero,
            rayDirection = delivered ? recipient.Shot.direction : Vector3.zero,
            body = body, other = other.Body.transform.position, roomscale = Vector(room)
        }) + Environment.NewLine);
    }

    static void Target(string name, Vector3 center)
    {
        var target = new GameObject(name);
        target.layer = 8;
        target.transform.position = center;
        target.AddComponent<BoxCollider>();
    }

    static RigidPose Pose(Position p, double yaw) => new RigidPose(p, Orientation.Yaw(yaw * Math.PI / 180));
    static Vector3 Vector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);
}
