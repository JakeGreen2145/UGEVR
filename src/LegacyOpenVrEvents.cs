#if UGEVR_UNITY51
using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Unity before 5.2 broadcasts an integer. Only a native, single-use ticket
    // belongs on that channel. The logical event ID stays inside the bridge.
    internal sealed class LegacyOpenVrEvents : IDisposable
    {
        const string Bridge = "UnityVRRenderBridge";
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] static extern int UgevrLegacyBegin();
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] static extern int UgevrLegacyStage(int session, int renderEventId);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] static extern void UgevrLegacyEnd(int session);
        [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)] static extern void UgevrLegacyEndAfterDrain(int session);

        readonly Thread owner = Thread.CurrentThread;
        readonly Func<int, int, int> stage;
        readonly Action<int> issue, end, endAfterDrain;
        int session;
        bool draining;

        internal LegacyOpenVrEvents()
            : this(UgevrLegacyBegin, UgevrLegacyStage, GL.IssuePluginEvent, UgevrLegacyEnd, UgevrLegacyEndAfterDrain) { }

        internal LegacyOpenVrEvents(Func<int> begin, Func<int, int, int> stage, Action<int> issue,
            Action<int> end, Action<int> endAfterDrain)
        {
            this.stage = stage;
            this.issue = issue;
            this.end = end;
            this.endAfterDrain = endAfterDrain;
            session = begin();
            if (session <= 0) throw new InvalidOperationException("The legacy D3D11 render bridge is unavailable.");
        }

        internal bool Active => session > 0;

        void RequireOwner()
        {
            if (owner != Thread.CurrentThread) throw new InvalidOperationException("Render event issuer changed.");
        }

        internal void Issue(int id)
        {
            RequireOwner();
            if (!Active || draining) throw new InvalidOperationException("Render event admission is closed.");
            if (id != 0 && id != 1 && id != 2 && id != 3 && id != 6)
                throw new ArgumentOutOfRangeException("id");
            try
            {
                int ticket = stage(session, id);
                if (ticket <= 0) throw new InvalidOperationException("The legacy render bridge refused the event.");
                issue(ticket);
                draining = id == 3;
            }
            catch
            {
                // Unity may throw after queueing a ticket. Never retry or
                // authorize that ticket in a replacement session.
                Dispose();
                throw;
            }
        }

        internal void DrainAcknowledged()
        {
            RequireOwner();
            if (!Active || !draining) throw new InvalidOperationException("No pending legacy drain.");
            draining = false;
        }

        public void Dispose()
        {
            RequireOwner();
            if (!Active) return;
            int retiring = session;
            session = 0;
            // The last Unity callback cannot poll again. Let the native
            // owner finish only an already queued terminal drain.
            if (draining) endAfterDrain(retiring);
            else end(retiring);
        }
    }
}
#endif
