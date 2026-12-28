using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;
using Step = Ugevr.UnityD3D12Scheduler.XRStep;
using Phase = Ugevr.UnityD3D12Scheduler.XRPhase;
using Texture = Ugevr.UnityD3D12Scheduler.Texture;

static partial class Contract
{
    [DllImport(Fixture)] static extern IntPtr PrepareXR();
    [DllImport(Fixture)] static extern void FailReleaseXR();
    [DllImport(Fixture)] static extern void LoseReleaseXR();
    [DllImport(Fixture)] static extern void DrawXR(int delayed);
    [DllImport(Fixture)] static extern void TraceXR(string calls, IntPtr joined);
    [DllImport(Fixture)] static extern void PixelsXR(int index);
    [DllImport(Fixture)] static extern void HideQueue(int hidden);

    static Scheduler.XRStatus XR(Phase phase)
    {
        var status = Scheduler.UgevrD3D12XRStatus();
        Check(status.Phase == phase && Scheduler.Read().OwnerPending);
        return status;
    }

    static Lease BeginXR()
    {
        var lease = new Lease();
        Check(Scheduler.StartXR(Scheduler.Read().Generation, PrepareXR(), lease, eyeTracked: true));
        Check(!Scheduler.Poll() && !Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        TraceXR("QSHKVGCI", IntPtr.Zero);
        var status = XR(Phase.Ready);
        Check(status.Width == 13 && status.Height == 7 && status.Frame.Generation != 0);
        return lease;
    }

    static Scheduler.XRFrame Predict(ulong number, bool tracked = false)
    {
        var frame = XR(Phase.Ready).Frame;
        frame.Number = number;
        Check(Scheduler.AdvanceXR(Step.Predict, frame));
        Deliver();
        var status = XR(Phase.Predicted);
        Check(status.Outcome == Scheduler.XROutcome.Predicted && status.Frame.Number == number &&
            status.Frame.DisplayTime == 500 + (long)(number - 1) * 100 &&
            status.Left.X == -.032f && status.Right.X == .032f && status.Left.Left == -.8f &&
            status.Right.Left == -.7f && status.Right.Y == (tracked ? 1.6f : status.Frame.DisplayTime));
        return status.Frame;
    }

    static void RetireXR(Lease lease, string calls)
    {
        var status = XR(Phase.Closed);
        Check(status.DestroyColor == 0 && status.DestroySpace == 0 && status.DestroySession == 0 &&
            status.DestroyInstance == 0 && !Scheduler.TryDrain(false) && !lease.Released);
        TraceXR(calls, Scheduler.LastToken);
        Check(Scheduler.TryDrain(false) && lease.Released);
    }

    [DllImport(Fixture)] static extern void WarpXR([Out] IntPtr[] resources);
    [DllImport(Fixture)] static extern void ReplaceXR(int resize);
    [DllImport(Fixture)] static extern void ResumeXR();
    [DllImport(Fixture)] static extern void FailDestroyXR();
    [DllImport(Fixture)] static extern void DenyQueueXR(int deny);

    static void OpenXR(bool failDestroy)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D12;
        var resources = new IntPtr[5];
        UnityPluginLoad(Setup(resources));
        var left = new Texture(resources[0], Scheduler.State.RenderTarget);
        var right = new Texture(resources[1], Scheduler.State.RenderTarget);
        var lease = BeginXR();
        if (failDestroy)
        {
            FailDestroyXR();
            var lost = XR(Phase.Ready).Frame;
            lost.Number = 1;
            ReplaceXR(0);
            Check(Scheduler.AdvanceXR(Step.Predict, lost));
            Deliver();
            TraceXR("Vkhs", Scheduler.LastToken);
            Check(XR(Phase.Closing).DestroyInstance == -13 && !Scheduler.TryDrain(false) && !lease.Released);
            Check(Scheduler.AdvanceXR(Step.Stop));
            Deliver();
            TraceXR("", Scheduler.LastToken);
            Check(XR(Phase.Closing).DestroyInstance == -13 && !Scheduler.TryDrain(false) && !lease.Released);
            Console.WriteLine("Failed XR destruction retained dispatch through repeated stop and join.");
            return;
        }
        for (int resize = 0; resize <= 1; ++resize)
        {
            var previous = XR(Phase.Ready).Frame;
            previous.Number = 1;
            ReplaceXR(resize);
            Check(Scheduler.AdvanceXR(Step.Predict, previous));
            Deliver();
            TraceXR(resize == 0 ? "VkhsQSHK" : "khsQSHK", IntPtr.Zero);
            ResumeXR();
            var next = XR(Phase.Waiting).Frame;
            Check(!lease.Released && next.Generation == 0 && !Scheduler.AdvanceXR(Step.Predict, previous));
            next.Number = 1;
            Check(Scheduler.AdvanceXR(Step.Predict, next));
            Deliver();
            var prediction = XR(Phase.Predicted).Frame;
            Check(prediction.Generation > previous.Generation);
            Check(Scheduler.AdvanceXR(Step.Skip, prediction));
            Deliver();
            TraceXR("VGCIWBLE", IntPtr.Zero);
            ReplaceXR(0);
            prediction.Number++;
            Check(Scheduler.AdvanceXR(Step.Predict, prediction));
            Deliver();
            RetireXR(lease, "Vkhs");
            lease = BeginXR();
        }
        // A loss after Execute must retain the original queue and lease.
        var delayedLoss = Predict(1);
        DrawXR(1);
        Block(1);
        LoseReleaseXR();
        Check(Scheduler.AdvanceXR(Step.Finish, delayedLoss, left, right));
        Deliver();
        TraceXR("WBLATRE", IntPtr.Zero);
        Check(XR(Phase.Copying).DestroySession == int.MinValue && !lease.Released);
        Check(Scheduler.AdvanceXR(Step.Fence));
        Deliver();
        Check(XR(Phase.Copying).Transfer == Scheduler.Result.Pending);
        TraceXR("", IntPtr.Zero);
        Unblock(1);
        PixelsXR(0);
        Check(Scheduler.AdvanceXR(Step.Fence));
        Deliver();
        TraceXR("khsQSHK", IntPtr.Zero);
        ResumeXR();
        Check(XR(Phase.Waiting).Frame.Generation == 0 && !lease.Released);
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        RetireXR(lease, "khs");

        var snapshots = new IntPtr[4];
        WarpXR(snapshots);
        lease = BeginXR();
        var predicted = Predict(1, true);
        var warp = new Scheduler.XRSpaceWarpFrame {
            Frame = predicted, NearMeters = .1f, FarMeters = 100, Reversed = 1, LeftDraws = 2, RightDraws = 2,
            DepthLeft = snapshots[0], DepthRight = snapshots[1], MotionLeft = snapshots[2], Qw = 1, Encoding = 4
        };
        Check(!Scheduler.AdvanceXR(Step.Finish, predicted, left, right, warp));
        warp.VerifiedHistory = 1;
        Check(!Scheduler.AdvanceXR(Step.Finish, predicted, left, right, warp));
        warp.MotionRight = snapshots[3];
        warp.Encoding = 1; // raw UV motion
        Check(!Scheduler.AdvanceXR(Step.Finish, predicted, left, right, warp));
        warp.Encoding = 4;
        warp.Frame.DisplayTime++;
        Check(!Scheduler.AdvanceXR(Step.Finish, predicted, left, right, warp));
        warp.Frame = predicted;
        for (ulong number = 1; number <= 2; ++number)
        {
            if (number > 1) warp.Frame = predicted = Predict(number, true);
            DrawXR(0);
            Check(Scheduler.AdvanceXR(Step.Finish, predicted, left, right, warp));
            Deliver();
            Check(XR(Phase.Copying).Outcome == Scheduler.XROutcome.Submitted);
            TraceXR("WBLATRP", IntPtr.Zero);
            PixelsXR(1);
            Check(Scheduler.AdvanceXR(Step.Fence));
            Deliver();
            Check(XR(Phase.Ready).Transfer == Scheduler.Result.Complete);
        }
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        RetireXR(lease, "khs");
        WarpXR(null);
        Console.WriteLine("OpenXR bounded loss/resize replacement and matched SpaceWarp handoff passed.");

        lease = BeginXR();
        var frame = Predict(1);
        var stale = frame;
        stale.DisplayTime++;
        Check(!Scheduler.AdvanceXR(Step.Finish, stale, left, right));
        Check(!Scheduler.AdvanceXR(Step.Finish, frame, left, right, new Scheduler.XRSpaceWarpFrame { Frame = frame }));
        Check(!Scheduler.AdvanceXR(Step.Skip, stale));
        Check(!Scheduler.AdvanceXR(Step.Finish, frame, left, left));
        DrawXR(0);
        Check(Scheduler.AdvanceXR(Step.Finish, frame, left, right));
        Deliver();
        var report = XR(Phase.Copying);
        Check(report.Transfer == Scheduler.Result.Queued && report.Outcome == Scheduler.XROutcome.Submitted &&
            report.Release == 0 && report.End == 0);
        TraceXR("WBLATRP", IntPtr.Zero);
        PixelsXR(1);
        Check(Scheduler.AdvanceXR(Step.Fence));
        Deliver();
        Check(XR(Phase.Ready).Transfer == Scheduler.Result.Complete && !Scheduler.AdvanceXR(Step.Predict, frame));

        frame = Predict(2);
        DrawXR(1);
        Block(2);
        Check(Scheduler.AdvanceXR(Step.Finish, frame, left, right));
        Deliver();
        TraceXR("WBLATRP", IntPtr.Zero);
        Check(Scheduler.AdvanceXR(Step.Fence));
        Deliver();
        Check(XR(Phase.Copying).Transfer == Scheduler.Result.Pending);
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        Check(XR(Phase.Closing).DestroyColor == int.MinValue && !Scheduler.TryDrain(false) && !lease.Released);
        TraceXR("", IntPtr.Zero);
        Unblock(2);
        PixelsXR(0);
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        RetireXR(lease, "khs");

        lease = BeginXR();
        var current = Predict(1);
        Check(!Scheduler.AdvanceXR(Step.Finish, frame, left, right));
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, new Texture(resources[1], Scheduler.State.Common)));
        Deliver();
        Check(XR(Phase.Closed).Transfer == Scheduler.Result.InvalidState);
        RetireXR(lease, "WBLEkhs");

        lease = BeginXR();
        current = Predict(1);
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, right));
        HideQueue(1);
        Deliver();
        Check(XR(Phase.Closed).Transfer == Scheduler.Result.WrongQueue);
        RetireXR(lease, "WBLEkhs");
        Check(Scheduler.Read().Generation == 0);
        HideQueue(0);
        ResetDevice();

        lease = BeginXR();
        current = Predict(1);
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, right));
        ResetDevice();
        DenyQueueXR(1);
        Deliver();
        Check(XR(Phase.Closing).Outcome == Scheduler.XROutcome.Predicted && !Scheduler.TryDrain(false) && !lease.Released);
        DenyQueueXR(0);
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        Check(XR(Phase.Closed).Outcome == Scheduler.XROutcome.Skipped);
        RetireXR(lease, "WBLEkhs");

        lease = BeginXR();
        current = Predict(1);
        Check(Scheduler.AdvanceXR(Step.Skip, current));
        Deliver();
        Check(XR(Phase.Ready).Outcome == Scheduler.XROutcome.Skipped &&
            !Scheduler.AdvanceXR(Step.Skip, current));
        Check(Scheduler.AdvanceXR(Step.Stop));
        Deliver();
        RetireXR(lease, "WBLEkhs");

        lease = BeginXR();
        current = Predict(1);
        DrawXR(0);
        FailReleaseXR();
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, right));
        Deliver();
        report = XR(Phase.Closed);
        Check(report.Outcome == Scheduler.XROutcome.ReleaseFailed && report.Failure == -2 && report.Release == -2 && report.End == 0);
        RetireXR(lease, "WBLATREkhs");

        lease = BeginXR();
        current = Predict(1);
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, right));
        var discarded = Graphics.Pending;
        Graphics.Pending = null;
        Check(!Scheduler.TryDrain(false) && !lease.Released && Scheduler.CancelDiscarded(discarded.Token));
        Check(Scheduler.AdvanceXR(Step.Stop));
        Invoke(discarded, discarded.Id, discarded.Token);
        Check(Scheduler.Read().Outstanding);
        Deliver();
        RetireXR(lease, "WBLEkhs");

        lease = BeginXR();
        current = Predict(1);
        Check(Scheduler.AdvanceXR(Step.Finish, current, left, right));
        Check(!Scheduler.TryDrain(true) && !lease.Released && Scheduler.Read().Outstanding);
        Deliver();
        RetireXR(lease, "WBLEkhs");
        UnityPluginUnload();
        CheckUnload();
        Console.WriteLine("OpenXR DLL + managed scheduler passed prediction, stereo WARP pixels, fence, state/queue refusal, missing and late events, join and shutdown.");
    }
}
