using System;

namespace Ugevr
{
    public enum NativeInputSixDofPreset : uint
    {
        None = 0u,
        UiPointerOnly = 1u,
        RightHandWeapon = 2u,
        LeftHandWeapon = 3u,
        DualWield = 4u,
    }

    // Zero-allocation VR controller haptics output sink.
    public interface INativeInputHapticsSink
    {
        void EmitPulse(bool rightHand, float amplitude, float durationSeconds, float frequencyHz);
        void StopAll();
    }

    internal interface IHandStop
    {
        bool StopHand(bool right);
    }

    // Opt-in, fail-closed, net35-compatible haptics feedback router and 6DOF
    // ownership profile switcher on top of NativeInputCoordinatorBridge.
    // Disabled by default (UGEVR_NATIVE_INPUT_HAPTICS=1): performs zero P/Invokes,
    // zero sink calls, and 0 B allocations when disabled, and 0 B steady-state
    // allocations when active.
    public sealed class NativeInputHapticsRouter
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_INPUT_HAPTICS";
        private const float DefaultPulseDurationSeconds = 0.02f;
        private const float DefaultPulseFrequencyHz = 160.0f;
        private const float DefaultMinAmplitudeThreshold = 0.02f;

        private readonly bool enabled;
        private readonly INativeInputHapticsSink sink;
        private readonly float pulseDurationSeconds;
        private readonly float pulseFrequencyHz;
        private readonly float minAmplitudeThreshold;

        private NativeInputSixDofPreset currentPreset;
        private bool uiPointerActive;
        private NativeInputSixDofFlags effectiveSixDofFlags;
        private ulong lastHapticsSequence;
        private bool sequenceSeen, leftActive, rightActive;
        private bool sinkStopped;
        private ulong pulsesEmitted;

        public NativeInputHapticsRouter(INativeInputHapticsSink hapticsSink)
            : this(IsEnvOptInEnabled(), hapticsSink, DefaultPulseDurationSeconds, DefaultPulseFrequencyHz, DefaultMinAmplitudeThreshold)
        {
        }

        public NativeInputHapticsRouter(
            bool optInEnabled,
            INativeInputHapticsSink hapticsSink,
            float durationSeconds = DefaultPulseDurationSeconds,
            float frequencyHz = DefaultPulseFrequencyHz,
            float minAmplitude = DefaultMinAmplitudeThreshold)
        {
            enabled = optInEnabled;
            sink = hapticsSink;
            pulseDurationSeconds = Clamp(durationSeconds, 0.005f, 0.25f, DefaultPulseDurationSeconds);
            pulseFrequencyHz = Clamp(frequencyHz, 20.0f, 320.0f, DefaultPulseFrequencyHz);
            minAmplitudeThreshold = Clamp(minAmplitude, 0.0f, 1.0f, DefaultMinAmplitudeThreshold);
            currentPreset = NativeInputSixDofPreset.None;
            uiPointerActive = false;
            effectiveSixDofFlags = NativeInputSixDofFlags.None;
            lastHapticsSequence = 0UL;
            sinkStopped = true;
            pulsesEmitted = 0UL;
        }

        public static bool IsEnvOptInEnabled() => Environment.GetEnvironmentVariable(OptInEnvironmentKey) == "1";

        public static NativeInputSixDofFlags ResolveFlags(NativeInputSixDofPreset preset, bool uiPointer)
        {
            NativeInputSixDofFlags flags = NativeInputSixDofFlags.None;
            switch (preset)
            {
                case NativeInputSixDofPreset.UiPointerOnly:
                    flags = NativeInputSixDofFlags.UiPointerActive;
                    break;
                case NativeInputSixDofPreset.RightHandWeapon:
                    flags = NativeInputSixDofFlags.RightHandAttached |
                            NativeInputSixDofFlags.ManagedRightTrigger |
                            NativeInputSixDofFlags.ManagedRightGrip;
                    break;
                case NativeInputSixDofPreset.LeftHandWeapon:
                    flags = NativeInputSixDofFlags.LeftHandAttached |
                            NativeInputSixDofFlags.ManagedLeftTrigger |
                            NativeInputSixDofFlags.ManagedLeftGrip;
                    break;
                case NativeInputSixDofPreset.DualWield:
                    flags = NativeInputSixDofFlags.LeftHandAttached |
                            NativeInputSixDofFlags.RightHandAttached |
                            NativeInputSixDofFlags.ManagedLeftTrigger |
                            NativeInputSixDofFlags.ManagedRightTrigger |
                            NativeInputSixDofFlags.ManagedLeftGrip |
                            NativeInputSixDofFlags.ManagedRightGrip;
                    break;
                default:
                    flags = NativeInputSixDofFlags.None;
                    break;
            }
            if (uiPointer)
            {
                flags |= NativeInputSixDofFlags.UiPointerActive;
            }
            return flags;
        }

        public bool Enabled { get { return enabled; } }
        public NativeInputSixDofPreset CurrentPreset { get { return currentPreset; } }
        public bool UiPointerActive { get { return uiPointerActive; } }
        public NativeInputSixDofFlags EffectiveSixDofFlags { get { return effectiveSixDofFlags; } }
        public ulong LastHapticsSequence { get { return lastHapticsSequence; } }
        public ulong PulsesEmitted { get { return pulsesEmitted; } }

        public void SetSixDofPreset(NativeInputSixDofPreset preset)
        {
            if (currentPreset == preset) return;
            currentPreset = preset;
            effectiveSixDofFlags = ResolveFlags(currentPreset, uiPointerActive);
        }

        public void SetUiPointerActive(bool active)
        {
            if (uiPointerActive == active) return;
            uiPointerActive = active;
            effectiveSixDofFlags = ResolveFlags(currentPreset, uiPointerActive);
        }

        // Switches routing profile and synchronizes 6DOF ownership flags on the bridge.
        // Switching to Disabled updates native routing & 6DOF ownership even if Stop() throws.
        public bool ApplyProfileSwitch(NativeInputCoordinatorBridge bridge, NativeInputRoutingProfile profile)
        {
            if (profile == NativeInputRoutingProfile.Disabled)
            {
                currentPreset = NativeInputSixDofPreset.None;
                uiPointerActive = false;
                effectiveSixDofFlags = NativeInputSixDofFlags.None;
                bool disabledOk = bridge != null && bridge.Available &&
                    bridge.SetRoutingProfile(NativeInputRoutingProfile.Disabled) &&
                    bridge.SetSixDofOwnership(NativeInputSixDofFlags.None);
                Stop();
                return disabledOk;
            }

            if (bridge == null || !bridge.Available) return false;
            if (!bridge.SetRoutingProfile(profile))
            {
                Stop();
                return false;
            }
            if (!bridge.SetSixDofOwnership(effectiveSixDofFlags))
            {
                Stop();
                return false;
            }
            return true;
        }

        // Zero-allocation steady-state haptics poll and dispatch.
        // Performs zero P/Invokes and zero sink calls when disabled.
        // Stops active rumble immediately on focus loss, disconnect, or bridge fault.
        public bool PollAndDispatch(NativeInputCoordinatorBridge bridge, bool vrActiveAndFocused)
        {
            return PollAndDispatch(bridge, vrActiveAndFocused, true, true);
        }

        internal bool PollAndDispatch(NativeInputCoordinatorBridge bridge, bool vrActiveAndFocused,
            bool leftOwned, bool rightOwned)
        {
            if (!enabled) return false;

            if (!vrActiveAndFocused || bridge == null || !bridge.Available)
            {
                Stop();
                return false;
            }

            NativeInputDiagnostics diag;
            if (!bridge.TryReadDiagnostics(out diag))
            {
                Stop();
                return false;
            }

            if (diag.HapticsActive == 0u)
            {
                lastHapticsSequence = diag.HapticsSequence;
                Stop();
                return false;
            }

            float leftAmp = SanitizeAmplitude(diag.HapticsLeftAmplitude);
            float rightAmp = SanitizeAmplitude(diag.HapticsRightAmplitude);
            bool hasLeft = leftOwned && leftAmp > 0 && leftAmp >= minAmplitudeThreshold;
            bool hasRight = rightOwned && rightAmp > 0 && rightAmp >= minAmplitudeThreshold;

            if (!hasLeft && !hasRight)
            {
                sequenceSeen = true;
                lastHapticsSequence = diag.HapticsSequence;
                Stop();
                return false;
            }

            if ((leftActive && !hasLeft && !StopHand(false)) || (rightActive && !hasRight && !StopHand(true)))
                throw new InvalidOperationException("Unconfirmed haptic channel stop");
            if (sequenceSeen && diag.HapticsSequence == lastHapticsSequence)
            {
                return false;
            }

            lastHapticsSequence = diag.HapticsSequence;
            sequenceSeen = true;
            leftActive = hasLeft;
            rightActive = hasRight;
            sinkStopped = false;

            if (sink != null)
            {
                if (hasLeft)
                {
                    sink.EmitPulse(false, leftAmp, pulseDurationSeconds, pulseFrequencyHz);
                    pulsesEmitted++;
                }
                if (hasRight)
                {
                    sink.EmitPulse(true, rightAmp, pulseDurationSeconds, pulseFrequencyHz);
                    pulsesEmitted++;
                }
            }
            return hasLeft || hasRight;
        }

        // Only the input host may admit commands for its current device.
        internal bool Pulse(bool right, float level, float seconds, float hz)
        {
            float amplitude = SanitizeAmplitude(level);
            if (!enabled || sink == null || amplitude <= 0 || !(seconds > 0) || float.IsInfinity(seconds)) return false;
            sinkStopped = false;
            sink.EmitPulse(right, amplitude, Clamp(seconds, .001f, .1f, .02f), Clamp(hz, 0, 320, 0));
            ++pulsesEmitted;
            return true;
        }

        internal bool StopHand(bool right)
        {
            var hand = sink as IHandStop;
            if (hand != null)
            {
                if (!hand.StopHand(right)) return false;
                if (right) rightActive = false;
                else leftActive = false;
                return true;
            }
            Stop();
            return true;
        }

        public void Stop()
        {
            if (!sinkStopped)
            {
                if (sink != null)
                {
                    sink.StopAll();
                }
                leftActive = rightActive = false;
                sinkStopped = true;
            }
        }

        private static float SanitizeAmplitude(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0.0f) return 0.0f;
            if (value > 1.0f) return 1.0f;
            return value;
        }

        private static float Clamp(float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
