using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    public struct V5NativeActionSample
    {
        public ulong TimestampNs;
        public uint LeftConnected;
        public float LeftX;
        public float LeftY;
        public float LeftTrigger;
        public float LeftSqueeze;
        public uint LeftButtons;
        public uint RightConnected;
        public float RightX;
        public float RightY;
        public float RightTrigger;
        public float RightSqueeze;
        public uint RightButtons;
    }

    public interface IV5ActionMailboxTransport
    {
        // Returns 1 when a live controller sample is populated, 0 when the route
        // is active but unfocused/no sample yet, or < 0 when unavailable/refused.
        int ReadActions(out V5NativeActionSample sample);
    }

    // Zero-allocation fail-closed managed reader contract for a future/external
    // UgevrV5Transport::V5ReadActions provider (or test transport). The current
    // in-repo V5RenderTransport.cpp is render-only and does not export
    // V5ReadActions yet, so ProbeAvailable() fails closed cleanly until a
    // native V5 action provider is added.
    public sealed class V5TransportControllerSnapshotReader : IV5ControllerSnapshotReader
    {
        private readonly IV5ActionMailboxTransport transport;
        private bool unavailable;

        public V5TransportControllerSnapshotReader()
            : this(PInvokeTransport.Instance)
        {
        }

        public V5TransportControllerSnapshotReader(IV5ActionMailboxTransport customTransport)
        {
            transport = customTransport ?? PInvokeTransport.Instance;
            unavailable = false;
        }

        public bool ProbeAvailable()
        {
            if (unavailable) return false;
            try
            {
                V5NativeActionSample probe;
                int status = transport.ReadActions(out probe);
                if (status < 0)
                {
                    unavailable = true;
                    return false;
                }
                return true;
            }
            catch (DllNotFoundException) { unavailable = true; return false; }
            catch (EntryPointNotFoundException) { unavailable = true; return false; }
            catch (BadImageFormatException) { unavailable = true; return false; }
        }

        public bool TryReadSnapshot(out V5ControllerSnapshot snapshot)
        {
            snapshot = default(V5ControllerSnapshot);
            if (unavailable) return false;
            try
            {
                V5NativeActionSample sample;
                int status = transport.ReadActions(out sample);
                if (status < 0)
                {
                    unavailable = true;
                    return false;
                }
                if (status == 0) return false;

                snapshot.Valid = (sample.LeftConnected != 0u) || (sample.RightConnected != 0u);
                snapshot.TimestampNs = sample.TimestampNs;
                snapshot.Left.Connected = sample.LeftConnected != 0u;
                snapshot.Left.ThumbstickX = sample.LeftX;
                snapshot.Left.ThumbstickY = sample.LeftY;
                snapshot.Left.Trigger = sample.LeftTrigger;
                snapshot.Left.Squeeze = sample.LeftSqueeze;
                snapshot.Left.Buttons = sample.LeftButtons;
                snapshot.Right.Connected = sample.RightConnected != 0u;
                snapshot.Right.ThumbstickX = sample.RightX;
                snapshot.Right.ThumbstickY = sample.RightY;
                snapshot.Right.Trigger = sample.RightTrigger;
                snapshot.Right.Squeeze = sample.RightSqueeze;
                snapshot.Right.Buttons = sample.RightButtons;
                return snapshot.Valid;
            }
            catch (DllNotFoundException) { unavailable = true; return false; }
            catch (EntryPointNotFoundException) { unavailable = true; return false; }
            catch (BadImageFormatException) { unavailable = true; return false; }
        }

        private sealed class PInvokeTransport : IV5ActionMailboxTransport
        {
            public static readonly PInvokeTransport Instance = new PInvokeTransport();

            [DllImport("UgevrV5Transport", CallingConvention = CallingConvention.Cdecl)]
            private static extern int V5ReadActions(out V5NativeActionSample sample);

            public int ReadActions(out V5NativeActionSample sample)
            {
                return V5ReadActions(out sample);
            }
        }
    }

    public enum NativeInputRouteKind
    {
        OpenVr = 0,
        OpenXr = 1,
        V5Mono = 2,
    }

    // Enforces route isolation so OpenVR native input initialization on OnEnable()
    // can never bypass OpenXR or V5 Mono startup guards.
    public static class NativeInputRouteGuard
    {
        public static bool AllowsOpenVrInput(bool openXrOrV5Requested)
        {
            return !openXrOrV5Requested;
        }

        public static bool AllowsOpenVrInput(NativeInputRouteKind route)
        {
            return route == NativeInputRouteKind.OpenVr;
        }

        public static NativeInputRuntimeHost TryResumeOpenVrHost(
            NativeInputRouteKind activeRoute,
            NativeInputRoutingConfig routing,
            INativeInputControllerSource openVrSource,
            INativeInputAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!routing.Enabled || !AllowsOpenVrInput(activeRoute) || openVrSource == null)
                return null;
            var bridge = new NativeInputCoordinatorBridge(true, customTransport);
            var host = new NativeInputRuntimeHost(routing, bridge, openVrSource, logInfo, logWarning);
            return host.Start() ? host : null;
        }
    }

    public struct V5ControllerSnapshot
    {
        public ulong TimestampNs;
        public OpenXrHandSnapshot Left;
        public OpenXrHandSnapshot Right;
        public bool Valid;
    }

    // Zero-allocation snapshot reader interface for V5 Mono controller sources.
    public interface IV5ControllerSnapshotReader
    {
        bool TryReadSnapshot(out V5ControllerSnapshot snapshot);
    }

    // Zero-allocation V5 Mono controller state sampler and opt-in startup gate
    // for NativeInputRuntimeHost, completing routing coverage across OpenVR,
    // OpenXR, and V5 Mono.
    public sealed class NativeInputV5ControllerSource : INativeInputControllerSource
    {
        private readonly IV5ControllerSnapshotReader reader;
        private V5ControllerSnapshot latest;

        public NativeInputV5ControllerSource(IV5ControllerSnapshotReader snapshotReader)
        {
            reader = snapshotReader;
        }

        public bool HasReader { get { return reader != null; } }

        // Shared startup gate used by Injector.V5.cs: refuses activation with an
        // explicit diagnostic if routing is opted-in without an available V5
        // controller input source, preventing a silent no-input "enabled" state.
        public static NativeInputRuntimeHost TryStartHost(
            NativeInputRoutingConfig routing,
            NativeInputV5ControllerSource source,
            INativeInputAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!routing.Enabled) return null;
            if (source == null || !source.HasReader)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_DISABLED reason=missing_v5_controller_source profile=" +
                        routing.Profile + " prerequisite=v5_controller_source");
                }
                return null;
            }
            var bridge = new NativeInputCoordinatorBridge(true, customTransport);
            var host = new NativeInputRuntimeHost(routing, bridge, source, logInfo, logWarning);
            if (!host.Start())
            {
                return null;
            }
            return host;
        }

        public void Clear()
        {
            latest = default(V5ControllerSnapshot);
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            if (reader == null || !reader.TryReadSnapshot(out latest) ||
                !latest.Valid || (!latest.Left.Connected && !latest.Right.Connected))
            {
                pair.Left = default(NativeInputHandState);
                pair.Right = default(NativeInputHandState);
                return false;
            }

            pair.TimestampNs = latest.TimestampNs;
            CopyHand(ref latest.Left, out pair.Left);
            CopyHand(ref latest.Right, out pair.Right);
            return true;
        }

        private static void CopyHand(ref OpenXrHandSnapshot src, out NativeInputHandState dst)
        {
            dst = default(NativeInputHandState);
            if (!src.Connected) return;
            dst.Connected = 1u;
            dst.ThumbstickX = SanitizeAxis(src.ThumbstickX, -1.0f, 1.0f);
            dst.ThumbstickY = SanitizeAxis(src.ThumbstickY, -1.0f, 1.0f);
            dst.Trigger = SanitizeAxis(src.Trigger, 0.0f, 1.0f);
            dst.Grip = SanitizeAxis(src.Squeeze, 0.0f, 1.0f);
            dst.Buttons = src.Buttons;
        }

        private static float SanitizeAxis(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return 0.0f;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
