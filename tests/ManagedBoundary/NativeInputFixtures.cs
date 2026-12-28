using System;
using Ugevr;
using Valve.VR;

static class NativeInputFixtures
{
    internal sealed class RoutingTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics) { diagnostics.Profile = Profile; return 0; }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; }
    }

    internal sealed class FakeStickControllerSource : INativeInputControllerSource
    {
        public float LeftX = 0.0f;
        public float LeftY = 0.0f;
        public float RightX = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.ThumbstickX = LeftX;
            pair.Left.ThumbstickY = LeftY;
            pair.Right.Connected = 1u;
            pair.Right.ThumbstickX = RightX;
            return true;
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
        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Right.Connected = 1u;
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

    internal sealed class RecordingTransport : INativeInputAbiTransport
    {
        public uint ActiveProfile;
        public int SetProfileCalls;
        public int UpdateCalls;
        public int BeginFrameCalls;
        public int ResetCalls;
        public NativeInputControllerPair LastPair;

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            SetProfileCalls++;
            ActiveProfile = profile;
            return 0;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return 0; }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds)
        {
            UpdateCalls++;
            LastPair = state;
            return 0;
        }

        public int BeginUnityFrame(uint abiVersion, float deltaSeconds)
        {
            BeginFrameCalls++;
            return 0;
        }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = ActiveProfile;
            diagnostics.PendingRawInputEvents = (ulong)UpdateCalls;
            return 0;
        }

        public void Reset()
        {
            ResetCalls++;
            ActiveProfile = 0u;
            LastPair = default(NativeInputControllerPair);
        }
    }

    internal sealed class FakeTriggerControllerSource : INativeInputControllerSource
    {
        public float LeftTrigger = 0.0f;
        public float RightTrigger = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.Trigger = LeftTrigger;
            pair.Right.Connected = 1u;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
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
