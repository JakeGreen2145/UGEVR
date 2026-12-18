using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using Valve.VR;

internal sealed record ProbeOptions(bool Controllers, uint? ExpectedScenePid, bool ControllerWindow = false, long? ExpectedProcessStartUtcTicks = null, bool HeadPose = false, bool TimingHistory = false, bool TimingWindow = false, bool ShortPulse = false)
{
    public static ProbeOptions Parse(string[] args)
    {
        if (args.Length == 1 && args[0] == "--timing-window")
            return new ProbeOptions(false, null, TimingHistory: true, TimingWindow: true);
        if (args.Length == 1 && args[0] == "--timing-history")
            return new ProbeOptions(false, null, TimingHistory: true);
        bool controllers = false;
        bool window = false;
        bool head = false;
        bool shortPulse = false;
        long? start = null;
        uint? expectedPid = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--controllers" && !controllers) controllers = true;
            else if (args[i] == "--controller-window" && !window) window = true;
            else if (args[i] == "--short-pulse" && !shortPulse) shortPulse = true;
            else if (args[i] == "--head-pose" && !head) head = true;
            else if (args[i] == "--expected-process-start-utc-ticks" && start == null && ++i < args.Length)
            {
                string value = args[i];
                foreach (char c in value)
                    if (c < '0' || c > '9') throw new ArgumentException("Process start ticks must be positive UTC DateTime ticks.");
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
                    throw new ArgumentException("Process start ticks must be positive UTC DateTime ticks.");
                start = ticks;
            }
            else if (args[i] == "--expected-scene-pid" && expectedPid == null && ++i < args.Length)
            {
                string value = args[i];
                foreach (char c in value)
                    if (c < '0' || c > '9') throw new ArgumentException("Expected scene PID must be positive uint decimal.");
                if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint pid) || pid == 0)
                    throw new ArgumentException("Expected scene PID must be positive uint decimal.");
                expectedPid = pid;
            }
            else throw new ArgumentException("Unknown, duplicate or incomplete probe option.");
        }
        if ((controllers && window) || (controllers || window) != expectedPid.HasValue || window != start.HasValue || (head && !window) || (shortPulse && (!window || head)))
            throw new ArgumentException("Select --controllers with a PID, or --controller-window with a PID and process start UTC ticks.");
        return new ProbeOptions(controllers, expectedPid, window, start, head, ShortPulse: shortPulse);
    }
}

internal sealed record StringProperty(string Value, string Error);
internal sealed record Int32Property(int? Value, string Error);
internal interface IControllerReadback
{
    uint? SceneFocusProcess();
    bool IsInputAvailable();
    TrackedDevicePose_t[] Poses();
    ETrackedDeviceClass DeviceClass(uint index);
    ETrackedControllerRole Role(uint index);
    bool ControllerState(uint index, ref VRControllerState_t state, uint size);
    StringProperty Property(uint index, ETrackedDeviceProperty property);
    Int32Property IntProperty(uint index, ETrackedDeviceProperty property);
}

internal sealed class OpenVrControllerReadback(CVRSystem system, CVRCompositor compositor) : IControllerReadback
{
    public uint? SceneFocusProcess() => compositor?.GetCurrentSceneFocusProcess();
    public bool IsInputAvailable() => system.IsInputAvailable();
    public TrackedDevicePose_t[] Poses()
    {
        var poses = new TrackedDevicePose_t[ControllerProbe.DeviceLimit];
        system.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        return poses;
    }
    public ETrackedDeviceClass DeviceClass(uint index) => system.GetTrackedDeviceClass(index);
    public ETrackedControllerRole Role(uint index) => system.GetControllerRoleForTrackedDeviceIndex(index);
    public bool ControllerState(uint index, ref VRControllerState_t state, uint size) => system.GetControllerState(index, ref state, size);
    public Int32Property IntProperty(uint index, ETrackedDeviceProperty property)
    {
        var error = ETrackedPropertyError.TrackedProp_Success;
        int value = system.GetInt32TrackedDeviceProperty(index, property, ref error);
        // Preserve raw successful values, including future or unknown enum integers.
        return new Int32Property(error == ETrackedPropertyError.TrackedProp_Success ? value : null, error.ToString());
    }
    public StringProperty Property(uint index, ETrackedDeviceProperty property)
    {
        const uint capacity = 256;
        var text = new StringBuilder((int)capacity);
        var error = ETrackedPropertyError.TrackedProp_Success;
        uint required = system.GetStringTrackedDeviceProperty(index, property, text, capacity, ref error);
        // Do not retry an oversized identity with an unbounded allocation.
        if (error != ETrackedPropertyError.TrackedProp_Success || required > capacity)
            return new StringProperty(null, error == ETrackedPropertyError.TrackedProp_Success ? "buffer_limit" : error.ToString());
        return new StringProperty(text.ToString(), error.ToString());
    }
}

internal sealed record ControllerSample(uint DeviceIndex, string DeviceClass, string Role,
    StringProperty Model, StringProperty Serial, bool StateAvailable, uint? Packet,
    string Pressed, string Touched, float?[][] Axes, bool Connected, bool PoseValid,
    string TrackingResult, float?[] Transform, Int32Property Axis0Type, Int32Property Axis1Type,
    Int32Property Axis2Type, Int32Property Axis3Type, Int32Property Axis4Type);
internal sealed record ControllerSnapshot(DateTime Timestamp, string Status, uint ExpectedScenePid,
    uint? FocusProcessBefore, uint? FocusProcessAfter, bool? InputAvailable, uint ControllerStateSize,
    int DeviceLimit, string ProcessIdentity, string InputReceipt, ControllerSample[] Controllers)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeadPoseSample HeadPose { get; init; }
}
internal sealed record HeadPoseSample(uint DeviceIndex, string DeviceClass, bool? Connected, bool? PoseValid,
    string TrackingResult, float?[] Transform, string Status);

internal static class ControllerProbe
{
    public static readonly int DeviceLimit = Math.Min(64, (int)OpenVR.k_unMaxTrackedDeviceCount);
    public static readonly uint StateSize = checked((uint)Marshal.SizeOf<VRControllerState_t>());

    public static ControllerSnapshot CaptureOneShot(IControllerReadback source, uint expectedPid, IWindowClock clock)
    {
        // A newly connected legacy client can report neutral on its first poll
        // even during a held trigger. Never merge samples or wait for a press.
        var initial = Capture(source, expectedPid);
        if (initial.Status != "observed") return initial;
        clock.Sleep(.12);
        return Capture(source, expectedPid);
    }

    public static ControllerSnapshot Capture(IControllerReadback source, uint expectedPid, bool headPose = false)
    {
        if (expectedPid == 0) throw new ArgumentOutOfRangeException(nameof(expectedPid));
        uint? before = source.SceneFocusProcess();
        ControllerSnapshot Result(string status, uint? after, bool? input, ControllerSample[] samples) =>
            new(DateTime.UtcNow, status, expectedPid, before, after, input, StateSize, DeviceLimit,
                "not_verified_pid_only", "unknown", samples);
        if (before != expectedPid) return Result("scene_focus_mismatch", before, null, Array.Empty<ControllerSample>());

        bool inputAvailable = source.IsInputAvailable();
        var poses = source.Poses();
        HeadPoseSample head = null;
        if (headPose)
        {
            const uint index = OpenVR.k_unTrackedDeviceIndex_Hmd;
            var deviceClass = source.DeviceClass(index);
            if (deviceClass != ETrackedDeviceClass.HMD)
                head = new(index, deviceClass.ToString(), null, null, null, null, "device_class_mismatch");
            else if (poses == null || poses.Length <= index)
                head = new(index, deviceClass.ToString(), null, null, null, null, "pose_unavailable");
            else
            {
                var pose = poses[index];
                var transform = Matrix(pose.mDeviceToAbsoluteTracking);
                string status = Array.Exists(transform, value => !value.HasValue) ? "nonfinite_pose" :
                    !pose.bDeviceIsConnected || !pose.bPoseIsValid ? "pose_unavailable" : "observed";
                head = new(index, deviceClass.ToString(), pose.bDeviceIsConnected, pose.bPoseIsValid,
                    pose.eTrackingResult.ToString(), transform, status);
            }
        }
        var controllers = new List<ControllerSample>();
        for (uint index = 0; index < DeviceLimit; index++)
        {
            if (source.DeviceClass(index) != ETrackedDeviceClass.Controller) continue;
            var state = new VRControllerState_t();
            bool available = source.ControllerState(index, ref state, StateSize);
            var pose = poses[index];
            controllers.Add(new ControllerSample(index, ETrackedDeviceClass.Controller.ToString(), source.Role(index).ToString(),
                source.Property(index, ETrackedDeviceProperty.Prop_ModelNumber_String),
                source.Property(index, ETrackedDeviceProperty.Prop_SerialNumber_String), available,
                available ? state.unPacketNum : null,
                available ? state.ulButtonPressed.ToString(CultureInfo.InvariantCulture) : null,
                available ? state.ulButtonTouched.ToString(CultureInfo.InvariantCulture) : null,
                available ? new[] { Axis(state.rAxis0), Axis(state.rAxis1), Axis(state.rAxis2), Axis(state.rAxis3), Axis(state.rAxis4) } : null,
                pose.bDeviceIsConnected, pose.bPoseIsValid, pose.eTrackingResult.ToString(), Matrix(pose.mDeviceToAbsoluteTracking),
                source.IntProperty(index, ETrackedDeviceProperty.Prop_Axis0Type_Int32),
                source.IntProperty(index, ETrackedDeviceProperty.Prop_Axis1Type_Int32),
                source.IntProperty(index, ETrackedDeviceProperty.Prop_Axis2Type_Int32),
                source.IntProperty(index, ETrackedDeviceProperty.Prop_Axis3Type_Int32),
                source.IntProperty(index, ETrackedDeviceProperty.Prop_Axis4Type_Int32)));
        }
        uint? after = source.SceneFocusProcess();
        // Discard potentially mixed-consumer samples if scene focus changed during the read.
        if (after != expectedPid) return Result("scene_focus_changed", after, inputAvailable, Array.Empty<ControllerSample>());
        return Result("observed", after, inputAvailable, controllers.ToArray()) with { HeadPose = head };
    }
    static float? Finite(float value) => float.IsFinite(value) ? value : null;
    static float?[] Axis(VRControllerAxis_t value) => new[] { Finite(value.x), Finite(value.y) };
    static float?[] Matrix(HmdMatrix34_t value) => new[] { Finite(value.m0), Finite(value.m1), Finite(value.m2), Finite(value.m3), Finite(value.m4), Finite(value.m5), Finite(value.m6), Finite(value.m7), Finite(value.m8), Finite(value.m9), Finite(value.m10), Finite(value.m11) };
}
