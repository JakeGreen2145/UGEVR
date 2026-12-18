using System.Globalization;
using System.Threading;

namespace Ugevr
{
    // Awake binds the owner. A coroutine may survive component disable, so its
    // continuation must present the activation epoch captured before yielding.
    internal sealed class EngineCallbacks
    {
        Thread owner;
        public int ThreadId { get { return owner==null ? 0 : owner.ManagedThreadId; } }
        public bool Running { get { return State=="running" && Thread.CurrentThread==owner; } }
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
        }

        public bool Resume()
        {
            if(Thread.CurrentThread!=owner || State!="suspended") return false;
            Activate();
            return true;
        }

        public bool Suspend()
        {
            if(!Running) return false;
            State="suspended";
            return true;
        }

        public bool Stop()
        {
            if(Thread.CurrentThread!=owner || State=="stopped") return false;
            State="stopped";
            return true;
        }

        public bool Update()
        {
            if(!Running) return false;
            ++Updates;
            return true;
        }

        public bool EndFrame(long epoch)
        {
            if(!Running || Epoch!=epoch) return false;
            ++EndFrames;
            return true;
        }

        public string Status()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "engine_callback_state: {0}\nengine_callback_epoch: {1}\nengine_update_count: {2}\nengine_end_frame_count: {3}\nengine_thread_id: {4}\n",
                State,Epoch,Updates,EndFrames,ThreadId);
        }
    }
}
