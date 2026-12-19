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

    internal static bool Matches(CVRSystem system, LegacyPairSample pair)
    {
        bool PropertyEquals(uint index, Property key, string expected)
        {
            var text = new StringBuilder(257);
            var error = ETrackedPropertyError.TrackedProp_UnknownProperty;
            uint size = system.GetStringTrackedDeviceProperty(index, key, text, 257, ref error);
            return error == ETrackedPropertyError.TrackedProp_Success &&
                   size == expected.Length + 1 && text.ToString() == expected;
        }

        for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
        {
            var kind = system.GetTrackedDeviceClass(i);
            bool connected = system.IsTrackedDeviceConnected(i);
            if (i != 0 && i != pair.Left.Index && i != pair.Right.Index)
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

            bool left = i == pair.Left.Index;
            Role role = left ? Role.LeftHand : Role.RightHand;
            if (kind != ETrackedDeviceClass.Controller || system.GetControllerRoleForTrackedDeviceIndex(i) != role ||
                system.GetTrackedDeviceIndexForControllerRole(role) != i ||
                !PropertyEquals(i, Property.Prop_SerialNumber_String, left ? "unityvr-diagnostic-left" : "unityvr-diagnostic-right") ||
                !PropertyEquals(i, Property.Prop_InputProfilePath_String, "{unityvrtest}/input/haptic_profile.json")) return false;
        }
        var poses = new TrackedDevicePose_t[1];
        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        return poses[0].bDeviceIsConnected && poses[0].bPoseIsValid && system.IsInputAvailable();
    }

    internal static bool TryPair(CVRSystem system, TextWriter log, out LegacyPairSample pair)
    {
        pair = OpenVrLegacyPairReader.ReadSafely(system);
        if (!pair.Available || pair.Left.Identity != "unityvr-diagnostic-left" ||
            pair.Right.Identity != "unityvr-diagnostic-right")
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
                    else if (!Matches(system, pair)) refusal = " reason=inventory_or_input";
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
