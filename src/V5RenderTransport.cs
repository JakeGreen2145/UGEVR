using System;
using System.Runtime.InteropServices;
using System.Threading;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // The host binds its dedicated native OpenXR instance via V5Bind after
    // Initialized. This class never loads a runtime or supplies a dispatch.
    internal sealed class V5RenderTransport : IV5StereoTransport, IV5StereoPacing
    {
        const string Library = "UgevrV5Transport";
        [StructLayout(LayoutKind.Sequential)]
        internal struct Identity { public Xr.Frame Frame; public ulong Revision, Epoch; }

        [DllImport(Library)] static extern IntPtr V5Boot();
        [DllImport(Library)] static extern int V5Initialized();
        [DllImport(Library)] static extern int V5Predict(IntPtr left, IntPtr right, ulong revision,
                                                        out Identity id, out Xr.Prediction prediction);
        [DllImport(Library)] static extern IntPtr V5Schedule(IntPtr left, IntPtr right, ref Identity id, out int serial);
        [DllImport(Library)] static extern int V5Retired(ref Identity id);
        [DllImport(Library)] static extern int V5Close(out IntPtr marker);

        readonly Action<IntPtr, int> issue;
        Thread issuer;
        Identity current;
        bool started, stopping, closed;
        internal Identity Current { get { return current; } }
        public bool AwaitingFrame { get; private set; }

        internal V5RenderTransport(Action<IntPtr, int> issueEvent)
        {
            if (issueEvent == null) throw new ArgumentNullException("issueEvent");
            issue = issueEvent;
        }

        void Check(bool valid)
        {
            if (Thread.CurrentThread != issuer)
                throw new InvalidOperationException("Wrong v5 camera issuer thread");
            if (!valid)
                throw new InvalidOperationException("Invalid v5 camera transport state");
        }

        internal void Start()
        {
            // A Unity field initializer can run on a loading thread. Claim the
            // issuer exactly once, at the same boundary as the native owner.
            if (Interlocked.CompareExchange(ref issuer, Thread.CurrentThread, null) != null)
                throw new InvalidOperationException("V5 camera issuer already claimed");
            var boot = V5Boot();
            if (boot == IntPtr.Zero)
                throw new InvalidOperationException("Native V5Boot refused bootstrap");
            started = true;
            issue(boot, 0);
        }

        internal bool Initialized()
        {
            Check(started && !stopping);
            int result = V5Initialized();
            Check(result >= 0);
            return result == 1;
        }

        public Xr.Prediction Predict(IntPtr left, IntPtr right, ulong revision)
        {
            Check(started && !stopping);
            Xr.Prediction prediction;
            Identity identity;
            int result = V5Predict(left, right, revision, out identity, out prediction);
            Check(result >= 0);
            AwaitingFrame = result == 0;
            if (!AwaitingFrame)
            {
                Check(identity.Epoch != 0 && (current.Epoch == 0 || current.Epoch == identity.Epoch));
                current = identity;
                Validate(revision, prediction);
            }
            return prediction;
        }

        void Validate(ulong revision, Xr.Prediction pair)
        {
            Check(started && !stopping && !AwaitingFrame && current.Epoch != 0 &&
                  current.Revision == revision && current.Frame.Generation == pair.Id.Generation &&
                  current.Frame.Number == pair.Id.Number && current.Frame.DisplayTime == pair.Id.DisplayTime);
        }

        public void Stage(IntPtr left, IntPtr right, ulong revision, Xr.Prediction pair)
        {
            Validate(revision, pair);
            int serial;
            var callback = V5Schedule(left, right, ref current, out serial);
            Check(callback != IntPtr.Zero && serial > 0);
            issue(callback, serial);
        }

        public bool Retired(ulong revision, Xr.Prediction pair)
        {
            Validate(revision, pair);
            int result = V5Retired(ref current);
            Check(result >= 0);
            return result == 1;
        }

        public bool Stop()
        {
            Check(true);
            stopping = true;
            if (!started || closed) return true;
            IntPtr marker;
            int result = V5Close(out marker);
            Check(result >= 0);
            if (marker != IntPtr.Zero) issue(marker, 0);
            closed = result == 1;
            return closed;
        }
    }
}
