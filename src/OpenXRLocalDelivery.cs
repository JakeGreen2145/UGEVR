using System;
using System.Threading;

namespace Ugevr
{
    // A value snapshot. Cancellation carries the last offered source identity
    // and zero controls; it is never an ordinary release edge.
    public enum OpenXRLocalPhase { Admitted, Sample, Cancelled }

    public struct OpenXRLocalEvent
    {
        public OpenXRLocalPhase Phase;
        public ulong Generation, Frame, Epoch;
        public long DisplayTime;
        public uint Profile;
        public double MoveX, MoveY, LookX, LookY, Trigger;
        public bool West, South, East, Start;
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

        internal sealed class Binding : IDisposable
        {
            internal readonly OpenXRLocalDelivery Owner;
            internal readonly IOpenXRLocalPlayer Player;
            internal readonly Func<bool> Eligible;
            internal OpenXRLocalEvent Last;
            internal bool Admitted;
            internal bool Bound { get { return Owner.current == this; } }
            internal Binding(OpenXRLocalDelivery owner, IOpenXRLocalPlayer player, Func<bool> eligible)
            {
                Owner = owner; Player = player; Eligible = eligible;
            }

            public void Dispose()
            {
                Owner.CheckThread();
                if (Owner.current != this) return;
                Owner.current = null;
                if (!Owner.dispatching) Owner.Cancel(this);
            }
        }

        void CheckThread()
        {
            if (Thread.CurrentThread != thread) throw new InvalidOperationException("Wrong local input thread");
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

        internal void Publish(ActionPair pair, ulong epoch, OwnedDualPadState pad)
        {
            if (!Ready) return;
            var binding = current;
            if (!binding.Admitted && !pad.Neutral)
                throw new InvalidOperationException("Non-neutral local admission");
            var input = new OpenXRLocalEvent {
                Phase = binding.Admitted ? OpenXRLocalPhase.Sample : OpenXRLocalPhase.Admitted,
                Generation = pair.Generation, Frame = pair.Number, DisplayTime = pair.DisplayTime,
                Profile = pair.Profile, Epoch = epoch, MoveX = pad.Pad.X, MoveY = pad.Pad.Y,
                LookX = pad.LookX, LookY = pad.LookY, Trigger = pad.RightTrigger,
                West = pad.Pad.ButtonDown, South = pad.SouthDown, East = pad.EastDown, Start = pad.StartDown
            };
            binding.Last = input;
            binding.Admitted = true;
            dispatching = true;
            try {
                if (!binding.Player.AcceptOpenXR(input))
                    throw new InvalidOperationException("Local input refused");
                if (!binding.Eligible()) binding.Dispose();
            } catch {
                binding.Dispose();
                throw;
            } finally {
                dispatching = false;
                // A component may disable itself or the injector inside AcceptOpenXR.
                if (binding != current) Cancel(binding);
            }
        }

        void Cancel(Binding binding)
        {
            if (!binding.Admitted) return;
            binding.Admitted = false;
            var last = binding.Last;
            dispatching = true;
            try {
                if (!binding.Player.AcceptOpenXR(new OpenXRLocalEvent {
                    Phase = OpenXRLocalPhase.Cancelled, Generation = last.Generation,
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
