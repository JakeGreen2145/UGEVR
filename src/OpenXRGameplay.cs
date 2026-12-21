using System;
using System.Runtime.InteropServices;
using Valve.VR;

namespace Ugevr
{
    // Value copies only. The callback's native pointer never escapes its call.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionPose
    {
        internal float Qx, Qy, Qz, Qw, X, Y, Z;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionHand
    {
        internal float X, Y, Trigger, Squeeze;
        internal uint Primary;
        internal ActionPose Aim, Grip;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionPair
    {
        internal ulong Generation, Number;
        internal long DisplayTime;
        internal uint Profile;
        internal ActionHand Left, Right;
    }

    // One serialized consumer per session. Adapt only the paired analog route.
    // The existing mapper owns neutral admission, deadzones and device cleanup.
    internal sealed class OpenXRGameplay
    {
        readonly Func<IOwnedDualGamepad> factory;
        readonly bool swapped;
        OpenVrDualGamepadDiagnostic mapper;
        IOwnedDualGamepad pad;
        ulong generation, number;
        long time;
        uint profile;
        bool draining;
        internal ActionPair? Current { get; private set; }
        internal string Refusal { get; private set; }

        internal OpenXRGameplay(Func<IOwnedDualGamepad> factory, bool leftHanded)
        {
            if (factory == null) throw new ArgumentNullException("factory");
            this.factory = factory;
            swapped = leftHanded;
        }

        static string HandIdentity(uint profile, bool physicalRight)
        {
            if (profile == 1) return physicalRight ? "xr:1:right" : "xr:1:left";
            if (profile == 2) return physicalRight ? "xr:2:right" : "xr:2:left";
            return "xr:" + profile + (physicalRight ? ":right" : ":left");
        }

        static LegacyHandSample Hand(ActionHand hand, bool right, bool swapped, uint profile, uint packet)
        {
            // Logical slots, never tracked-device indices for use in an OpenVR call.
            bool physicalRight = right != swapped;
            ulong mask = hand.Primary == 1 ? 1UL << (int)EVRButtonId.k_EButton_A : 0;
            if (hand.Trigger >= .8f) mask |= 1UL << (int)EVRButtonId.k_EButton_Axis1;
            return new LegacyHandSample {
                Available = true, Packet = packet, Index = physicalRight ? 1u : 0u,
                Identity = HandIdentity(profile, physicalRight),
                Role = right ? ETrackedControllerRole.RightHand : ETrackedControllerRole.LeftHand,
                Axis0Type = (int)EVRControllerAxisType.k_eControllerAxis_Joystick,
                X = hand.X, Y = hand.Y, Trigger = hand.Trigger, Pressed = mask
            };
        }

        internal void Consume(ActionPair pair, double moveDeadzone = .2, double lookDeadzone = .2)
        {
            if (Refusal != null) return;
            if (pair.Generation == 0 || pair.Generation < generation || pair.Number == 0 ||
                pair.DisplayTime <= time || (pair.Generation == generation && pair.Number <= number)) {
                Cancel();
                Refusal = "stale_frame";
                return;
            }
            if (pair.Profile != 1 && pair.Profile != 2) {
                Cancel();
                Refusal = "unsupported_profile";
                return;
            }
            if (generation != pair.Generation || profile != pair.Profile) Cancel();
            generation = pair.Generation;
            number = pair.Number;
            profile = pair.Profile;
            time = pair.DisplayTime;
            if (!Drain(time * 1e-9) || Refusal != null) return;
            if (swapped) {
                var temporary = pair.Left;
                pair.Left = pair.Right;
                pair.Right = temporary;
            }
            if (mapper == null)
                mapper = new OpenVrDualGamepadDiagnostic(() => pad = factory(), 0, moveDeadzone, lookDeadzone, "refuse",
                    triggerConfirm:true, sessionInput:true, triggerCancel:true, analog:true, rightConfirm:false) { SingleRelease = true };
            var sample = new LegacyPairSample {
                Available = mapper.Started || (pair.Left.Trigger <= .02f && pair.Left.Squeeze <= .02f &&
                    pair.Right.Squeeze <= .02f),
                Left = Hand(pair.Left, false, swapped, profile, (uint)number),
                Right = Hand(pair.Right, true, swapped, profile, (uint)number)
            };
            mapper.Tick(true, true, generation, sample, time * 1e-9);
            if (mapper.Complete || mapper.Status == "releasing") {
                Refusal = mapper.Reason;
                Current = null;
                draining = !mapper.Complete;
                return;
            }
            Current = pair;
        }

        internal void Cancel()
        {
            Current = null;
            if (mapper == null || draining) return;
            if (!mapper.Started) { mapper = null; return; }
            draining = true;
            mapper.Tick(true, false, generation, new LegacyPairSample(), time * 1e-9);
        }

        // The consumer must continue servicing an asynchronous backend during
        // loss/stop. No fresh admission until removal and neutral are confirmed.
        internal bool Drain(double now)
        {
            if (!draining) return true;
            mapper.Tick(false, false, generation, new LegacyPairSample(), now);
            if (!mapper.Complete) return false;
            if (!mapper.ReleaseObserved || pad == null || !pad.CleanupConfirmed)
                Refusal = "unconfirmed_release";
            mapper = null;
            pad = null;
            draining = false;
            return true;
        }
    }
}
