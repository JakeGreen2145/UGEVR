using System;
using System.Threading;

namespace Ugevr
{
    // A value snapshot. Cancellation carries the last offered source identity
    // and zero controls; it is never an ordinary release edge.
    public enum OpenXRLocalPhase { Admitted, Sample, Cancelled }
    public enum OpenXRLocalMenuAction { None, Select, Pause }
    public enum OpenXRLocalSource { OpenXR, Gamepad }
    public enum OpenXRLocalConfirmSource { None, RightTrigger, SouthButton, StickDirection }
    public enum OpenXRLocalStick { None, Move, Look }
    public enum OpenXRLocalModifier { None, West, South }
    public enum OpenXRLocalDirection { None, Up, Right, Down, Left }
    public enum OpenXRLocalVectorOutput { None, Confirm, DpadUp, DpadRight, DpadDown, DpadLeft }
    public enum OpenXRLocalButtonSource
    {
        LeftPrimary, RightPrimary, LeftTriggerClick, RightTriggerClick, LeftGrip, RightGrip
    }

    [Flags]
    public enum OpenXRLocalGameButton
    {
        None = 0, South = 1, East = 2, West = 4, North = 8,
        LeftStickClick = 16, RightStickClick = 32, LeftShoulder = 64, RightShoulder = 128
    }

    public struct OpenXRLocalButtonMap
    {
        public readonly OpenXRLocalButtonSource Source;
        public readonly OpenXRLocalGameButton Button;

        public OpenXRLocalButtonMap(OpenXRLocalButtonSource source, OpenXRLocalGameButton button)
        {
            Source = source;
            Button = button;
        }
    }

    public struct OpenXRLocalEvent
    {
        internal object FeedbackSelection;
        internal ulong Offer;
        public OpenXRLocalPhase Phase;
        public OpenXRLocalSource Source;
        public int DeviceId;
        public ulong GamepadSequence;
        public ulong Generation, Frame, Epoch;
        public long DisplayTime;
        public uint Profile;
        public double MoveX, MoveY, LookX, LookY, Trigger;
        public bool West, South, East, Start;
        internal OpenXRLocalGameButton ExtraButtons;
        public OpenXRLocalGameButton GameButtons {
            get {
                return ExtraButtons | (South ? OpenXRLocalGameButton.South : OpenXRLocalGameButton.None) |
                    (East ? OpenXRLocalGameButton.East : OpenXRLocalGameButton.None) |
                    (West ? OpenXRLocalGameButton.West : OpenXRLocalGameButton.None);
            }
        }
        public OpenXRLocalMenuAction MenuAction;
        public OpenXRLocalConfirmSource ConfirmSource;
        public bool Confirm;
        public OpenXRLocalDirection Dpad;
        public bool DpadShifted;
    }

    public interface IOpenXRLocalPlayer
    {
        // Synchronous receipt on the injector thread. False refuses delivery.
        bool AcceptOpenXR(OpenXRLocalEvent input);
    }

    // One cooperative component per host. No global device or action map.
    internal sealed class OpenXRLocalDelivery
    {
        readonly Thread thread = Thread.CurrentThread;
        Binding current;
        bool dispatching, failed, closed;

        // One explicit observer, scoped to one binding. Its failure must never
        // turn an accepted player event into a refusal or block player cleanup.
        internal sealed class Observation : IDisposable
        {
            readonly Binding binding;
            readonly Action<OpenXRLocalEvent> accepted;
            readonly Action closed;

            internal Observation(Binding binding, Action<OpenXRLocalEvent> accepted, Action closed)
            {
                this.binding = binding;
                this.accepted = accepted;
                this.closed = closed;
            }

            internal void Notify(OpenXRLocalEvent input)
            {
                try { accepted(input); }
                catch { Dispose(); }
            }

            public void Dispose()
            {
                var owner = binding.Owner;
                owner.CheckThread();
                if (binding.Observer != this) return;
                binding.Observer = null;
                bool previous = owner.dispatching;
                bool wasBound = binding.Bound;
                owner.dispatching = true;
                try { closed(); }
                catch { /* Observer cleanup is isolated from player ownership. */ }
                finally {
                    owner.dispatching = previous;
                    // A final observer callback can disable the player.
                    if (!previous && wasBound && !binding.Bound) owner.Cancel(binding);
                }
            }
        }

        internal IDisposable Observe(Binding binding, Action<OpenXRLocalEvent> accepted, Action closedCallback)
        {
            CheckThread();
            if (accepted == null || closedCallback == null || dispatching || current != binding ||
                binding.DeviceId != 0 || binding.Admitted || binding.Observer != null || !binding.Eligible())
                throw new InvalidOperationException("Expected an unobserved OpenXR binding before admission");
            return binding.Observer = new Observation(binding, accepted, closedCallback);
        }

        internal sealed class Binding : IDisposable
        {
            internal Observation Observer;
            internal readonly OpenXRLocalDelivery Owner;
            internal readonly IOpenXRLocalPlayer Player;
            internal readonly Func<bool> Eligible;
            internal OpenXRLocalEvent Last;
            internal bool Admitted;
            internal int DeviceId, NeutralReads;
            internal int? LastUnityFrame;
            internal ulong Sequence;
            internal bool Bound { get { return Owner.current == this; } }
            internal bool SamplingOpenXR;
            internal double MoveDeadzone { get; private set; }
            internal double LookDeadzone { get; private set; }
            bool selectedDeadzones;
            OpenXRLocalButtonMap[] buttonMap;
            OpenXRLocalGameButton mappedLevels;

            internal void MapButtons(IOpenXRLocalPlayer player, OpenXRLocalButtonMap[] maps)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || DeviceId != 0 || SamplingOpenXR || Admitted ||
                    buttonMap != null || maps == null || maps.Length < 1 || maps.Length > 6)
                    throw new InvalidOperationException("Select one OpenXR button map before the first paired sample");
                var candidate = (OpenXRLocalButtonMap[])maps.Clone();
                int sources = 0, outputs = 0;
                foreach (var entry in candidate) {
                    int source = (int)entry.Source, output = (int)entry.Button;
                    if (source < 0 || source > (int)OpenXRLocalButtonSource.RightGrip ||
                        output <= 0 || output > (int)OpenXRLocalGameButton.RightShoulder || (output & (output - 1)) != 0 ||
                        (sources & (1 << source)) != 0 || (outputs & output) != 0)
                        throw new ArgumentException("Expected distinct supported sources and game buttons", "maps");
                    sources |= 1 << source;
                    outputs |= output;
                }
                buttonMap = candidate;
            }

            internal bool CanMapButtons(ActionPair pair)
            {
                return buttonMap == null || ((pair.Profile == 1 || pair.Profile == 2) &&
                    ValidButtons(pair.Left) && ValidButtons(pair.Right));
            }

            static bool ValidButtons(ActionHand hand)
            {
                return hand.Primary <= 1 && hand.Trigger >= 0 && hand.Trigger <= 1 &&
                    hand.Squeeze >= 0 && hand.Squeeze <= 1;
            }

            static double ButtonLevel(ActionPair pair, OpenXRLocalButtonSource source)
            {
                switch (source) {
                    case OpenXRLocalButtonSource.LeftPrimary: return pair.Left.Primary;
                    case OpenXRLocalButtonSource.RightPrimary: return pair.Right.Primary;
                    case OpenXRLocalButtonSource.LeftTriggerClick: return pair.Left.Trigger;
                    case OpenXRLocalButtonSource.RightTriggerClick: return pair.Right.Trigger;
                    case OpenXRLocalButtonSource.LeftGrip: return pair.Left.Squeeze;
                    case OpenXRLocalButtonSource.RightGrip: return pair.Right.Squeeze;
                    default: throw new InvalidOperationException("Unsupported OpenXR button source");
                }
            }

            internal void ApplyButtons(ActionPair pair, ref OpenXRLocalEvent input)
            {
                if (buttonMap == null) return;
                OpenXRLocalGameButton next = OpenXRLocalGameButton.None;
                if (input.Phase == OpenXRLocalPhase.Sample) {
                    foreach (var map in buttonMap) {
                        double level = ButtonLevel(pair, map.Source);
                        float threshold = (mappedLevels & map.Button) == 0 ? .8f : .6f;
                        if (level >= threshold) next |= map.Button;
                    }
                }
                mappedLevels = next;
                input.South = (next & OpenXRLocalGameButton.South) != 0;
                input.East = (next & OpenXRLocalGameButton.East) != 0;
                input.West = (next & OpenXRLocalGameButton.West) != 0;
                input.ExtraButtons = next &
                    ~(OpenXRLocalGameButton.South | OpenXRLocalGameButton.East | OpenXRLocalGameButton.West);
            }

            internal void MapStickDeadzones(IOpenXRLocalPlayer player, float move, float look)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || DeviceId != 0 || SamplingOpenXR || Admitted || selectedDeadzones)
                    throw new InvalidOperationException("Select stick radii once before the first paired sample");
                if (!(move >= .1f && move <= .8f)) throw new ArgumentOutOfRangeException("move");
                if (!(look >= .1f && look <= .8f)) throw new ArgumentOutOfRangeException("look");
                MoveDeadzone = move;
                LookDeadzone = look;
                selectedDeadzones = true;
            }

            internal OpenXRLocalConfirmSource ConfirmSource { get; private set; }
            enum TriggerState { Ready, Pressed, Releasing }
            TriggerState trigger;
            const double TriggerRest = .02;
            double triggerPress = .8, triggerRelease = .6;
            bool reserveWest, waitForUp;
            long westSince;

            long idleSince;
            int? idleFrame;

            // Observe the mapped axes before a modifier can suppress them. Silence
            // (no submitted samples) is not evidence of idle controls.
            internal void TrackIdle(OpenXRLocalEvent input)
            {
                if (DeviceId != 0) return;
                long now = input.DisplayTime;
                if (now <= 0 || input.GameButtons != OpenXRLocalGameButton.None || input.Start ||
                    input.Trigger != 0 || input.MoveX != 0 || input.MoveY != 0 ||
                    input.LookX != 0 || input.LookY != 0) {
                    idleSince = 0;
                } else if (idleSince == 0 || input.Generation != Last.Generation ||
                           input.Profile != Last.Profile || input.Epoch != Last.Epoch ||
                           input.Frame <= Last.Frame || now <= Last.DisplayTime ||
                           now - Last.DisplayTime > 200000000L) {
                    idleSince = now;
                }
                idleFrame = LastUnityFrame;
            }

            internal bool CanHandBack(IOpenXRLocalPlayer player, int unityFrame)
            {
                if (!ReferenceEquals(Player, player) || !(player is IOpenXRLocalGamepad))
                    throw new InvalidOperationException("Expected the selected cooperating player");
                return Bound && DeviceId == 0 && idleFrame == unityFrame && idleSince > 0 &&
                       Last.DisplayTime - idleSince >= 1000000000L;
            }

            internal void MapPauseSelect(IOpenXRLocalPlayer player)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || Admitted || reserveWest || dpadModifier == OpenXRLocalModifier.West)
                    throw new InvalidOperationException("Reserve an unused West button before local admission");
                reserveWest = true;
            }

            internal void ApplyPauseSelect(ref OpenXRLocalEvent input)
            {
                if (!reserveWest || input.Phase != OpenXRLocalPhase.Sample) return;
                bool down = input.West;
                input.West = false;
                long now = input.DisplayTime;
                // A discontinuity cannot prove either a held button or a clean release.
                if (Last.DisplayTime <= 0 || now <= Last.DisplayTime || now - Last.DisplayTime > 200000000L ||
                    input.Generation != Last.Generation || input.Epoch != Last.Epoch || input.Profile != Last.Profile) {
                    westSince = 0;
                    waitForUp = down;
                } else if (waitForUp) {
                    waitForUp = down;
                } else if (westSince == 0) {
                    if (down) westSince = now;
                } else if (now - westSince >= 1000000000L) {
                    input.MenuAction = OpenXRLocalMenuAction.Pause;
                    westSince = 0;
                    waitForUp = down;
                } else if (!down) {
                    input.MenuAction = OpenXRLocalMenuAction.Select;
                    westSince = 0;
                }
            }

            OpenXRLocalStick dpadStick;
            OpenXRLocalModifier dpadModifier;
            OpenXRLocalDirection direction;
            OpenXRLocalDirection target, mappedDirection;
            bool shifting, waitForCenter;

            internal void MapConfirm(IOpenXRLocalPlayer player, OpenXRLocalConfirmSource source)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || Admitted || ConfirmSource != OpenXRLocalConfirmSource.None ||
                    (source == OpenXRLocalConfirmSource.SouthButton && dpadModifier == OpenXRLocalModifier.South) ||
                    (source != OpenXRLocalConfirmSource.RightTrigger && source != OpenXRLocalConfirmSource.SouthButton))
                    throw new InvalidOperationException("Select one supported confirm source before local admission");
                ConfirmSource = source;
            }

            internal void MapTriggerConfirm(IOpenXRLocalPlayer player, double pressAt, double releaseBelow)
            {
                // Validate before reserving Confirm. The rest band belongs to neutral admission.
                if (!(TriggerRest < pressAt && pressAt <= 1))
                    throw new ArgumentOutOfRangeException("pressAt", "Expected 0.02 < pressAt <= 1");
                if (!(TriggerRest < releaseBelow && releaseBelow < pressAt))
                    throw new ArgumentOutOfRangeException("releaseBelow", "Expected 0.02 < releaseBelow < pressAt");
                MapConfirm(player, OpenXRLocalConfirmSource.RightTrigger);
                triggerPress = pressAt;
                triggerRelease = releaseBelow;
            }

            internal void MapDpad(IOpenXRLocalPlayer player, OpenXRLocalStick stick, OpenXRLocalModifier modifier)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || Admitted || dpadStick != OpenXRLocalStick.None ||
                    (stick != OpenXRLocalStick.Move && stick != OpenXRLocalStick.Look) ||
                    (modifier != OpenXRLocalModifier.West && modifier != OpenXRLocalModifier.South) ||
                    (modifier == OpenXRLocalModifier.West && reserveWest) ||
                    (modifier == OpenXRLocalModifier.South && ConfirmSource == OpenXRLocalConfirmSource.SouthButton))
                    throw new InvalidOperationException("Select one local stick and an unused modifier before admission");
                dpadStick = stick;
                dpadModifier = modifier;
            }

            internal void MapVector(IOpenXRLocalPlayer player, OpenXRLocalStick stick, OpenXRLocalModifier modifier,
                                    OpenXRLocalDirection match, OpenXRLocalVectorOutput output)
            {
                if (match == OpenXRLocalDirection.None || !Enum.IsDefined(typeof(OpenXRLocalDirection), match))
                    throw new InvalidOperationException("Select a cardinal direction");
                OpenXRLocalDirection mapped;
                switch (output) {
                    case OpenXRLocalVectorOutput.Confirm:
                        if (ConfirmSource != OpenXRLocalConfirmSource.None)
                            throw new InvalidOperationException("Confirm already mapped");
                        mapped = OpenXRLocalDirection.None;
                        break;
                    case OpenXRLocalVectorOutput.DpadUp: mapped = OpenXRLocalDirection.Up; break;
                    case OpenXRLocalVectorOutput.DpadRight: mapped = OpenXRLocalDirection.Right; break;
                    case OpenXRLocalVectorOutput.DpadDown: mapped = OpenXRLocalDirection.Down; break;
                    case OpenXRLocalVectorOutput.DpadLeft: mapped = OpenXRLocalDirection.Left; break;
                    default: throw new InvalidOperationException("Select a supported vector output");
                }

                // Reserve the same exclusive shift only after validating the whole association.
                MapDpad(player, stick, modifier);
                target = match;
                mappedDirection = mapped;
                if (output == OpenXRLocalVectorOutput.Confirm) ConfirmSource = OpenXRLocalConfirmSource.StickDirection;
            }

            static OpenXRLocalDirection Cardinal(double x, double y, double threshold)
            {
                // Same cardinal gate as CameraShortcuts, on mapped game axes.
                if (Math.Abs(x) <= .25 && Math.Abs(y) >= threshold)
                    return y > 0 ? OpenXRLocalDirection.Up : OpenXRLocalDirection.Down;
                if (Math.Abs(y) <= .25 && Math.Abs(x) >= threshold)
                    return x > 0 ? OpenXRLocalDirection.Right : OpenXRLocalDirection.Left;
                return OpenXRLocalDirection.None;
            }

            internal void ApplyDpad(ref OpenXRLocalEvent input)
            {
                if (dpadStick == OpenXRLocalStick.None) return;
                bool move = dpadStick == OpenXRLocalStick.Move;
                double x = move ? input.MoveX : input.LookX;
                double y = move ? input.MoveY : input.LookY;
                bool centered = Math.Abs(x) < .001 && Math.Abs(y) < .001;
                bool held = dpadModifier == OpenXRLocalModifier.West ? input.West : input.South;
                if (!held && !shifting) {
                    // Do not translate an already held movement into a press.
                    waitForCenter = !centered;
                    return;
                }
                input.DpadShifted = true;
                if (move) input.MoveX = input.MoveY = 0;
                else input.LookX = input.LookY = 0;
                if (dpadModifier == OpenXRLocalModifier.West) input.West = false;
                else input.South = false;

                shifting = held || !centered;
                if (centered) {
                    direction = OpenXRLocalDirection.None;
                    waitForCenter = false;
                } else if (!held || (direction != OpenXRLocalDirection.None && Cardinal(x, y, .6) != direction)) {
                    direction = OpenXRLocalDirection.None;
                    waitForCenter = true;
                } else if (!waitForCenter && direction == OpenXRLocalDirection.None) {
                    direction = Cardinal(x, y, .8);
                }
                if (target == OpenXRLocalDirection.None) input.Dpad = direction;
                else if (direction == target) {
                    if (ConfirmSource == OpenXRLocalConfirmSource.StickDirection) input.Confirm = true;
                    else input.Dpad = mappedDirection;
                }
            }

            internal bool Confirm(double pressure, bool south)
            {
                if (ConfirmSource == OpenXRLocalConfirmSource.SouthButton) return south;
                if (ConfirmSource != OpenXRLocalConfirmSource.RightTrigger) return false;
                // A partial release cannot produce another press until the trigger returns to rest.
                if (pressure <= TriggerRest) trigger = TriggerState.Ready;
                else if (trigger == TriggerState.Pressed && pressure < triggerRelease) trigger = TriggerState.Releasing;
                else if (trigger == TriggerState.Ready && pressure >= triggerPress) trigger = TriggerState.Pressed;
                return trigger == TriggerState.Pressed;
            }

            internal OpenXRLocalFeedback Feedback;
            internal OpenXRLocalFeedback RecordAddressedFeedback(IOpenXRLocalPlayer player,
                OpenXRLocalSource source, int deviceId, Func<long> clock = null)
            {
                if (deviceId != DeviceId || source != (DeviceId == 0 ? OpenXRLocalSource.OpenXR : OpenXRLocalSource.Gamepad))
                    throw new InvalidOperationException("Feedback destination does not match the selected source");
                return RecordFeedback(player, clock, true);
            }
            internal OpenXRLocalFeedback RecordFeedback(IOpenXRLocalPlayer player, Func<long> clock = null,
                bool addressed = false)
            {
                Owner.RequireSelection(this);
                if (!ReferenceEquals(player, Player) || Feedback != null)
                    throw new InvalidOperationException("Expected the selected player without a recorder");
                return Feedback = new OpenXRLocalFeedback(player, clock, addressed,
                    () => Bound && !Owner.dispatching && Owner.Ready);
            }
            internal Binding(OpenXRLocalDelivery owner, IOpenXRLocalPlayer player, Func<bool> eligible)
            {
                Owner = owner; Player = player; Eligible = eligible;
                MoveDeadzone = LookDeadzone = .2;
            }

            public void Dispose()
            {
                Owner.CheckThread();
                if (Owner.current != this) return;
                Owner.current = null;
                if (Feedback != null) Feedback.Close();
                if (!Owner.dispatching) Owner.Cancel(this);
            }
        }

        void CheckThread()
        {
            if (Thread.CurrentThread != thread) throw new InvalidOperationException("Wrong local input thread");
        }

        internal void RequireSelection(Binding binding)
        {
            CheckThread();
            if (dispatching || current != binding || !Ready)
                throw new InvalidOperationException("Local player cannot switch sources now");
        }

        internal Binding Bind(IOpenXRLocalPlayer player, Func<bool> eligible)
        {
            CheckThread();
            if (player == null || eligible == null || failed || closed || dispatching || current != null || !eligible())
                throw new InvalidOperationException("Local player unavailable or already bound");
            return current = new Binding(this, player, eligible);
        }

        internal bool Ready
        {
            get {
                CheckThread();
                if (failed) throw new InvalidOperationException("Local cancellation unconfirmed");
                if (current != null && !current.Eligible()) current.Dispose();
                return current != null;
            }
        }

        static bool Axis(double value) { return value >= -1 && value <= 1; }

        internal double MoveDeadzone { get { return current.MoveDeadzone; } }
        internal double LookDeadzone { get { return current.LookDeadzone; } }

        // Called once after stereo submission. A failed gamepad read never falls
        // through to the OpenXR mapper. Switching back also skips the selection frame.
        internal bool UseOpenXR(ActionPair pair, ulong epoch, int unityFrame)
        {
            if (!Ready) return false;
            var binding = current;
            if (binding.LastUnityFrame.HasValue && unityFrame <= binding.LastUnityFrame.Value) return false;
            binding.LastUnityFrame = unityFrame;
            if (binding.DeviceId == 0) {
                if (!binding.CanMapButtons(pair)) {
                    binding.Dispose();
                    return false;
                }
                binding.SamplingOpenXR = true;
                return true;
            }
            LocalGamepadSample sample;
            bool available;
            dispatching = true;
            try { available = ((IOpenXRLocalGamepad)binding.Player).TryGetLocalGamepad(out sample); }
            catch {
                binding.Dispose();
                throw;
            } finally {
                dispatching = false;
                if (!binding.Bound) Cancel(binding);
            }
            if (!binding.Bound || !Ready) return false;
            var pad = sample.State;
            if (!available || sample.DeviceId != binding.DeviceId || sample.UnityFrame != unityFrame ||
                sample.Sequence <= binding.Sequence || !pad.Pad.Added || !pad.Pad.Enabled ||
                !Axis(pad.Pad.X) || !Axis(pad.Pad.Y) || !Axis(pad.LookX) || !Axis(pad.LookY) ||
                !(pad.RightTrigger >= 0 && pad.RightTrigger <= 1))
            {
                binding.Dispose();
                return false;
            }
            binding.Sequence = sample.Sequence;
            if (!binding.Admitted)
            {
                binding.NeutralReads = pad.Neutral ? binding.NeutralReads + 1 : 0;
                if (binding.NeutralReads < 3) return false;
                pad = new OwnedDualPadState();
            }
            Publish(pair, epoch, pad);
            return false;
        }

        internal void Publish(ActionPair pair, ulong epoch, OwnedDualPadState pad)
        {
            if (!Ready) return;
            var binding = current;
            if (!binding.Admitted && !pad.Neutral)
                throw new InvalidOperationException("Non-neutral local admission");
            var input = new OpenXRLocalEvent {
                Phase = binding.Admitted ? OpenXRLocalPhase.Sample : OpenXRLocalPhase.Admitted,
                Source = binding.DeviceId == 0 ? OpenXRLocalSource.OpenXR : OpenXRLocalSource.Gamepad,
                DeviceId = binding.DeviceId, GamepadSequence = binding.Sequence,
                Generation = pair.Generation, Frame = pair.Number, DisplayTime = pair.DisplayTime,
                Profile = pair.Profile, Epoch = epoch, MoveX = pad.Pad.X, MoveY = pad.Pad.Y,
                LookX = pad.LookX, LookY = pad.LookY, Trigger = pad.RightTrigger,
                ConfirmSource = binding.ConfirmSource,
                West = pad.Pad.ButtonDown, South = pad.SouthDown, East = pad.EastDown, Start = pad.StartDown
            };
            binding.ApplyButtons(pair, ref input);
            input.Confirm = binding.Confirm(pad.RightTrigger, input.South);
            binding.TrackIdle(input);
            binding.ApplyDpad(ref input);
            binding.ApplyPauseSelect(ref input);
            binding.Last = input;
            binding.Admitted = true;
            dispatching = true;
            try {
                if (binding.Feedback != null && input.Phase == OpenXRLocalPhase.Sample)
                    binding.Feedback.Begin(ref input);
                if (!binding.Player.AcceptOpenXR(input))
                    throw new InvalidOperationException("Local input refused");
                if (!binding.Eligible()) binding.Dispose();
                if (binding.Bound && binding.Feedback != null) binding.Feedback.Commit();
            } catch {
                binding.Dispose();
                throw;
            } finally {
                // Copy the original controls without any recipient-only offer tokens.
                if (binding == current && binding.Observer != null) binding.Observer.Notify(binding.Last);
                dispatching = false;
                // A component may disable itself or the injector inside AcceptOpenXR.
                if (binding != current) Cancel(binding);
            }
        }

        void Cancel(Binding binding)
        {
            if (binding.Observer != null) binding.Observer.Dispose();
            if (!binding.Admitted) return;
            binding.Admitted = false;
            var last = binding.Last;
            dispatching = true;
            try {
                if (!binding.Player.AcceptOpenXR(new OpenXRLocalEvent {
                    Phase = OpenXRLocalPhase.Cancelled, Generation = last.Generation,
                    ConfirmSource = last.ConfirmSource,
                    Source = last.Source, DeviceId = last.DeviceId, GamepadSequence = last.GamepadSequence,
                    Frame = last.Frame, DisplayTime = last.DisplayTime, Profile = last.Profile, Epoch = last.Epoch
                })) throw new InvalidOperationException("Neutral cancellation refused");
            } catch {
                failed = true;
                current = null;
                throw;
            } finally { dispatching = false; }
        }

        internal void Revoke()
        {
            if (failed) throw new InvalidOperationException("Local cancellation unconfirmed");
            if (current != null) current.Dispose();
        }

        internal void Close()
        {
            closed = true;
            Revoke();
        }
    }
}
