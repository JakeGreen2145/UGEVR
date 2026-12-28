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

        // No sample yet (0) still establishes that the mailbox is available.
        public bool ProbeAvailable() => ReadActions(out _) >= 0;

        private int ReadActions(out V5NativeActionSample sample)
        {
            sample = default(V5NativeActionSample);
            if (unavailable) return -1;
            try
            {
                int status = transport.ReadActions(out sample);
                if (status >= 0) return status;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { }
            unavailable = true;
            return -1;
        }

        public bool TryReadSnapshot(out V5ControllerSnapshot snapshot)
        {
            snapshot = default(V5ControllerSnapshot);
            if (ReadActions(out var sample) <= 0) return false;

            snapshot.TimestampNs = sample.TimestampNs;
            snapshot.Left = new OpenXrHandSnapshot(sample.LeftConnected != 0u, sample.LeftX, sample.LeftY,
                sample.LeftTrigger, sample.LeftSqueeze, sample.LeftButtons);
            snapshot.Right = new OpenXrHandSnapshot(sample.RightConnected != 0u, sample.RightX, sample.RightY,
                sample.RightTrigger, sample.RightSqueeze, sample.RightButtons);
            snapshot.Valid = snapshot.Left.Connected || snapshot.Right.Connected;
            return snapshot.Valid;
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
            return NativeInputRuntimeHost.TryStart(routing, openVrSource, customTransport, logInfo, logWarning);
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
            return NativeInputRuntimeHost.TryStart(routing, source, customTransport, logInfo, logWarning);
        }

        public void Clear()
        {
            latest = default(V5ControllerSnapshot);
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            bool valid = reader != null && reader.TryReadSnapshot(out latest) && latest.Valid;
            return OpenXrHandSnapshot.TryCopyPair(ref pair, valid, latest.TimestampNs,
                                                  ref latest.Left, ref latest.Right);
        }
    }
}
