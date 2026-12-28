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
        bool running, busy, retirementPending;
        System.Action<bool> retire;

        // Both runtime routes use the same callback lifetime. OpenXR owns a
        // releasable reservation in its native owner, OpenVR keeps it for life.
        internal bool BeginSession(bool standalone, System.Action<bool> onRetire)
        {
            if (!(standalone ? Start() : StartInjector())) return false;
            retire = onRetire;
            busy = true;
            return true;
        }

        // Camera.Render and log/error handlers can disable or destroy the
        // injector synchronously. Close admission immediately, then unwind
        // the borrowed scene and native frame before releasing any services.
        internal bool CanRetryDrain { get { return Thread.CurrentThread == owner && !busy && State == "stopped"; } }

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
                    if (retire != null) retire(State == "stopped");
                }
            }
            finally { busy = false; }
        }

        void EndActivation(string state)
        {
            State = state;
            running = false;
            retirementPending = true;
            if (busy) return;
            busy = true;
            LeaveWork();
        }

        readonly StringBuilder statusBuilder = new StringBuilder(160);
        public int ThreadId { get { return owner==null ? 0 : owner.ManagedThreadId; } }
        public bool Running { get { return running && Thread.CurrentThread==owner; } }
        public bool Ready { get { return Running && Updates>=2; } }
        public string State { get; private set; }
        public long Epoch { get; private set; }
        public long Updates { get; private set; }
        public long EndFrames { get; private set; }

        // Separate plugin loads have separate statics but share the Unity domain.
        const string RouteKey = "UGEVR.Mono.Injector.Started";

        // The controlled OpenXR host can release its own reservation after verified
        // drain. A stale owner must never clear another plugin's startup marker.
        internal sealed class OpenXRReservation
        {
            readonly System.AppDomain domain = System.AppDomain.CurrentDomain;

            internal OpenXRReservation()
            {
                lock (domain)
                {
                    if (domain.GetData(RouteKey) != null)
                        throw new System.InvalidOperationException("Another UGEVR route owns this Unity domain.");
                    domain.SetData(RouteKey, this);
                }
            }

            internal void Release()
            {
                lock (domain)
                {
                    if (ReferenceEquals(domain.GetData(RouteKey), this)) domain.SetData(RouteKey, null);
                }
            }
        }

        // Never release the OpenVR marker on failure or destroy. Native callbacks may
        // still be in flight and this adapter cannot prove safe reinitialization.
        public bool StartInjector()
        {
            var domain=System.AppDomain.CurrentDomain;
            lock(domain)
            {
                if(owner!=null || domain.GetData(RouteKey)!=null) return false;
                domain.SetData(RouteKey,true);
                return Start();
            }
        }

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
            running=true;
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
