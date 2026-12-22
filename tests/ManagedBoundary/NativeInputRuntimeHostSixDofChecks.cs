using System;
using Ugevr;

static class NativeInputRuntimeHostSixDofChecks
{
    private sealed class FakeAbiTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = Profile;
            return 0;
        }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; }
    }

    private sealed class FakeControllerSource : INativeInputControllerSource
    {
        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Right.Connected = 1u;
            return true;
        }
    }

    private sealed class ThrowingPoseSource : ISixDofPoseSource
    {
        public bool Available = true;
        public bool ThrowOnSample;
        public int SampleCalls;
        public Action OnSample;
        public NativeInputSixDofSnapshot Next;

        public bool IsAvailable { get { return Available; } }

        public bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot)
        {
            SampleCalls++;
            if (OnSample != null) OnSample();
            if (ThrowOnSample)
            {
                throw new InvalidOperationException("pose_source_fault");
            }
            rawSnapshot = Next;
            return Next.Valid;
        }
    }

    private static NativeInputHandPose MakePose(float x, float y, float z, ulong ts)
    {
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(x, y, z);
        p.Rotation = NativeInputQuat.Identity;
        p.TimestampNs = ts;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var controllerSource = new FakeControllerSource();

        // 1. Default OFF (null provider and disabled provider): 0 B alloc and zero source calls.
        var poseSource = new ThrowingPoseSource();
        poseSource.Next = new NativeInputSixDofSnapshot
        {
            TimestampNs = 100UL,
            Hmd = MakePose(0f, 1.6f, 0f, 100UL),
            LeftHand = MakePose(-0.3f, 1.1f, 0.4f, 100UL),
            RightHand = MakePose(0.3f, 1.1f, 0.4f, 100UL),
            Valid = true,
        };
        var disabledProvider = new NativeInputSixDofPoseProvider(false, poseSource);
        var hostDisabled = new NativeInputRuntimeHost(config, bridge, controllerSource, null, disabledProvider, null, null);
        assert(hostDisabled.Start() && hostDisabled.Active && !hostDisabled.SixDofEnabled,
            "Host with disabled 6DOF provider reports SixDofEnabled=false");
        assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Warmup tick with disabled 6DOF succeeds");
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disabled 6DOF tick succeeds");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L && poseSource.SampleCalls == 0 && !hostDisabled.LastSixDofSnapshot.Valid,
            "Disabled 6DOF host performs 0 source calls and allocates 0 B (got " + disabledAlloc + ")");
        hostDisabled.Shutdown("done");

        // 2. Active 6DOF host: 1,000 steady-state ticks allocate 0 B.
        var activeProvider = new NativeInputSixDofPoseProvider(true, poseSource);
        string lastWarn = null;
        var host = new NativeInputRuntimeHost(config, bridge, controllerSource, null, activeProvider, null, m => { lastWarn = m; });
        assert(host.Start() && host.Active && host.SixDofEnabled && !host.SixDofQuiesced,
            "Active 6DOF host starts with SixDofEnabled=true");
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastSixDofSnapshot.Valid &&
            host.LastSixDofSnapshot.LeftHand.PoseValid && host.LastSixDofSnapshot.RightHand.PoseValid,
            "Active 6DOF warmup tick populates LastSixDofSnapshot");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(200 + i);
            poseSource.Next.TimestampNs = ts;
            poseSource.Next.LeftHand.Position.X = -0.3f + (i & 7) * 0.01f;
            poseSource.Next.LeftHand.TimestampNs = ts;
            assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Steady-state 6DOF host tick succeeds");
            assert(host.LastSixDofSnapshot.Valid && host.LastSixDofSnapshot.TimestampNs == ts,
                "Steady-state 6DOF host updates LastSixDofSnapshot");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && host.SixDofDiagnostics.FramesSampled == 1001UL,
            "1000 steady-state 6DOF host ticks allocate 0 B (got " + steadyAlloc + ")");

        // 3. Focus loss and tracking loss clear LastSixDofSnapshot (zero stale carryover).
        assert(host.Tick(0.011f, false, NativeInputSixDofFlags.None) && !host.LastSixDofSnapshot.Valid &&
            host.LastSixDofSnapshot.LeftHand.Position.X == 0.0f,
            "Focus loss clears LastSixDofSnapshot with zero stale carryover");

        // Recover on focus restore, then lose tracking on pose source.
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastSixDofSnapshot.Valid,
            "Focus restore recovers valid LastSixDofSnapshot");
        poseSource.Next.Valid = false;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && !host.LastSixDofSnapshot.Valid,
            "Tracking loss invalidates LastSixDofSnapshot");
        poseSource.Next.Valid = true;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastSixDofSnapshot.Valid,
            "Tracking recovery restores valid LastSixDofSnapshot");

        // 4. Pose-source exception is isolated at Tick() boundary without crashing input loop.
        poseSource.ThrowOnSample = true;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.Active && !host.Faulted &&
            host.SixDofQuiesced && !host.SixDofEnabled && !host.LastSixDofSnapshot.Valid &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_SIXDOF_QUIESCED"),
            "Pose-source exception quiesces 6DOF cleanly without crashing or faulting input loop");

        int callsAfterQuiesce = poseSource.SampleCalls;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && poseSource.SampleCalls == callsAfterQuiesce,
            "Quiesced 6DOF host does not re-invoke throwing pose source");

        // 5. Disable and Dispose clear LastSixDofSnapshot cleanly.
        poseSource.ThrowOnSample = false;
        var host2 = new NativeInputRuntimeHost(config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, poseSource), null, null);
        assert(host2.Start() && host2.Tick(0.011f, true, NativeInputSixDofFlags.None) && host2.LastSixDofSnapshot.Valid,
            "Second host populates LastSixDofSnapshot before Disable");
        assert(host2.ApplyProfileSwitch(NativeInputRoutingProfile.Disabled) && !host2.LastSixDofSnapshot.Valid,
            "ApplyProfileSwitch(Disabled) clears LastSixDofSnapshot");

        var host3 = new NativeInputRuntimeHost(config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, poseSource), null, null);
        assert(host3.Start() && host3.Tick(0.011f, true, NativeInputSixDofFlags.None) && host3.LastSixDofSnapshot.Valid,
            "Third host populates LastSixDofSnapshot before Dispose");
        host3.Dispose();
        assert(!host3.Active && !host3.LastSixDofSnapshot.Valid && host3.SixDofDiagnostics.FramesSampled == 1UL,
            "Dispose clears LastSixDofSnapshot while preserving SixDofDiagnostics");

        // 6. Re-entrant Shutdown() during Sample() must NOT publish the returned pose.
        NativeInputRuntimeHost host4 = null;
        poseSource.OnSample = () => { if (host4 != null) host4.Shutdown("reentrant_during_sample"); };
        host4 = new NativeInputRuntimeHost(config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, poseSource), null, null);
        assert(host4.Start() && host4.Active, "Fourth host starts before re-entrant shutdown test");
        host4.Tick(0.011f, true, NativeInputSixDofFlags.None);
        poseSource.OnSample = null;
        assert(!host4.Active && !host4.LastSixDofSnapshot.Valid &&
            host4.LastSixDofSnapshot.LeftHand.Position.X == 0.0f,
            "Re-entrant Shutdown() inside Sample() keeps LastSixDofSnapshot empty/invalid");

        // 7. First tick with nonzero TimestampNs and all poses rejected must leave LastSixDofSnapshot default (TimestampNs == 0).
        var rejectedSource = new ThrowingPoseSource();
        rejectedSource.Next = new NativeInputSixDofSnapshot
        {
            TimestampNs = 987654321UL,
            Hmd = MakePose(float.NaN, 1.6f, 0f, 987654321UL),
            LeftHand = MakePose(float.PositiveInfinity, 1.1f, 0.4f, 987654321UL),
            RightHand = MakePose(float.NegativeInfinity, 1.1f, 0.4f, 987654321UL),
            Valid = true,
        };
        var host5 = new NativeInputRuntimeHost(config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, rejectedSource), null, null);
        assert(host5.Start() && host5.Tick(0.011f, true, NativeInputSixDofFlags.None),
            "Host tick with rejected first 6DOF sample completes cleanly");
        assert(!host5.LastSixDofSnapshot.Valid && host5.LastSixDofSnapshot.TimestampNs == 0UL,
            "Rejected first 6DOF sample clears LastSixDofSnapshot including TimestampNs");
        host5.Shutdown("done");
    }
}
