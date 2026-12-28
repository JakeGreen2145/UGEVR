using System;
using Ugevr;
using Valve.VR;

static class NativeInputFixtures
{
    // Exercise the native ABI contract in every host, wiring and feedback test.
    internal sealed class RecordingTransport : INativeInputAbiTransport
    {
        public bool ThrowOnCall, ThrowMissingDiagnosticsExport, RejectOwnership;
        public int ReturnStatus, SetProfileCalls, SetSixDofCalls, UpdateCalls, BeginFrameCalls, ReadCalls, ResetCalls;
        public uint Profile, SixDofFlags, HapticsActive;
        public float LeftAmp, RightAmp;
        public ulong Sequence;
        public NativeInputControllerPair LastPair;

        public static RecordingTransport WithHaptics(float left, float right)
        {
            return new RecordingTransport { HapticsActive = 1, Sequence = 1, LeftAmp = left, RightAmp = right };
        }

        int Status(uint abiVersion)
        {
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            return abiVersion == NativeInputCoordinatorBridge.AbiVersion ? ReturnStatus : -2;
        }

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            SetProfileCalls++;
            int result = Status(abiVersion);
            if (result == 0) Profile = profile;
            return result;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership)
        {
            SetSixDofCalls++;
            if (RejectOwnership || ownership.StructSize != 16) return -3;
            int result = Status(ownership.AbiVersion);
            if (result == 0) SixDofFlags = ownership.Flags;
            return result;
        }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds)
        {
            UpdateCalls++;
            if (state.StructSize != 80) return -3;
            LastPair = state;
            return Status(state.AbiVersion);
        }

        public int BeginUnityFrame(uint abiVersion, float deltaSeconds)
        {
            BeginFrameCalls++;
            return Status(abiVersion);
        }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            ReadCalls++;
            if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrInput_ReadDiagnostics");
            if (diagnostics.StructSize != 48) return -3;
            diagnostics.Profile = Profile;
            diagnostics.ActiveXInputSuppressionMask = SixDofFlags;
            diagnostics.PendingRawInputEvents = (ulong)UpdateCalls;
            diagnostics.HapticsActive = HapticsActive;
            diagnostics.HapticsLeftAmplitude = LeftAmp;
            diagnostics.HapticsRightAmplitude = RightAmp;
            diagnostics.HapticsSequence = Sequence;
            return Status(diagnostics.AbiVersion);
        }

        public void Reset()
        {
            ResetCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            Profile = SixDofFlags = HapticsActive = 0;
            LastPair = default;
        }
    }

    internal static TrackedDevicePose_t MakeOpenVrPose(float x, float y, float z)
    {
        var p = new TrackedDevicePose_t();
        p.bDeviceIsConnected = true;
        p.bPoseIsValid = true;
        p.eTrackingResult = ETrackingResult.Running_OK;
        p.mDeviceToAbsoluteTracking.m0 = 1.0f;
        p.mDeviceToAbsoluteTracking.m5 = 1.0f;
        p.mDeviceToAbsoluteTracking.m10 = 1.0f;
        p.mDeviceToAbsoluteTracking.m3 = x;
        p.mDeviceToAbsoluteTracking.m7 = y;
        p.mDeviceToAbsoluteTracking.m11 = z;
        return p;
    }

    internal sealed class FakeControllerSource : INativeInputControllerSource
    {
        public float LeftY, RightX, RightTrigger;
        public bool Connected = true;
        public bool LeftOnly;
        public Action OnSample;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            OnSample?.Invoke();
            pair.TimestampNs += 16000000UL;
            pair.Left.Connected = 1;
            pair.Left.ThumbstickY = LeftY;
            if (!Connected) return false;
            if (LeftOnly) return true;
            pair.Right.Connected = 1;
            pair.Right.ThumbstickX = RightX;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
    }

    internal static NativeInputHandPose MakeYawPose(float x, float y, float z, double yawDeg, ulong ts)
    {
        double hy = yawDeg * Math.PI / 360.0;
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(x, y, z);
        p.Rotation = new NativeInputQuat(0f, (float)Math.Sin(hy), 0f, (float)Math.Cos(hy));
        p.TimestampNs = ts;
        return p;
    }

    internal static void CheckNormalizedHands(Action<bool, string> assert, string route, NativeInputControllerPair pair)
    {
        var left = pair.Left;
        var right = pair.Right;
        assert(left.Connected == 1 && left.ThumbstickX == 0.5f && left.ThumbstickY == 0f &&
               left.Trigger == 1f && left.Grip == 0f && left.Buttons == (uint)NativeInputHandButtons.Primary,
               route + " sanitizes nonfinite stick and out-of-range trigger and grip");
        assert(right.Connected == 1 && right.ThumbstickX == -1f && right.ThumbstickY == 0.25f &&
               right.Trigger == 0.75f && right.Grip == 0.4f && right.Buttons == 0,
               route + " clamps stick and preserves analog input");
    }

    internal static NativeInputHandPose MakePose(float x, float y, float z, ulong ts)
    {
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(x, y, z);
        p.Rotation = NativeInputQuat.Identity;
        p.TimestampNs = ts;
        return p;
    }

    internal static void CheckOptIn(Action<bool, string> assert, string key, Func<bool> enabled)
    {
        string prior = Environment.GetEnvironmentVariable(key);
        try
        {
            foreach (string value in new[] { null, "0", "true", "1" })
            {
                Environment.SetEnvironmentVariable(key, value);
                assert(enabled() == (value == "1"), key + " opt-in for " + (value ?? "unset"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, prior);
        }
    }
}
