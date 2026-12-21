using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace Ugevr
{
    // Serialized on the owning session thread. Never installs a manifest or updates action state.
    internal sealed class OpenVrActionFeedback : IOwnedFeedbackOutput
    {
        internal enum Policy { Disabled, FiniteWithoutCancellation }
        internal enum Result { Idle, InvalidPulse, Inactive, BindingChanged, PairChanged,
                               ReplacementUnsupported, Requested, Rejected, Unconfirmed }
        internal struct Route
        {
            internal string ActionPath, SourcePath, Serial;
            internal ulong Action, Source;
            internal uint Index;

            internal Route(string actionPath, ulong action, string sourcePath, ulong source, uint index, string serial)
            {
                ActionPath = actionPath;
                Action = action;
                SourcePath = sourcePath;
                Source = source;
                Index = index;
                Serial = serial;
            }
        }
        internal struct Selection
        {
            internal Policy Mode;
            internal GamepadFeedbackContext Context;
            internal string SetPath;
            internal ulong Set;
            internal Route Left, Right;

            internal Selection(Policy mode, GamepadFeedbackContext context, string setPath, ulong set, Route left, Route right)
            {
                Mode = mode;
                Context = context;
                SetPath = setPath;
                Set = set;
                Left = left;
                Right = right;
            }
        }

        static readonly uint InputOriginInfoSize = (uint)Marshal.SizeOf(typeof(InputOriginInfo_t));
        readonly CVRInput input;
        readonly CVRSystem system;
        readonly Selection selected;
        readonly string actionOutPrefix;
        readonly Func<Selection, bool> ownsActions;
        readonly Func<GamepadFeedbackContext> current;
        readonly Func<long> clock;
        readonly long[] until = new long[2];
        readonly ulong[] originsBuffer = new ulong[OpenVR.k_unMaxActionOriginCount];
        readonly StringBuilder serialBuffer = new StringBuilder(257);
        bool retired;
        internal Result Last { get; private set; }
        internal EVRInputError? Error { get; private set; }

        internal OpenVrActionFeedback(CVRInput input, CVRSystem system, Selection selected,
            Func<Selection, bool> ownsActions, Func<GamepadFeedbackContext> current, Func<long> clock = null)
        {
            this.input = input;
            this.system = system;
            this.selected = selected;
            actionOutPrefix = selected.SetPath == null ? null : selected.SetPath + "/out/";
            this.ownsActions = ownsActions;
            this.current = current;
            this.clock = clock ?? Stopwatch.GetTimestamp;
        }

        static bool Named(string path, string prefix, uint limit)
        {
            if (path == null || path.Length <= prefix.Length || path.Length >= limit ||
                !path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            for (int i = prefix.Length; i < path.Length; i++)
            {
                char c = path[i];
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-')) return false;
            }
            return true;
        }

        bool Valid(Route route, string source)
        {
            return route.SourcePath == source && route.Source != 0 && route.Action != 0 &&
                actionOutPrefix != null && Named(route.ActionPath, actionOutPrefix, OpenVR.k_unMaxActionNameLength) &&
                route.Index != OpenVR.k_unTrackedDeviceIndex_Hmd &&
                route.Index < OpenVR.k_unMaxTrackedDeviceCount && !String.IsNullOrEmpty(route.Serial);
        }

        bool Active()
        {
            var l = selected.Left;
            var r = selected.Right;
            var expected = selected.Context;
            if (retired || input == null || system == null || ownsActions == null || current == null ||
                selected.Mode != Policy.FiniteWithoutCancellation || selected.Set == 0 ||
                !Named(selected.SetPath, "/actions/", OpenVR.k_unMaxActionSetNameLength) ||
                !Valid(l, "/user/hand/left") || !Valid(r, "/user/hand/right") ||
                l.ActionPath == r.ActionPath || l.Action == r.Action || l.Source == r.Source ||
                l.Index == r.Index || l.Serial == r.Serial ||
                !expected.Enabled || !expected.Focused || expected.InMenu || expected.DeviceId <= 0 ||
                expected.Session == 0 || expected.Source == 0 || !ownsActions(selected)) return false;
            var live = current();
            return live.Enabled && live.Focused && !live.InMenu && live.DeviceId == expected.DeviceId &&
                live.Session == expected.Session && live.Source == expected.Source;
        }

        bool Ok(EVRInputError error)
        {
            if (error == EVRInputError.None) return true;
            Error = error;
            return false;
        }

        // Preserve only the first failed predicate and route. No additional
        // OpenVR reads, handles, serials or unbounded per-pulse history.
        internal enum BindingCheck { None, SetHandle, ActionHandle, SourceHandle, OriginQuery,
                                     MissingOrigin, MultipleOrigins, OriginInfo, OriginSource, OriginIndex }
        internal BindingCheck FailedBinding { get; private set; }
        internal FeedbackHand? BindingHand { get; private set; }

        BindingCheck CheckBinding(Route route)
        {
            ulong action = 0, source = 0;
            if (!Ok(input.GetActionHandle(route.ActionPath, ref action)) || action != route.Action)
                return BindingCheck.ActionHandle;
            if (!Ok(input.GetInputSourceHandle(route.SourcePath, ref source)) || source != route.Source)
                return BindingCheck.SourceHandle;

            // Only dedicated single-origin outputs qualify. A path lookup alone cannot prove routing.
            Array.Clear(originsBuffer, 0, originsBuffer.Length);
            if (!Ok(input.GetActionOrigins(selected.Set, action, originsBuffer))) return BindingCheck.OriginQuery;
            if (originsBuffer[0] == 0) return BindingCheck.MissingOrigin;
            for (int i = 1; i < originsBuffer.Length; i++)
                if (originsBuffer[i] != 0) return BindingCheck.MultipleOrigins;
            var info = new InputOriginInfo_t();
            if (!Ok(input.GetOriginTrackedDeviceInfo(originsBuffer[0], ref info, InputOriginInfoSize)))
                return BindingCheck.OriginInfo;
            if (info.devicePath != source) return BindingCheck.OriginSource;
            if (info.trackedDeviceIndex != route.Index) return BindingCheck.OriginIndex;
            return BindingCheck.None;
        }

        bool Bound()
        {
            ulong set = 0;
            if (!Ok(input.GetActionSetHandle(selected.SetPath, ref set)) || set != selected.Set)
            {
                FailedBinding = BindingCheck.SetHandle;
                return false;
            }
            FailedBinding = CheckBinding(selected.Left);
            if (FailedBinding != BindingCheck.None) { BindingHand = FeedbackHand.Left; return false; }
            FailedBinding = CheckBinding(selected.Right);
            if (FailedBinding != BindingCheck.None) { BindingHand = FeedbackHand.Right; return false; }
            return true;
        }

        static bool EqualsString(StringBuilder builder, string expected)
        {
            if (expected == null || builder.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; ++i)
                if (builder[i] != expected[i]) return false;
            return true;
        }

        bool Connected(Route route, ETrackedControllerRole role)
        {
            uint index = route.Index;
            if (system.GetTrackedDeviceIndexForControllerRole(role) != index ||
                system.GetControllerRoleForTrackedDeviceIndex(index) != role ||
                system.GetTrackedDeviceClass(index) != ETrackedDeviceClass.Controller ||
                !system.IsTrackedDeviceConnected(index)) return false;
            serialBuffer.Length = 0;
            var error = ETrackedPropertyError.TrackedProp_Success;
            uint count = system.GetStringTrackedDeviceProperty(index, ETrackedDeviceProperty.Prop_SerialNumber_String,
                serialBuffer, 257, ref error);
            return error == ETrackedPropertyError.TrackedProp_Success && count > 1 && count <= 257 &&
                EqualsString(serialBuffer, route.Serial);
        }

        bool Retire(Result result)
        {
            retired = true;
            Last = result;
            return false;
        }

        public bool Pulse(FeedbackHand hand, float intensity, int frequencyHz, int milliseconds)
        {
            Error = null;
            FailedBinding = BindingCheck.None;
            BindingHand = null;
            Last = Result.InvalidPulse;
            if ((hand != FeedbackHand.Left && hand != FeedbackHand.Right) || !(intensity > 0 && intensity <= 1) ||
                frequencyHz != (hand == FeedbackHand.Left ? 80 : 160) || milliseconds != 100) return false;
            try
            {
                if (!Active()) return Retire(Result.Inactive);
                if (!Bound()) return Retire(Result.BindingChanged);
                if (!Connected(selected.Left, ETrackedControllerRole.LeftHand) ||
                    !Connected(selected.Right, ETrackedControllerRole.RightHand)) return Retire(Result.PairChanged);
                if (!system.IsInputAvailable()) return Retire(Result.Inactive);
                // Recheck in reverse order to catch replacement while reading the other hand.
                if (!Connected(selected.Right, ETrackedControllerRole.RightHand) ||
                    !Connected(selected.Left, ETrackedControllerRole.LeftHand)) return Retire(Result.PairChanged);
                if (!Active()) return Retire(Result.Inactive);
                int slot = (int)hand;
                if (clock() < until[slot]) { Last = Result.ReplacementUnsupported; return false; }
                var route = hand == FeedbackHand.Left ? selected.Left : selected.Right;
                // An exception can leave delivery uncertain. Never retry on that selection.
                until[slot] = long.MaxValue;
                var result = input.TriggerHapticVibrationAction(route.Action, 0f, milliseconds / 1000f,
                    frequencyHz, intensity, route.Source);
                until[slot] = checked(clock() + (Stopwatch.Frequency * milliseconds + 999) / 1000);
                if (!Ok(result)) return Retire(Result.Rejected);
                Last = Result.Requested;
                return true;
            }
            catch (Exception) { return Retire(Result.Unconfirmed); }
        }

        // No queued work. True means no outstanding software interval, never actuator confirmation.
        public bool Stop(FeedbackHand hand)
        {
            if (hand != FeedbackHand.Left && hand != FeedbackHand.Right) return false;
            try { return clock() >= until[(int)hand]; }
            catch (Exception) { return false; }
        }
    }
}
