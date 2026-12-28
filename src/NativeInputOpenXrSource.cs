namespace Ugevr
{
    public struct OpenXrHandSnapshot
    {
        public bool Connected;
        public float ThumbstickX;
        public float ThumbstickY;
        public float Trigger;
        public float Squeeze;
        public uint Buttons;

        internal OpenXrHandSnapshot(bool connected, float x, float y, float trigger, float squeeze, uint buttons)
        {
            Connected = connected;
            ThumbstickX = x;
            ThumbstickY = y;
            Trigger = trigger;
            Squeeze = squeeze;
            Buttons = buttons;
        }

        internal NativeInputHandState ToNative(bool valid)
        {
            return valid && Connected
                ? NativeInputHandState.FromConnectedHand(ThumbstickX, ThumbstickY, Trigger, Squeeze, Buttons)
                : default(NativeInputHandState);
        }
    }

    public struct OpenXrControllerSnapshot
    {
        public ulong TimestampNs;
        public OpenXrHandSnapshot Left;
        public OpenXrHandSnapshot Right;
        public bool Valid;
    }

    // Zero-allocation OpenXR controller state sampler for NativeInputRuntimeHost.
    // Mirrors OpenVrNativeInputControllerSource for the Built-in OpenXR pump.
    public sealed class OpenXrNativeInputControllerSource : INativeInputControllerSource
    {
        private OpenXrControllerSnapshot latest;

        public void Clear()
        {
            latest = default(OpenXrControllerSnapshot);
        }

        public void UpdateSnapshot(ref OpenXrControllerSnapshot snapshot)
        {
            latest = snapshot;
        }

        public void UpdateFromActionValues(
            bool valid,
            long displayTimeNs,
            bool leftConnected,
            float leftX,
            float leftY,
            float leftTrigger,
            float leftSqueeze,
            uint leftPrimary,
            bool rightConnected,
            float rightX,
            float rightY,
            float rightTrigger,
            float rightSqueeze,
            uint rightPrimary)
        {
            latest.Valid = valid;
            latest.TimestampNs = displayTimeNs > 0L ? (ulong)displayTimeNs : 0UL;
            latest.Left = new OpenXrHandSnapshot(leftConnected, leftX, leftY, leftTrigger, leftSqueeze,
                leftPrimary != 0u ? (uint)NativeInputHandButtons.Primary : 0u);
            latest.Right = new OpenXrHandSnapshot(rightConnected, rightX, rightY, rightTrigger, rightSqueeze,
                rightPrimary != 0u ? (uint)NativeInputHandButtons.Primary : 0u);
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            return pair.Publish(latest.TimestampNs, latest.Left.ToNative(latest.Valid), latest.Right.ToNative(latest.Valid));
        }
    }
}
