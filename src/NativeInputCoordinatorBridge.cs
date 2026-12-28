using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    public enum NativeInputRoutingProfile : uint
    {
        Disabled = 0,
        GamepadFirst = 1,
        KeyboardMouseOnly = 2,
        HybridAll = 3,
    }

    [Flags]
    public enum NativeInputHandButtons : uint
    {
        None = 0u,
        Primary = 1u << 0,
        Secondary = 1u << 1,
        ThumbstickClick = 1u << 2,
        Menu = 1u << 3,
    }

    [Flags]
    public enum NativeInputSixDofFlags : uint
    {
        None = 0u,
        LeftHandAttached = 1u << 0,
        RightHandAttached = 1u << 1,
        ManagedLeftTrigger = 1u << 2,
        ManagedRightTrigger = 1u << 3,
        ManagedLeftGrip = 1u << 4,
        ManagedRightGrip = 1u << 5,
        UiPointerActive = 1u << 6,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeInputHandState
    {
        public uint Connected;
        public float ThumbstickX;
        public float ThumbstickY;
        public float Trigger;
        public float Grip;
        public uint Buttons;
        public uint Reserved0;
        public uint Reserved1;

        internal static NativeInputHandState FromConnectedHand(float x, float y, float trigger, float grip, uint buttons)
        {
            return new NativeInputHandState
            {
                Connected = 1u,
                ThumbstickX = ClampAxis(x, -1f),
                ThumbstickY = ClampAxis(y, -1f),
                Trigger = ClampAxis(trigger, 0f),
                Grip = ClampAxis(grip, 0f),
                Buttons = buttons,
            };
        }

        private static float ClampAxis(float value, float min)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return 0f;
            return value < min ? min : value > 1f ? 1f : value;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeInputControllerPair
    {
        public uint StructSize;
        public uint AbiVersion;
        public ulong TimestampNs;
        public NativeInputHandState Left;
        public NativeInputHandState Right;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeInputSixDofOwnership
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeInputDiagnostics
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint Profile;
        public uint ActiveXInputSuppressionMask;
        public uint ActiveRawInputSuppressionMask;
        public uint HapticsActive;
        public float HapticsLeftAmplitude;
        public float HapticsRightAmplitude;
        public ulong PendingRawInputEvents;
        public ulong HapticsSequence;
    }

    public interface INativeInputAbiTransport
    {
        int SetRoutingProfile(uint abiVersion, uint profile);
        int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership);
        int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds);
        int BeginUnityFrame(uint abiVersion, float deltaSeconds);
        int ReadDiagnostics(ref NativeInputDiagnostics diagnostics);
        void Reset();
    }

    // Opt-in, fail-closed managed P/Invoke wrapper for UniversalNativeInputAbi.
    // Disabled by default unless UGEVR_NATIVE_INPUT_COORDINATOR=1 or explicitly enabled.
    public sealed class NativeInputCoordinatorBridge
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_INPUT_COORDINATOR";
        public const uint AbiVersion = 1u;

        private static readonly uint ControllerPairSize = (uint)Marshal.SizeOf(typeof(NativeInputControllerPair));
        private static readonly uint SixDofOwnershipSize = (uint)Marshal.SizeOf(typeof(NativeInputSixDofOwnership));
        private static readonly uint DiagnosticsSize = (uint)Marshal.SizeOf(typeof(NativeInputDiagnostics));

        private readonly INativeInputAbiTransport transport;
        private readonly bool useDirectPInvoke;
        private bool enabled;
        private bool unavailable;
        private int lastStatus;

        public NativeInputCoordinatorBridge()
            : this(IsEnvOptInEnabled(), PInvokeTransport.Instance)
        {
        }

        public NativeInputCoordinatorBridge(bool optInEnabled, INativeInputAbiTransport customTransport)
        {
            enabled = optInEnabled;
            transport = customTransport ?? PInvokeTransport.Instance;
            useDirectPInvoke = ReferenceEquals(transport, PInvokeTransport.Instance);
            unavailable = false;
            lastStatus = 0;
        }

        public static bool IsEnvOptInEnabled() => Environment.GetEnvironmentVariable(OptInEnvironmentKey) == "1";

        public bool Enabled { get { return enabled; } }
        public bool Available { get { return enabled && !unavailable; } }
        public int LastStatus { get { return lastStatus; } }

        public bool SetRoutingProfile(NativeInputRoutingProfile profile)
        {
            if (!Available) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrInput_SetRoutingProfile(AbiVersion, (uint)profile)
                    : transport.SetRoutingProfile(AbiVersion, (uint)profile);
                return lastStatus == 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool SetSixDofOwnership(NativeInputSixDofFlags flags)
        {
            if (!Available) return false;
            var payload = new NativeInputSixDofOwnership
            {
                StructSize = SixDofOwnershipSize,
                AbiVersion = AbiVersion,
                Flags = (uint)flags,
                Reserved = 0u,
            };
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrInput_SetSixDofOwnership(ref payload)
                    : transport.SetSixDofOwnership(ref payload);
                return lastStatus == 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool UpdateVrControllers(ref NativeInputControllerPair pair, float deltaSeconds)
        {
            if (!Available) return false;
            pair.StructSize = ControllerPairSize;
            pair.AbiVersion = AbiVersion;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrInput_UpdateVrControllers(ref pair, deltaSeconds)
                    : transport.UpdateVrControllers(ref pair, deltaSeconds);
                return lastStatus == 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool BeginUnityFrame(float deltaSeconds)
        {
            if (!Available) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrInput_BeginUnityFrame(AbiVersion, deltaSeconds)
                    : transport.BeginUnityFrame(AbiVersion, deltaSeconds);
                return lastStatus == 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool TryReadDiagnostics(out NativeInputDiagnostics diagnostics)
        {
            diagnostics = new NativeInputDiagnostics
            {
                StructSize = DiagnosticsSize,
                AbiVersion = AbiVersion,
            };
            if (!Available) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrInput_ReadDiagnostics(ref diagnostics)
                    : transport.ReadDiagnostics(ref diagnostics);
                return lastStatus == 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public void Reset()
        {
            if (!enabled) return;
            try
            {
                if (useDirectPInvoke)
                    PInvokeTransport.UgevrInput_Reset();
                else
                    transport.Reset();
                if (!unavailable) lastStatus = 0;
            }
            catch (DllNotFoundException) { MarkUnavailable(); }
            catch (EntryPointNotFoundException) { MarkUnavailable(); }
            catch (BadImageFormatException) { MarkUnavailable(); }
        }

        private void MarkUnavailable()
        {
            unavailable = true;
            lastStatus = -5;
        }

        private sealed class PInvokeTransport : INativeInputAbiTransport
        {
            public static readonly PInvokeTransport Instance = new PInvokeTransport();
#if UGEVR_V5_MONO
            private const string DllName = "UgevrV5Transport";
#else
            private const string DllName = "UnityVRRenderBridge";
#endif

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrInput_SetRoutingProfile(uint abiVersion, uint profile);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrInput_SetSixDofOwnership(ref NativeInputSixDofOwnership ownership);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrInput_UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrInput_BeginUnityFrame(uint abiVersion, float deltaSeconds);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrInput_ReadDiagnostics(ref NativeInputDiagnostics diagnostics);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern void UgevrInput_Reset();

            public int SetRoutingProfile(uint abiVersion, uint profile) { return UgevrInput_SetRoutingProfile(abiVersion, profile); }
            public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return UgevrInput_SetSixDofOwnership(ref ownership); }
            public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return UgevrInput_UpdateVrControllers(ref state, deltaSeconds); }
            public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return UgevrInput_BeginUnityFrame(abiVersion, deltaSeconds); }
            public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics) { return UgevrInput_ReadDiagnostics(ref diagnostics); }
            public void Reset() { UgevrInput_Reset(); }
        }
    }
}
