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
        // Never release this marker on failure or destroy. Native callbacks may
        // still be in flight and this adapter cannot prove safe reinitialization.
        public bool StartInjector()
        {
            const string key="UGEVR.Mono.Injector.Started";
            var domain=System.AppDomain.CurrentDomain;
            lock(domain)
            {
                if(owner!=null || domain.GetData(key)!=null) return false;
                domain.SetData(key,true);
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
