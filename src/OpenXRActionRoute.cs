using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Frame = Ugevr.OpenXRD3D11Handoff.Frame;

namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Host
    {
        internal IntPtr ActionToken { get { return token; } }
    }

    // Private software recipient. Never creates or discovers a Unity input device.
    internal sealed class OpenXRActionRoute
    {
        const string Library = "UGEVR.OpenXR.dll";
        [DllImport(Library)] static extern int UgevrXr11EnableActions(IntPtr token);
        [DllImport(Library)] internal static extern int UgevrXr11ReadActions(IntPtr token, ref Frame id,
            out ActionPair pair, out ulong epoch);

        readonly IntPtr token;
        readonly OpenXRGameplay gameplay;
        readonly List<string> trace = new List<string>();
        ActionPair copied;
        Frame pending;
        ulong epoch, copiedEpoch, generation;
        double deliveredTime;
        int result, serial;
        bool closed, cancelling;
        Recipient active;
        internal string[] Receipts { get { return trace.ToArray(); } }

        internal OpenXRActionRoute(IntPtr host)
        {
            if (Marshal.SizeOf(typeof(ActionPair)) != 184 || UgevrXr11EnableActions(host) != 1)
                throw new InvalidOperationException("Scripted action opt-in refused");
            token = host;
            gameplay = new OpenXRGameplay(() => new Recipient(this, ++serial, generation), false);
        }

        // Inside the successful eye callback, before the next tick can replace this frame.
        internal void Capture(Frame frame)
        {
            if (closed || result != 0) throw new InvalidOperationException("Action capture order");
            pending = frame;
            result = UgevrXr11ReadActions(token, ref frame, out copied, out copiedEpoch);
            if (result != 2 && (result != 1 || copied.Generation != frame.Generation ||
                copied.Number != frame.Number || copied.DisplayTime != frame.DisplayTime))
                throw new InvalidOperationException("Action prediction mismatch");
        }

        internal void Commit(Frame frame)
        {
            if (closed || result == 0 || pending.Generation != frame.Generation ||
                pending.Number != frame.Number || pending.DisplayTime != frame.DisplayTime ||
                copiedEpoch < epoch || trace.Count > 128)
                throw new InvalidOperationException("Missing or stale scripted action frame");
            int state = result;
            result = 0;
            if (state == 2 || epoch != copiedEpoch || generation != frame.Generation) Revoke();
            epoch = copiedEpoch;
            generation = frame.Generation;
            if (state != 1) return;
            deliveredTime = copied.DisplayTime * 1e-9;
            gameplay.Consume(copied);
            if (gameplay.Refusal != null) throw new InvalidOperationException(gameplay.Refusal);
            var p = gameplay.Current;
            if (!p.HasValue) throw new InvalidOperationException("Unconsumed action pair");
            trace.Add(String.Format(CultureInfo.InvariantCulture,
                "pair generation={0} frame={1} time={2} profile={3} epoch={4} poses={5},{6},{7},{8} sample={9} recipient={10}",
                frame.Generation, frame.Number, frame.DisplayTime, p.Value.Profile, epoch,
                p.Value.Left.Aim.X, p.Value.Left.Grip.X, p.Value.Right.Aim.X, p.Value.Right.Grip.X,
                p.Value.Right.Grip.Y, active == null ? 0 : active.Id));
        }

        internal void Revoke()
        {
            result = 0;
            cancelling = true;
            try {
                gameplay.Cancel();
                if (!gameplay.Drain(deliveredTime) || gameplay.Refusal != null || active != null)
                    throw new InvalidOperationException("Unconfirmed action cleanup " + gameplay.Refusal);
            }
            finally { cancelling = false; }
        }

        internal void Close()
        {
            if (closed) return;
            closed = true;
            Revoke();
            trace.Add("closed recipients=" + serial);
        }

        sealed class Recipient : IOwnedDualGamepad
        {
            readonly OpenXRActionRoute route;
            readonly ulong origin;
            internal readonly int Id;
            OwnedDualPadState state;
            bool removed;
            internal Recipient(OpenXRActionRoute route, int id, ulong origin)
            {
                this.route = route; Id = id; this.origin = origin;
            }
            public bool HasOwnedDevice { get { return route.active == this; } }
            public bool NeedsCleanup { get { return HasOwnedDevice; } }
            public bool CleanupConfirmed { get { return removed && !HasOwnedDevice; } }
            public string CleanupStatus { get { return removed ? "removed" : "recording"; } }
            public string UnavailableReason { get { return null; } }
            public void Add(bool preferOwned)
            {
                if (preferOwned || removed || route.closed || route.active != null || route.generation != origin)
                    throw new InvalidOperationException("Competing action recipient");
                route.active = this;
                state.Pad.Added = state.Pad.Enabled = state.Pad.Current = true;
                route.trace.Add("add recipient=" + Id + " generation=" + origin);
            }
            public OwnedDualPadState ReadDual() { return state; }
            public OwnedPadState Read() { throw new NotSupportedException(); }
            public void Queue(bool down, double x, double y) { throw new NotSupportedException(); }
            public void QueueDual(bool down, double x, double y, double u, double v,
                                  bool south, bool east, double trigger, bool pause)
            {
                if (!HasOwnedDevice || route.generation != origin) throw new InvalidOperationException("Recipient changed");
                var next = new OwnedDualPadState {
                    Pad = new OwnedPadState { Added=true, Enabled=true, Current=true, ButtonDown=down, X=x, Y=y },
                    LookX=u, LookY=v, SouthDown=south, EastDown=east, RightTrigger=trigger, StartDown=pause
                };
                if ((route.closed || route.cancelling) && !next.Neutral) throw new InvalidOperationException("Revoked recipient");
                state = next;
                route.trace.Add(String.Format(CultureInfo.InvariantCulture,
                    "{0} recipient={1} move={2:F2},{3:F2} look={4:F2},{5:F2} buttons={6}{7}{8}{9} trigger={10:F2}",
                    route.cancelling ? "cancel" : "write", Id, x, y, u, v, down?1:0, south?1:0, east?1:0, pause?1:0, trigger));
            }
            public void Remove()
            {
                if (!HasOwnedDevice || !state.Neutral) throw new InvalidOperationException("Non-neutral removal");
                route.active = null;
                removed = true;
                route.trace.Add("removed recipient=" + Id);
            }
        }
    }
}
