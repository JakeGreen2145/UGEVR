using System.Globalization;
using System.Text;
using System.Threading;

namespace Ugevr
{
    // Awake binds the owner. A coroutine may survive component disable, so its
    // continuation must present the activation epoch captured before yielding.
    internal sealed class EngineCallbacks
    {
        Thread owner;
        bool busy, retirementPending;
        object standaloneRoute;
        System.Action<bool> retire;
        System.Func<bool> drain;

        // Claim before binding actions, publishing status or installing hooks.
        // A duplicate injector must never start services or run their cleanup.
        internal bool BeginSession(System.Action<bool> onRetire, System.Func<bool> tryDrain, System.Action configure = null)
        {
            if (owner != null) return false;
            var route = TryReserve();
            if (route == null) return false;
            try { if (configure != null) configure(); }
            catch { Release(route); throw; }

            drain = tryDrain;
            if (drain != null) standaloneRoute = route;
            retire = onRetire;
            busy = onRetire != null;
            return Start();
        }

        // OpenVR cannot prove retirement of queued callbacks and keeps the
        // domain for process life. Standalone owners confirm both cleanup steps.
        internal bool OwnsStandalone { get { return standaloneRoute != null && Running; } }

        // A terminal stop runs services once. Unity can offer another chance
        // to acknowledge outstanding native work without reopening admission.
        internal void RetryDrain()
        {
            if (busy || standaloneRoute == null || Thread.CurrentThread != owner || State != "stopped") return;
            busy = true;
            try { Drain(); }
            finally { busy = false; }
        }

        void Drain()
        {
            if (!drain()) return;
            Release(standaloneRoute);
            standaloneRoute = null;
        }

        internal bool Busy { get { return busy; } }

        internal bool EnterWork()
        {
            if (busy || !Running) return false;
            busy = true;
            return true;
        }

        internal void LeaveWork()
        {
            if (Thread.CurrentThread != owner) return;
            try
            {
                while (retirementPending)
                {
                    retirementPending = false;
                    bool final = State == "stopped";
                    try { if (retire != null) retire(final); }
                    finally { if (final && standaloneRoute != null) Drain(); }
                }
            }
            finally { busy = false; }
        }

        // Close admission immediately, then unwind a borrowed camera and
        // any native frame before the owner leaves the current callback.
        void EndActivation(string state)
        {
            State = state;
            retirementPending = true;
            if (busy) return;
            busy = true;
            LeaveWork();
        }

        readonly StringBuilder statusBuilder = new StringBuilder(160);
        public int ThreadId { get { return owner==null ? 0 : owner.ManagedThreadId; } }
        public bool Running { get { return State == "running" && Thread.CurrentThread == owner; } }
        public bool Ready { get { return Running && Updates>=2; } }
        public string State { get; private set; }
        public long Epoch { get; private set; }
        public long Updates { get; private set; }
        public long EndFrames { get; private set; }

        // Separate plugin loads have separate statics but share the Unity domain.
        const string RouteKey = "UGEVR.Mono.Injector.Started";

        // The identity is shared across plugin copies without rooting a
        // destroyed injector. A stale release cannot clear a successor's claim.
        internal static object TryReserve()
        {
            var domain = System.AppDomain.CurrentDomain;
            lock (domain)
            {
                if (domain.GetData(RouteKey) != null) return null;
                var token = new object();
                domain.SetData(RouteKey, token);
                return token;
            }
        }

        internal static void Release(object token)
        {
            if (token == null) return;
            var domain = System.AppDomain.CurrentDomain;
            lock (domain)
                if (ReferenceEquals(domain.GetData(RouteKey), token)) domain.SetData(RouteKey, null);
        }

        public bool StartInjector() { return BeginSession(null, null); }

        public bool Start()
        {
            if(owner!=null) return false;
            owner=Thread.CurrentThread;
            Activate();
            return true;
        }

        void Activate()
        {
            ++Epoch;
            Updates=EndFrames=0;
            State="running";
        }

        public bool Resume()
        {
            if(busy || Thread.CurrentThread!=owner || State!="suspended") return false;
            Activate();
            return true;
        }

        public bool Suspend()
        {
            if(!Running) return false;
            EndActivation("suspended");
            return true;
        }

        public bool Stop()
        {
            if(Thread.CurrentThread!=owner || State=="stopped") return false;
            EndActivation("stopped");
            return true;
        }

        public bool Update()
        {
            if(busy || !Running) return false;
            ++Updates;
            return true;
        }

        public bool EndFrame(long epoch)
        {
            if(busy || !Running || Epoch!=epoch) return false;
            ++EndFrames;
            return true;
        }

        public string Status()
        {
            var inv=CultureInfo.InvariantCulture;
            var sb=statusBuilder;
            sb.Length=0;
            sb.Append("engine_callback_state: ").Append(State)
              .Append("\nengine_callback_epoch: ").Append(Epoch.ToString(inv))
              .Append("\nengine_update_count: ").Append(Updates.ToString(inv))
              .Append("\nengine_end_frame_count: ").Append(EndFrames.ToString(inv))
              .Append("\nengine_thread_id: ").Append(ThreadId.ToString(inv))
              .Append('\n');
            return sb.ToString();
        }
    }
}
