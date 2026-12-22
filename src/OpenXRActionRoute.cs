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
        [DllImport(Library)] internal static extern int UgevrXr11EnableBoundActions(IntPtr token, uint touch, uint index);
        [DllImport(Library)] internal static extern int UgevrXr11ReadActions(IntPtr token, ref Frame id,
            out ActionPair pair, out ulong epoch);

        readonly IntPtr token;
        readonly OpenXRGameplay gameplay;
        readonly OpenXRLocalDelivery local;
        readonly List<string> trace = new List<string>();
        ActionPair copied;
        ActionPair latestSnapshot;
        bool hasLatestSnapshot;
        Frame pending;
        ulong epoch, copiedEpoch, generation;
        double deliveredTime;
        int result, serial;
        bool closed, cancelling, cleanupFailed;
        uint profile;
        Recipient active;
        internal string[] Receipts { get { return trace.ToArray(); } }

        internal OpenXRActionRoute(IntPtr host, bool localPlayer = false, OpenXRActionSelection selection = null)
        {
            if (Marshal.SizeOf(typeof(ActionPair)) != 184 || (selection == null
                ? UgevrXr11EnableActions(host)
                : UgevrXr11EnableBoundActions(host, selection.Touch, selection.Index)) != 1)
                throw new InvalidOperationException("Scripted action opt-in refused");
            token = host;
            if (localPlayer) local = new OpenXRLocalDelivery();
            gameplay = new OpenXRGameplay(() => new Recipient(this, ++serial, generation), false);
        }

        internal OpenXRLocalDelivery.Binding Bind(IOpenXRLocalPlayer player, Func<bool> eligible)
        {
            if (local == null || closed || cleanupFailed || cancelling || result != 0)
                throw new InvalidOperationException("Local action route unavailable");
            var binding = local.Bind(player, eligible);
            // Never count samples taken before this registration as admission.
            try { ResetMapper(); }
            catch { binding.Dispose(); throw; }
            return binding;
        }

        internal void CheckLocalOwner()
        {
            if (local != null && !local.Ready && active != null) ResetMapper();
        }

        internal void CancelLocalForMenu()
        {
            if (local == null || closed || cleanupFailed)
                throw new InvalidOperationException("Local action route unavailable");
            local.Revoke();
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
            if (result == 1) { latestSnapshot = copied; hasLatestSnapshot = true; }
            else { hasLatestSnapshot = false; }
        }

        internal bool TryReadLatestSnapshot(out ActionPair pair)
        {
            if (closed || cleanupFailed || !hasLatestSnapshot)
            {
                pair = default(ActionPair);
                return false;
            }
            pair = latestSnapshot;
            return true;
        }

        internal void Commit(Frame frame)
        {
            if (closed || result == 0 || pending.Generation != frame.Generation ||
                pending.Number != frame.Number || pending.DisplayTime != frame.DisplayTime ||
                copiedEpoch < epoch || trace.Count > 128)
                throw new InvalidOperationException("Missing or stale scripted action frame");
            int state = result;
            result = 0;
            if (state == 2 || (generation != 0 && (epoch != copiedEpoch || generation != frame.Generation ||
                (local != null && profile != 0 && profile != copied.Profile)))) Revoke();
            epoch = copiedEpoch;
            generation = frame.Generation;
            profile = copied.Profile;
            if (state != 1 || (local != null && !local.UseOpenXR(copied, epoch, UnityEngine.Time.frameCount))) return;
            deliveredTime = copied.DisplayTime * 1e-9;
            if (local == null) gameplay.Consume(copied);
            else gameplay.Consume(copied, local.MoveDeadzone, local.LookDeadzone);
            if (gameplay.Refusal != null) throw new InvalidOperationException(gameplay.Refusal);
            var p = gameplay.Current;
            if (!p.HasValue) throw new InvalidOperationException("Unconsumed action pair");
            if (local != null) {
                if (active != null) local.Publish(p.Value, epoch, active.ReadDual());
                return;
            }
            trace.Add(String.Format(CultureInfo.InvariantCulture,
                "pair generation={0} frame={1} time={2} profile={3} epoch={4} poses={5},{6},{7},{8} sample={9} recipient={10}",
                frame.Generation, frame.Number, frame.DisplayTime, p.Value.Profile, epoch,
                p.Value.Left.Aim.X, p.Value.Left.Grip.X, p.Value.Right.Aim.X, p.Value.Right.Grip.X,
                p.Value.Right.Grip.Y, active == null ? 0 : active.Id));
        }

        internal void Revoke(bool tickOnly = false)
        {
            // Startup ticks precede the first prediction. There is no source
            // authority to retire yet, and no sample to count toward admission.
            if (tickOnly && generation == 0 && result == 0) return;
            result = 0;
            hasLatestSnapshot = false;
            try {
                if (local != null) {
                    if (closed) local.Close();
                    else local.Revoke();
                }
            }
            catch { cleanupFailed = true; throw; }
            finally { ResetMapper(); }
        }

        void ResetMapper()
        {
            cancelling = true;
            try {
                gameplay.Cancel();
                if (!gameplay.Drain(deliveredTime) || gameplay.Refusal != null || active != null)
                    throw new InvalidOperationException("Unconfirmed action cleanup " + gameplay.Refusal);
            }
            catch { cleanupFailed = true; throw; }
            finally { cancelling = false; }
        }

        internal void Close()
        {
            if (closed) {
                if (cleanupFailed) throw new InvalidOperationException("Previous action cleanup failed");
                if (local != null) local.Close();
                return;
            }
            closed = true;
            Revoke();
            if (local == null) trace.Add("closed recipients=" + serial);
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
                if (route.local == null) route.trace.Add("add recipient=" + Id + " generation=" + origin);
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
                if (route.local != null) return;
                route.trace.Add(String.Format(CultureInfo.InvariantCulture,
                    "{0} recipient={1} move={2:F2},{3:F2} look={4:F2},{5:F2} buttons={6}{7}{8}{9} trigger={10:F2}",
                    route.cancelling ? "cancel" : "write", Id, x, y, u, v, down?1:0, south?1:0, east?1:0, pause?1:0, trigger));
            }
            public void Remove()
            {
                if (!HasOwnedDevice || !state.Neutral) throw new InvalidOperationException("Non-neutral removal");
                route.active = null;
                removed = true;
                if (route.local == null) route.trace.Add("removed recipient=" + Id);
            }
        }
    }
}
