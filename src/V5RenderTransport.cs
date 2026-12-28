using System;
using System.Runtime.InteropServices;
using System.Threading;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // After Initialized the Mono issuer explicitly opens one loader instance.
    // Other builds use the host's dedicated V5Bind dispatch.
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
#if UGEVR_V5_MONO
        // Issuer-side observation only. The GL entry point is process-pinned
        // and the serial carries no ticket, device or target reference.
        internal IntPtr LastCopy { get; private set; }
        internal int LastSerial { get; private set; }
        internal enum BindingState { Pending, Current, Detached }
        [DllImport(Library)] static extern int V5Refresh(ulong revision, int replace, int query,
            out int width, out int height, out IntPtr callback, out int serial);
        [DllImport(Library)] static extern int V5Connect(IntPtr left, IntPtr right, ulong revision);
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int V5Open(string path, out int width, out int height);
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int V5Open4x(string path, out int width, out int height);
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int V5OpenScaled(string path, int scaleMilli, int msaa, out int width, out int height);
        [DllImport(Library)] static extern int V5BoundExtent(ulong revision, out int rw, out int rh, out int w, out int h);
        internal readonly bool Resolve4x;
        internal readonly int ScaleMilli;
        internal int RecommendedWidth { get; private set; }
        internal int RecommendedHeight { get; private set; }
        internal int AllocatedWidth { get; private set; }
        internal int AllocatedHeight { get; private set; }

        internal V5RenderTransport(Action<IntPtr, int> issueEvent, bool resolve4x, int scaleMilli) : this(issueEvent)
        {
            Resolve4x = resolve4x;
            ScaleMilli = scaleMilli;
        }

        internal bool Open(string path, out int width, out int height)
        {
            Check(started && !stopping);
            if (ScaleMilli != 1000)
                return V5OpenScaled(path, ScaleMilli, Resolve4x ? 1 : 0, out width, out height) == 1;
            return (Resolve4x ? V5Open4x(path, out width, out height) : V5Open(path, out width, out height)) == 1;
        }

        internal BindingState Refresh(ulong revision, bool replace, bool query, out int width, out int height)
        {
            Check(started && !stopping);
            IntPtr callback;
            int serial;
            int result = V5Refresh(revision, replace ? 1 : 0, query ? 1 : 0, out width, out height,
                out callback, out serial);
            if (result < 0 || result > (int)BindingState.Detached)
                throw new InvalidOperationException("V5 session retirement or stereo extent failed.");
            if (callback != IntPtr.Zero)
            {
                Check(result == 0 && serial > 0);
                issue(callback, serial);
            }
            if (result == (int)BindingState.Detached)
            {
                current = new Identity();
                AwaitingFrame = false;
            }
            return (BindingState)result;
        }

        internal void Connect(IntPtr left, IntPtr right, ulong revision)
        {
            Check(started && !stopping);
            if (V5Connect(left, right, revision) != 1)
                throw new InvalidOperationException("V5 D3D12 device or private session refused.");
            int rw, rh, w, h;
            Check(V5BoundExtent(revision, out rw, out rh, out w, out h) == 1);
            RecommendedWidth = rw;
            RecommendedHeight = rh;
            AllocatedWidth = w;
            AllocatedHeight = h;
        }
#endif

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
#if UGEVR_V5_MONO
            LastCopy = callback;
            LastSerial = serial;
#endif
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

#if UGEVR_V5_MONO
    // Serial owner of one pair. Keep native and managed lifetime transitions
    // together, including when allocation or a replacement connection fails.
    internal sealed class V5CameraBinding
    {
        readonly Thread issuer = Thread.CurrentThread;
        readonly V5RenderTransport transport;
        readonly UnityEngine.Camera desktop;
        readonly Func<bool> owned;
        readonly Func<int, int, UnityEngine.RenderTexture> allocate;
        readonly Action<UnityEngine.RenderTexture> release;
        readonly Func<int> displayMode;
        int boundMode;
        const int ExtentInterval = 60, MaxWaitTicks = 120, MaxReplacements = 3;
        UnityEngine.RenderTexture left, right;
        V5StereoCamera eyes;
        int ticks, retired;
        bool stopping, busy, resetRequested;
        internal ulong Revision { get; private set; }
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal Func<int, int, EyeTargetSet> SelectTargets { get; set; }

        internal V5CameraBinding(V5RenderTransport transport, UnityEngine.Camera desktop, Func<bool> owned,
            Func<int, int, UnityEngine.RenderTexture> allocate, Action<UnityEngine.RenderTexture> release,
            Func<int> displayMode = null)
        {
            this.transport = transport;
            this.desktop = desktop;
            this.owned = owned;
            this.allocate = allocate;
            this.release = release;
            this.displayMode = displayMode;
        }

        bool SameMode() { return displayMode == null || displayMode() == boundMode; }

        internal void Bind(int width, int height)
        {
            if (stopping || eyes != null || left || right || !owned())
                throw new InvalidOperationException("V5 binding unavailable.");
            if (displayMode != null) boundMode = displayMode();
            left = allocate(width, height);
            right = allocate(width, height);
            if (!owned() || !SameMode()) throw new InvalidOperationException("V5 ownership lost during allocation.");
            if (!OpenXREyeTarget.Matches(left, width, height, transport.Resolve4x) ||
                !OpenXREyeTarget.Matches(right, width, height, transport.Resolve4x))
                throw new InvalidOperationException("V5 eye format or sample count changed before binding.");
            // A Unity reset can recycle instance IDs and native addresses.
            transport.Connect(left.GetNativeTexturePtr(), right.GetNativeTexturePtr(), ++Revision);
            if (width != transport.AllocatedWidth || height != transport.AllocatedHeight)
                throw new InvalidOperationException("V5 managed and native eye dimensions disagree.");
            eyes = new V5StereoCamera(desktop, left, right, Revision, new TrackingOrigin(), 1, transport,
                delegate { return owned() && SameMode(); }, transport.Resolve4x)
            {
                CoordinatorHost = CoordinatorHost,
                SelectTargets = SelectTargets
            };
            ticks = retired = 0;
        }

        internal bool Submitting { get; private set; }

        // Only the issuer can request a session replacement, and only for
        // the exact scheduled pair. Never cancel that pair to service a reset.
        internal bool RequestSessionReset(V5RenderTransport.Identity expected)
        {
            if (Thread.CurrentThread != issuer || busy || stopping || resetRequested ||
                eyes == null || !eyes.AwaitingRetirement || Revision > MaxReplacements) return false;
            var current = transport.Current;
            if (expected.Revision != Revision || current.Revision != Revision ||
                expected.Epoch != current.Epoch || expected.Frame.Generation != current.Frame.Generation ||
                expected.Frame.Number != current.Frame.Number ||
                expected.Frame.DisplayTime != current.Frame.DisplayTime) return false;
            resetRequested = true;
            return true;
        }

        internal bool Tick(bool continuous = false)
        {
            if (busy) throw new InvalidOperationException("Reentrant V5 camera binding.");
            busy = true;
            try
            {
                if (stopping || eyes == null || !owned()) throw new InvalidOperationException("V5 ownership lost.");
                Submitting = false;
                if (!RefreshBinding()) return false;
                // V5Refresh can query extents only while native state is Idle.
                // Leave the reset boundary idle until the next issuer tick.
                bool extentDue = continuous && !resetRequested && retired + 1 >= ExtentInterval;
                bool completed = eyes.Tick(continuous && !resetRequested && !extentDue);
                if (completed)
                {
                    ++retired;
                    if (extentDue && RefreshBinding()) eyes.Tick();
                }
                Submitting = !resetRequested && eyes.AwaitingRetirement;
                return completed;
            }
            catch { stopping = true; throw; }
            finally { busy = false; }
        }

        bool RefreshBinding()
        {
            int width, height;
            bool query = !resetRequested && retired >= ExtentInterval;
            bool waiting = resetRequested && eyes.AwaitingRetirement;
            if (resetRequested && ++ticks >= MaxWaitTicks)
                throw new TimeoutException("V5 session reset retirement timed out.");
            // A display transition can leave both RenderTextures apparently
            // intact. Drain the old session before another prediction. Never
            // use desktop dimensions as an XR extent or change the display.
            bool modeChanged = !SameMode();
            var result = transport.Refresh(Revision, modeChanged || (resetRequested && !waiting),
                                           query, out width, out height);
            if (query) retired = 0;
            if (resetRequested)
            {
                // Stay on the original binding until eyes.Tick retires it.
                // No further prediction is allowed before replacement.
                if (waiting != (result == V5RenderTransport.BindingState.Current))
                    throw new InvalidOperationException("V5 binding changed during session reset.");
            }
            else if (result == V5RenderTransport.BindingState.Current && !eyes.TargetsCurrent())
                result = transport.Refresh(Revision, true, false, out width, out height);
            if (result == V5RenderTransport.BindingState.Pending)
            {
                if (!resetRequested && ++ticks >= MaxWaitTicks) throw new TimeoutException("V5 reset or original fence retirement timed out.");
                return false;
            }
            if (result == V5RenderTransport.BindingState.Detached)
            {
                resetRequested = false;
                Release();
                if (Revision > MaxReplacements) throw new InvalidOperationException("V5 recovery limit reached.");
                Bind(width, height);
                return false;
            }
            return true;
        }

        void Release()
        {
            if (eyes != null) { eyes.Detached(); eyes = null; }
            if (left) { release(left); left = null; }
            if (right) { release(right); right = null; }
        }

        internal bool Stop()
        {
            if (busy) throw new InvalidOperationException("Reentrant V5 camera binding.");
            stopping = true;
            if (!transport.Stop()) return false;
            Release();
            return true;
        }
    }
#endif
}
