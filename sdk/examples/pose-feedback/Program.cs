using System;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using Hand = Ugevr.OpenXRLocalHands;

sealed class Program : IOpenXRLocalPlayer
{
    readonly OpenVrPoseHost poses = new OpenVrPoseHost(true);
    readonly OpenXRLocalDelivery route = new OpenXRLocalDelivery();
    OpenXRLocalDelivery.Binding binding;
    OpenXRLocalFeedback recorder;
    PoseFeedback grant;
    PoseFeedback.Frame saved;
    OpenXRLocalEvent previous;
    long now;
    int callbacks, staged;
    bool refuse, revokeAfterStage, playerReply, delayCommit, eligible = true;
    Hand hand;

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public bool AcceptOpenXR(OpenXRLocalEvent input)
    {
        if (input.Phase == OpenXRLocalPhase.Cancelled) return true;
        if (grant == null) return true;
        var forged = input;
        forged.Frame++;
        Check(!grant.Offer(this, forged) && !grant.Offer(this, previous) &&
              !grant.Offer(null, input), "stale, altered or wrong sender");
        previous = input;
        if (playerReply)
            Check(recorder.StageRumble(this, input, OpenXRLocalSource.OpenXR, 0, .25f, .25f)
                  == OpenXRLocalRumbleResult.Staged, "player command");
        if (grant.Offer(this, input)) {
            staged++;
            if (delayCommit) now = 100;
            Check(!grant.Offer(this, input) && !grant.TryConsume(), "one pending reply, no early read");
            if (revokeAfterStage) Check(grant.Revoke() == PoseStatus.Ok, "revoke before commit");
        }
        return !refuse;
    }

    void Input(ulong frame, ulong generation = 7, ulong epoch = 2, uint profile = 1)
    {
        route.Publish(new ActionPair { Generation = generation, Number = frame, Profile = profile,
            DisplayTime = 10000 + (long)frame }, epoch, new OwnedDualPadState());
    }

    void Head(ulong frame, PoseStatus expected = PoseStatus.Ok)
    {
        int code;
        var head = new RigidPose(new Position(-1, 1.75, 3), Orientation.Identity);
        Check(poses.Publish(7, frame, head, out code) == (int)expected && code == (int)expected, "pose status");
    }

    void Connect(Hand selected, Action<PoseFeedback.Frame> extension = null)
    {
        hand = selected;
        binding = route.Bind(this, () => eligible);
        recorder = binding.RecordAddressedFeedback(this, OpenXRLocalSource.OpenXR, 0, () => now);
        PoseFeedback ignored;
        Check(PoseFeedback.Connect(poses, recorder, this, Hand.Both, Read, out ignored)
              == PoseStatus.Invalid && ignored == null, "no ambiguous hand");
        Check(PoseFeedback.Connect(poses, recorder, this, hand, extension ?? Read, out grant)
              == PoseStatus.Ok, "authorize");
        Input(1);
        Head(1);
        Check(callbacks == 0 && recorder.Accepted == 0 && !recorder.ActuatorAvailable, "neutral admission");
        Input(2);
    }

    void Read(PoseFeedback.Frame frame)
    {
        saved = frame;
        ++callbacks;
        HeadPose pose;
        Check(frame.TryRead(out pose) == PoseStatus.Ok && pose.Frame == 2 && pose.Generation == 7 &&
              pose.Y == 1.75 && pose.Z == 3 && frame.Hand == hand, "tracking metres");
        var other = hand == Hand.Left ? Hand.Right : Hand.Left;
        Check(frame.Request(other, 1) == PoseStatus.Invalid && frame.Request(hand, float.NaN) == PoseStatus.Invalid &&
              frame.Request(hand, 1.1f) == PoseStatus.Invalid && frame.Request(hand, 0) == PoseStatus.Invalid,
              "hand and bounds");
        PoseStatus request = PoseStatus.Ok, revoke = PoseStatus.Ok;
        var worker = new Thread(() => { request = frame.Request(hand, 1); revoke = grant.Revoke(); });
        worker.Start();
        worker.Join();
        Check(request == PoseStatus.WrongThread && revoke == PoseStatus.WrongThread, "wrong thread");
        Check(frame.Request(hand, .625f) == PoseStatus.Ok && frame.Request(hand, 1) == PoseStatus.Busy, "single reply");
    }

    void Start(Hand selected = Hand.Left)
    {
        Connect(selected);
        Head(2);
        HeadPose stale;
        Check(callbacks == 1 && saved.Request(hand, 1) == PoseStatus.Expired &&
              saved.TryRead(out stale) == PoseStatus.Expired && stale.Generation == 0 &&
              !grant.TryConsume() && recorder.Accepted == 0, "callback expiry and deferred delivery");
    }

    void Pulse(Hand selected)
    {
        Start(selected);
        now = 99;
        Input(3);
        Check(staged == 1 && recorder.Accepted == 1 && grant.TryConsume() && !grant.TryConsume(), "commit once");
        var active = hand == Hand.Left ? grant.Left : grant.Right;
        var other = hand == Hand.Left ? grant.Right : grant.Left;
        Check(active.Intensity == .625f && active.Pulses == 1 && active.FrequencyHz == (hand == Hand.Left ? 80 : 160)
              && other.Intensity == 0 && other.Pulses == 0 && other.Stops == 0, "exact software hand");
        Input(4);
        Check(recorder.Accepted == 1 && !grant.TryConsume(), "no replay");
        now = 198;
        Check((hand == Hand.Left ? grant.Left : grant.Right).Intensity == .625f, "pulse alive");
        if (selected == Hand.Right) {
            now = 199;
            Check(grant.Right.Intensity == 0, "pulse deadline");
        }
        Check(grant.Revoke() == PoseStatus.Ok && grant.Left.Intensity == 0 && grant.Right.Intensity == 0 &&
              (selected != Hand.Left || grant.Left.Stops == 1) && binding.Bound, "independent revocation");
        Input(5);
        Head(5);
        Check(callbacks == 1 && recorder.Accepted == 1 && grant.Revoke() == PoseStatus.Ok, "no callback after revoke");
    }

    void Empty()
    {
        Check(recorder.Accepted == 0 && !grant.TryConsume() && grant.Left.Pulses == 0 && grant.Right.Pulses == 0,
              "unexpected feedback");
    }

    static void Test(Action<Program> run)
    {
        var p = new Program();
        try { run(p); }
        finally {
            if (p.grant != null) Check(p.grant.Revoke() == PoseStatus.Ok, "stop");
            p.route.Close();
            p.poses.Close();
        }
    }

    static void Main()
    {
        Test(p => p.Pulse(Hand.Left));
        Test(p => p.Pulse(Hand.Right));
        Test(p => { p.Start(); p.now = 100; p.Input(3); p.Empty(); });
        Test(p => {
            p.Start();
            p.Input(3);
            p.now = 100;
            Check(p.recorder.Accepted == 1 && !p.grant.TryConsume() && !p.grant.TryConsume() &&
                  p.grant.Left.Pulses == 0, "no late playback");
        });
        Test(p => {
            p.Connect(Hand.Right, frame => {
                p.now = 100;
                Check(frame.Request(Hand.Right, .5f) == PoseStatus.Expired, "slow callback");
            });
            p.Head(2);
            p.Input(3);
            p.Empty();
        });
        Test(p => {
            p.Start();
            p.now = 99;
            p.delayCommit = true;
            p.Input(3);
            Check(p.staged == 1, "delayed commit");
            p.Empty();
        });
        Test(p => { p.Start(); p.Input(4); p.Input(5); p.Empty(); });
        Test(p => { p.Start(); p.Input(3, 8); p.Empty(); Check(p.grant.Revoked, "generation"); });
        Test(p => { p.Start(); p.Input(3, 7, 3); p.Empty(); Check(p.grant.Revoked, "epoch"); });
        Test(p => { p.Start(); p.Input(3, 7, 2, 2); p.Empty(); Check(p.grant.Revoked, "profile"); });
        Test(p => { p.Start(); p.eligible = false; p.Input(3); p.Empty(); Check(p.grant.Revoked, "loss"); });
        Test(p => { p.Start(); p.grant.Revoke(); p.Input(3); p.Empty(); });
        Test(p => { p.Start(); p.revokeAfterStage = true; p.Input(3); p.Empty(); Check(p.staged == 1, "staged"); });
        Test(p => {
            p.Start();
            p.Input(3);
            Check(p.recorder.Accepted == 1 && p.grant.Revoke() == PoseStatus.Ok &&
                  !p.grant.TryConsume() && p.grant.Left.Pulses == 0, "withdraw before consumption");
        });
        Test(p => {
            p.Start();
            p.playerReply = true;
            p.Input(3);
            Check(p.recorder.Accepted == 1 && p.staged == 0 && !p.grant.TryConsume() &&
                  p.grant.Left.Pulses == 0 && p.grant.Right.Pulses == 0, "independent player reply");
        });
        Test(p => {
            p.Start();
            var retired = p.grant;
            var old = p.saved;
            p.binding.Dispose();
            Check(retired.Revoked && retired.Revoke() == PoseStatus.Ok, "binding closed");
            p.callbacks = 0;
            p.Start(Hand.Right);
            Check(old.Request(Hand.Left, 1) == PoseStatus.Expired && retired.Revoke() == PoseStatus.Ok,
                  "stale grant");
            p.Input(3);
            Check(p.grant.TryConsume() && p.grant.Right.Pulses == 1 && p.grant.Left.Pulses == 0 &&
                  !retired.TryConsume(), "replacement owns matching numeric frame");
        });
        Test(p => {
            p.Connect(Hand.Left, frame => {
                p.Read(frame);
                Check(p.grant.Revoke() == PoseStatus.Busy && frame.Request(Hand.Left, 1) == PoseStatus.Expired,
                      "synchronous revocation");
            });
            p.Head(2);
            Check(p.grant.Revoke() == PoseStatus.Ok, "quiescent unregister");
            p.Input(3);
            p.Empty();
        });
        Test(p => {
            p.Start();
            p.refuse = true;
            try { p.Input(3); throw new Exception("missing refusal"); }
            catch (InvalidOperationException) { Check(p.grant.Revoked && p.staged == 1, "refused"); }
            p.Empty();
        });
        Test(p => {
            p.Connect(Hand.Left);
            p.Head(3);
            p.Input(4);
            Check(p.callbacks == 0, "mismatched pose");
            p.Empty();
        });
        Test(p => {
            p.Connect(Hand.Right, frame => { p.Read(frame); throw new Exception("consumer failure"); });
            p.Head(2, PoseStatus.CallbackFailed);
            p.Input(3);
            Check(p.grant.Revoked && p.binding.Bound, "extension failure isolation");
            p.Empty();
        });
        Console.WriteLine("Pose feedback passed on " + Environment.Version);
    }
}
