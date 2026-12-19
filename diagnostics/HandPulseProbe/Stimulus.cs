using System.Diagnostics;
using System.Text;
using Ugevr;
using Valve.VR;
using Role = Valve.VR.ETrackedControllerRole;
using Property = Valve.VR.ETrackedDeviceProperty;

internal static class Stimulus
{
    static readonly (Role Hand, int Width)[] Pattern =
        [(Role.LeftHand, 1000), (Role.RightHand, 3000), (Role.LeftHand, 2000)];

    internal const string LeftSerial = "unityvr-diagnostic-left", RightSerial = "unityvr-diagnostic-right";

    static bool ActionHand(CVRSystem system, uint index, TrackedDevicePose_t pose)
    {
        if (!pose.bDeviceIsConnected || !pose.bPoseIsValid) return false;
        var m = pose.mDeviceToAbsoluteTracking;
        foreach (float value in new[] { m.m0, m.m1, m.m2, m.m3, m.m4, m.m5, m.m6, m.m7, m.m8, m.m9, m.m10, m.m11 })
            if (!float.IsFinite(value)) return false;
        var error = ETrackedPropertyError.TrackedProp_UnknownProperty;
        int axis = system.GetInt32TrackedDeviceProperty(index, Property.Prop_Axis0Type_Int32, ref error);
        return error == ETrackedPropertyError.TrackedProp_Success &&
               axis == (int)EVRControllerAxisType.k_eControllerAxis_Joystick;
    }

    internal static bool Matches(CVRSystem system, uint leftIndex, uint rightIndex, bool actions)
    {
        if (leftIndex == rightIndex || leftIndex == 0 || rightIndex == 0 ||
            leftIndex >= OpenVR.k_unMaxTrackedDeviceCount || rightIndex >= OpenVR.k_unMaxTrackedDeviceCount) return false;

        bool PropertyEquals(uint index, Property key, string expected)
        {
            var text = new StringBuilder(257);
            var error = ETrackedPropertyError.TrackedProp_UnknownProperty;
            uint size = system.GetStringTrackedDeviceProperty(index, key, text, 257, ref error);
            return error == ETrackedPropertyError.TrackedProp_Success &&
                   size == expected.Length + 1 && text.ToString() == expected;
        }

        bool SameHand(uint i)
        {
            bool left = i == leftIndex;
            Role role = left ? Role.LeftHand : Role.RightHand;
            return system.GetControllerRoleForTrackedDeviceIndex(i) == role &&
                   system.GetTrackedDeviceIndexForControllerRole(role) == i &&
                   PropertyEquals(i, Property.Prop_SerialNumber_String, left ? LeftSerial : RightSerial) &&
                   PropertyEquals(i, Property.Prop_InputProfilePath_String, "{unityvrtest}/input/haptic_profile.json");
        }

        for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
        {
            var kind = system.GetTrackedDeviceClass(i);
            bool connected = system.IsTrackedDeviceConnected(i);
            if (i != 0 && i != leftIndex && i != rightIndex)
            {
                if (connected || kind != ETrackedDeviceClass.Invalid) return false;
                continue;
            }
            if (!connected || !PropertyEquals(i, Property.Prop_TrackingSystemName_String, "unityvrtest")) return false;
            if (i == 0)
            {
                if (kind != ETrackedDeviceClass.HMD ||
                    !PropertyEquals(i, Property.Prop_SerialNumber_String, "unityvr-diagnostic-simulated-hmd-001") ||
                    !PropertyEquals(i, Property.Prop_ModelNumber_String, "DIAGNOSTIC SIMULATED HMD")) return false;
                continue;
            }

            if (kind != ETrackedDeviceClass.Controller || !SameHand(i)) return false;
        }
        var poses = new TrackedDevicePose_t[actions ? OpenVR.k_unMaxTrackedDeviceCount : 1];
        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        if (actions && (!ActionHand(system, leftIndex, poses[leftIndex]) ||
                        !ActionHand(system, rightIndex, poses[rightIndex]) ||
                        !SameHand(rightIndex) || !SameHand(leftIndex))) return false;
        return poses[0].bDeviceIsConnected && poses[0].bPoseIsValid && system.IsInputAvailable();
    }

    internal static bool TryPair(CVRSystem system, TextWriter log, out LegacyPairSample pair)
    {
        pair = OpenVrLegacyPairReader.ReadSafely(system);
        if (!pair.Available || pair.Left.Identity != LeftSerial ||
            pair.Right.Identity != RightSerial)
        {
            string reason = pair.Available ? "unexpected_serial" : pair.UnavailableReason;
            log.WriteLine($"Refused diagnostic pair: {reason} {pair.Left.Index}/{pair.Right.Index}");
            return false;
        }
        return true;
    }

    public static bool Run(CVRSystem system, Func<bool> isolated, TextWriter log)
    {
        var output = new OpenVrPulseOutput(system);
        if (!TryPair(system, log, out var pair)) return false;

        var timer = new Stopwatch();
        int seq = 0;
        foreach (var (hand, width) in Pattern)
        {
            // Measure from completion, including across hands. Sleep can wake early.
            while (timer.IsRunning && timer.Elapsed < TimeSpan.FromMilliseconds(150)) Thread.Sleep(5);
            string refusal = "";
            bool Valid()
            {
                try
                {
                    if (!isolated()) refusal = " reason=session_changed";
                    else if (!Matches(system, pair.Left.Index, pair.Right.Index, actions: false)) refusal = " reason=inventory_or_input";
                }
                catch (Exception e) { refusal = $" reason=validation_{e.GetType().Name}"; }
                return refusal.Length == 0;
            }
            var result = output.Pulse(pair, hand, width, Valid);
            timer.Restart();
            log.WriteLine($"{DateTime.UtcNow:O} seq={++seq} hand={hand} width_us={width} result={result}{refusal}");
            log.Flush();
            if (result != OpenVrPulseOutput.Result.Requested) return false;
        }
        return true;
    }
}
