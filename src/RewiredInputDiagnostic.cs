using System;

namespace Ugevr
{
    public struct RewiredRightSample
    {
        public bool Available;
        public uint Index,Packet;
        public int TriggerAxis;
        public string Identity,UnavailableReason;
        public double X,Y,Trigger;
    }
    public interface IOwnedRewiredInput
    {
        string UnavailableReason {get;}
        string FaultReason {get;}
        string CleanupStatus {get;}
        bool NeedsCleanup {get;}
        int AppliedUpdates {get;}
        void Add();
        void SetDesired(double x,double y,double trigger,double expires);
        void Remove();
    }
    public interface IRewiredRuntimeMonitor {void CheckRuntime();}
    // One device and one expiring feed, regardless of the selected channel layout.
    public abstract class RewiredInputSession
    {
        internal readonly double duration,deadzone;
        internal readonly bool sessionInput,captureReadback;
        internal IOwnedRewiredInput backend;
        internal ulong generation;
        internal double startedAt,lastTick;
        internal bool started,finished,hasTick,neutralRequested;
        int attempts;
        double nextAttempt,nextReadback;

        public string Status {get;private set;}
        public string Reason {get;internal set;}
        public RewiredFailureInfo Failure {get;private set;}
        public RewiredFailureInfo CleanupFailure {get;private set;}
        public RewiredActionReadback Readback {get;private set;}
        public int ReadbackSamples {get;private set;}
        public double ReadbackAtSeconds {get;private set;}
        public int AddAttempts {get;private set;}
        public int RemoveAttempts {get;private set;}
        public bool Started {get {return started && !finished;}}
        public bool Complete {get {return finished;}}
        public int AppliedUpdates {get {return backend==null?0:backend.AppliedUpdates;}}
        public string CleanupStatus {get {return backend==null?"not_created":backend.CleanupStatus;}}
        internal virtual int ChannelCount {get {return 3;}}

        internal RewiredInputSession(Delegate factory,double seconds,double radius,string policy,bool readback,bool session)
        {
            if(factory==null || (!session && !(seconds>=5 && seconds<=300)) || !(radius>=.1 && radius<=.8) || policy!="refuse")
                throw new ArgumentException("Rewired requires duration 5..300, deadzone .1...8 and explicit refuse policy.");
            duration=seconds;
            deadzone=radius;
            sessionInput=session;
            captureReadback=readback;
            Status="waiting_neutral";
            Reason="";
        }

        internal static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        internal bool Expired(double now) {return !sessionInput && now-startedAt>=duration;}
        internal bool Waiting(double now) {return attempts!=0 && now<nextAttempt;}

        internal bool Open<T>(Func<T> factory,ulong runtimeGeneration,double now,bool resumed=false)
            where T:class,IOwnedRewiredInput
        {
            bool paired=ChannelCount!=3;
            string stage=paired?"add_five_channel_input":"factory";
            try
            {
                backend=factory();
                string refusal=backend==null?"backend_unavailable":backend.UnavailableReason;
                if(!String.IsNullOrEmpty(refusal))
                {
                    // Retry only while no device, map or subscription exists.
                    if((refusal=="manager_not_active" || refusal=="manager_not_ready") &&
                        !backend.NeedsCleanup && ++attempts<31)
                    {
                        Reason=refusal;
                        backend=null;
                        nextAttempt=now+2;
                        return false;
                    }
                    CaptureFailure(null,"factory","backend_unavailable");
                    Cancel(refusal,now);
                    return false;
                }
                started=true;
                if(!resumed) startedAt=now;
                generation=runtimeGeneration;
                if(!paired) stage="add";
                ++AddAttempts;
                backend.Add();
                if(finished) return false;
                if(!paired) stage="initial_desired_state";
                Write(default(RewiredFiveValues),Expiry(now));
                if(finished) return false;
                Status="active";
                Reason="";
                CaptureReadback(now);
                return true;
            }
            catch(Exception error)
            {
                CaptureFailure(error,stage,"public_api_exception");
                Cancel("public_creation_failed",now);
                return false;
            }
        }

        internal bool CheckRuntime(ulong runtimeGeneration,double now)
        {
            if(Expired(now)) {Cancel("window_deadline",now);return false;}
            if(runtimeGeneration!=generation) {Cancel("runtime_generation_changed",now);return false;}
            try { (backend as IRewiredRuntimeMonitor)?.CheckRuntime(); }
            catch(Exception error)
            {
                CaptureFailure(error,"runtime_monitor","public_runtime_monitor_failed");
                Cancel(String.IsNullOrEmpty(backend.FaultReason)?"public_runtime_monitor_failed":backend.FaultReason,now);
                return false;
            }
            return !finished;
        }

        internal bool CheckFeed(double now)
        {
            if(String.IsNullOrEmpty(backend.FaultReason)) return true;
            CaptureFailure(null,"backend_fault_observed","backend_fault_observed");
            Cancel(backend.FaultReason,now);
            return false;
        }

        double Expiry(double now) {return sessionInput ? now+.5 : Math.Min(startedAt+duration,now+.5);}
        internal abstract void Write(RewiredFiveValues values,double expires);
        internal void Feed(RewiredFiveValues values,double now)
        {
            if(finished) return;
            try {Write(values,Expiry(now));CaptureReadback(now);}
            catch(Exception error)
            {
                CaptureFailure(error,ChannelCount==3?"set_desired_state":"set_five_channel_input","public_api_exception");
                Cancel("public_state_failed",now);
            }
        }

        void CaptureReadback(double now)
        {
            if(finished || !captureReadback || now<nextReadback) return;
            nextReadback=now+1;
            var reader=backend as IRewiredActionReadback;
            if(reader==null) return;
            try {Readback=reader.CaptureReadback();}
            catch {Readback=new RewiredActionReadback {ChannelCount=ChannelCount,FailedFields=(1u<<(3+2*ChannelCount))-1};}
            ReadbackAtSeconds=now;
            ++ReadbackSamples;
        }

        internal void CaptureFailure(Exception error,string stage,string category)
        {
            if(Failure==null)
                Failure=(backend as IRewiredFailureDiagnostics)?.LastFailure ?? RewiredFailureInfo.Capture(error,stage,category);
        }

        public virtual void Cancel(string reason,double now)
        {
            if(finished) return;
            Reason=reason;
            finished=true;
            if(backend!=null)
            {
                // A callback can fail before the next monitored tick.
                try {if(Failure==null) Failure=(backend as IRewiredFailureDiagnostics)?.LastFailure;} catch { }
                try {Write(default(RewiredFiveValues),now);neutralRequested=true;} catch { }
                while(RemoveAttempts<2 && backend.NeedsCleanup)
                {
                    ++RemoveAttempts;
                    try {backend.Remove();}
                    catch(Exception error) {CaptureCleanupFailure(error);}
                    finally {CaptureCleanupFailure(null);}
                }
            }
            Status=backend!=null && backend.NeedsCleanup?"cleanup_unconfirmed":"complete";
        }

        void CaptureCleanupFailure(Exception error)
        {
            if(CleanupFailure!=null) return;
            try {CleanupFailure=(backend as IRewiredCleanupFailureDiagnostics)?.LastCleanupFailure;} catch { }
            if(CleanupFailure==null && error!=null)
                CleanupFailure=RewiredFailureInfo.Capture(error,"cleanup_remove","public_cleanup_failed");
        }
    }

    public sealed class RewiredInputDiagnostic : RewiredInputSession
    {
        readonly Func<IOwnedRewiredInput> factory;
        RewiredRightSample identity;

        public RewiredInputDiagnostic(Func<IOwnedRewiredInput> factory,double seconds,double deadzone,string conflictPolicy,bool captureReadback=false)
            : base(factory,seconds,deadzone,conflictPolicy,captureReadback,false)
        {
            this.factory=factory;
        }

        internal override void Write(RewiredFiveValues values,double expires)
        {
            backend.SetDesired(values.LookX,values.LookY,values.Trigger,expires);
        }
        static bool Valid(RewiredRightSample sample)
        {return sample.Available && !String.IsNullOrEmpty(sample.Identity) && sample.TriggerAxis>=1 && sample.TriggerAxis<=4 && Finite(sample.X) && Finite(sample.Y) && Finite(sample.Trigger) && Math.Abs(sample.X)<=1 && Math.Abs(sample.Y)<=1 && sample.Trigger>=0 && sample.Trigger<=1;}
        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,RewiredRightSample input,double now)
        {
            if(finished) return;
            if(!Finite(now) || (started && now<lastTick)) {Cancel("clock_invalid",lastTick);return;}lastTick=now;
            if(!enabled || !focused) {if(started) Cancel(!enabled?"session_disabled":"focus_lost",now);return;}
            if(!started)
            {
                if(!Valid(input)) {Reason=input.UnavailableReason ?? "right_source_unavailable";return;}
                if(!ControllerInput.Centered(input.X,input.Y,deadzone) || input.Trigger!=0) {Reason="right_source_not_neutral";return;}
                if(Waiting(now)) return;
                identity=input;
                Open(factory,runtimeGeneration,now);
                return;
            }
            if(!CheckRuntime(runtimeGeneration,now)) return;
            if(!Valid(input)) {Cancel("right_source_unavailable",now);return;}
            if(input.Index!=identity.Index || input.Identity!=identity.Identity || input.TriggerAxis!=identity.TriggerAxis) {Cancel("right_source_identity_or_axis_changed",now);return;}
            if(ControllerInput.Regressed(identity.Packet,input.Packet)) {Cancel("source_packet_regressed",now);return;}identity.Packet=input.Packet;
            if(!CheckFeed(now)) return;
            var values=new RewiredFiveValues {Trigger=input.Trigger};
            ControllerInput.Map(input.X,input.Y,deadzone,out values.LookX,out values.LookY);
            Feed(values,now);
        }
    }

    public sealed class RewiredOwnershipSnapshot
    {
        public object[] Nodes;
        public string Values;
        public static bool Same(RewiredOwnershipSnapshot expected,RewiredOwnershipSnapshot current)
        {
            if(expected==null || current==null || expected.Nodes==null || current.Nodes==null || expected.Values!=current.Values || expected.Nodes.Length!=current.Nodes.Length) return false;
            for(int i=0;i<expected.Nodes.Length;++i) if(!Object.ReferenceEquals(expected.Nodes[i],current.Nodes[i])) return false;
            return true;
        }
        // Called only after the existing comparison refuses. Cached values only;
        // no target getters, messages, node names or observed values are exposed.
        public static string Mismatch(RewiredOwnershipSnapshot expected,RewiredOwnershipSnapshot current)
        {
            if(expected==null || current==null || expected.Nodes==null || current.Nodes==null)return "snapshot_unavailable";
            if(expected.Values!=current.Values)return "snapshot_values_changed";
            if(expected.Nodes.Length!=current.Nodes.Length)return "snapshot_node_count_changed";
            for(int i=0;i<expected.Nodes.Length;++i)if(!Object.ReferenceEquals(expected.Nodes[i],current.Nodes[i]))return "snapshot_reference_changed";
            return "snapshot_comparison_disagreed";
        }
    }
}
