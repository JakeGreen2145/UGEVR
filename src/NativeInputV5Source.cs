using System;

namespace Ugevr
{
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
