using System;
using Valve.VR;

namespace Ugevr
{

    public sealed class RewiredFiveInputDiagnostic
    {
        readonly Func<IOwnedFiveRewiredInput> factory;
        readonly RewiredManagerWait managerWait=new RewiredManagerWait();
        readonly double duration,deadzone;
        readonly bool sessionInput;
        internal CameraShortcuts Shortcuts;
        internal MovementConversion Movement;
        internal MotionSticks Motion;
        bool Expired(double now) {return !sessionInput && now-startedAt>=duration;}
        double SampleExpiry(double now) {return sessionInput ? now+.5 : Math.Min(startedAt+duration,now+.5);}
        readonly bool captureReadback;
        readonly string profile;
        IOwnedFiveRewiredInput backend;
        internal string CallbackTiming()
        {
            var adapter=backend as PublicOwnedRewiredInput;
            return adapter==null?"":adapter.CallbackTiming();
        }
        RewiredPairSample candidate,identity;
        ulong candidateGeneration,generation;
        double startedAt,lastTick,nextReadback;
        bool started,finished,hasTick;
        bool resumeRequested,neutralRequested,expiredSourceRemoved,trackingRemoved;
        internal bool RepeatResume;
        bool validatedExpiry;
        int confirmQueuedAt=-1;
        internal bool ConfirmDelivered {get {return Started && confirmQueuedAt>=0 && backend.AppliedUpdates>confirmQueuedAt;}}
        ulong recoveryGeneration;
        internal bool ExpiryRecovery {get {return recoveryGeneration!=0;}}
        public int ResumeCount {get;private set;}
        public bool Resumed {get {return ResumeCount!=0 || ExpiryRecovery;}}
        public const int RequiredNeutralReads=3;
        public int NeutralReads {get;private set;}
        public string Status {get;private set;}
        public string Reason {get;private set;}
        public RewiredFailureInfo Failure {get;private set;}
        public RewiredFailureInfo CleanupFailure {get;private set;}
        public RewiredActionReadback Readback {get;private set;}
        public int ReadbackSamples {get;private set;}
        public double ReadbackAtSeconds {get;private set;}
        public int AddAttempts {get;private set;}
        public int RemoveAttempts {get;private set;}
        public bool Started {get {return started && !finished;}}
        public bool Complete {get {return finished;}}
        internal string FeedState
        {
            get
            {
                if(Status=="cleanup_unconfirmed") return Status;
                if(finished) return expiredSourceRemoved?"expired":"stopped";
                if(ExpiryRecovery) return Started?"recovered":"recovering";
                return Started?"active":"waiting";
            }
        }
        internal int ChannelCount {get {return PublicOwnedRewiredInput.PairChannels(profile).Count;}}
        public int AppliedUpdates {get {return backend==null?0:backend.AppliedUpdates;}}
        public string CleanupStatus {get {return backend==null?"not_created":backend.CleanupStatus;}}
        public RewiredFiveInputDiagnostic(Func<IOwnedFiveRewiredInput> factory,double seconds,double deadzone,string conflictPolicy,bool captureReadback=false,string profile=PublicOwnedRewiredInput.FiveChannelProfile,bool sessionInput=false)
        {
            if(factory==null || (!sessionInput && (!Finite(seconds) || seconds<5 || seconds>300)) || !Finite(deadzone) || deadzone<.1 || deadzone>.8 || conflictPolicy!="refuse") throw new ArgumentException("Five-channel input requires duration5..300, deadzone.1...8 and refuse policy.");
            if(!PublicOwnedRewiredInput.IsPairProfile(profile))throw new ArgumentException("Unknown paired Rewired profile.");
            this.profile=profile;
            this.sessionInput=sessionInput;this.factory=factory;duration=seconds;this.deadzone=deadzone;this.captureReadback=captureReadback;Status="waiting_neutral";Reason="";
        }
        static bool Finite(double v) {return !Double.IsNaN(v) && !Double.IsInfinity(v);}
        bool Hand(RewiredHandSample h,ETrackedControllerRole role)
        {return h.Index<OpenVR.k_unMaxTrackedDeviceCount && h.Role==role && !String.IsNullOrEmpty(h.Identity) && h.Identity.Length<=256 && OpenVrRewiredPairReader.MatchesProfile(profile,h) && Finite(h.X) && Finite(h.Y) && Math.Abs(h.X)<=1 && Math.Abs(h.Y)<=1;}
        bool Valid(RewiredPairSample p,double now)
        {return p.Available && p.Profile==profile && Hand(p.Left,ETrackedControllerRole.LeftHand) && Hand(p.Right,ETrackedControllerRole.RightHand) && p.Left.Index!=p.Right.Index && p.Left.Identity!=p.Right.Identity && Finite(p.Right.Trigger) && p.Right.Trigger>=0 && p.Right.Trigger<=1 && Finite(p.StartedAt) && Finite(p.CompletedAt) && p.CompletedAt>=p.StartedAt && p.CompletedAt-p.StartedAt<=OpenVrRewiredPairReader.MaximumQuerySeconds && now>=p.CompletedAt && now-p.CompletedAt<=OpenVrRewiredPairReader.MaximumQuerySeconds;}
        static bool Same(RewiredHandSample a,RewiredHandSample b) {return a.Index==b.Index && a.Role==b.Role && a.Identity==b.Identity && a.Model==b.Model && a.Signature==b.Signature;}
        static bool Same(RewiredPairSample a,RewiredPairSample b) {return Same(a.Left,b.Left) && Same(a.Right,b.Right) && a.Profile==b.Profile;}
        static bool Packets(RewiredPairSample old,RewiredPairSample current) {return unchecked(current.Left.Packet-old.Left.Packet)<=0x7fffffffu && unchecked(current.Right.Packet-old.Right.Packet)<=0x7fffffffu;}
        bool Neutral(RewiredPairSample p) {return p.Left.Pressed==0 && p.Right.Pressed==0 && p.Right.Trigger==0 && Math.Sqrt(p.Left.X*p.Left.X+p.Left.Y*p.Left.Y)<=deadzone && Math.Sqrt(p.Right.X*p.Right.X+p.Right.Y*p.Right.Y)<=deadzone;}
        void Reset(string reason) {NeutralReads=0;candidate=new RewiredPairSample();candidateGeneration=0;Reason=reason;}
        internal RewiredFiveInputDiagnostic PauseForLoading(double now,ulong runtimeGeneration,bool afterConfirm=false)
        {
            if(!sessionInput || !RepeatResume || !Started) return null;
            bool eligible=Finite(now) && now>=lastTick && generation==runtimeGeneration &&
                runtimeGeneration!=0 && ResumeCount<Int32.MaxValue;
            Cancel(afterConfirm?"menu_confirm":"loading_camera",now);
            if(!eligible || !neutralRequested || CleanupFailure!=null || Failure!=null ||
                RemoveAttempts!=1 || backend.NeedsCleanup || !String.IsNullOrEmpty(backend.FaultReason)) return null;
            return new RewiredFiveInputDiagnostic(factory,duration,deadzone,"refuse",captureReadback,profile,true)
            {
                ResumeCount=ResumeCount+1,RepeatResume=true,startedAt=this.startedAt,identity=this.identity,
                lastTick=now,hasTick=true,recoveryGeneration=this.recoveryGeneration,
                Movement=this.Movement,Motion=Motion?.Fresh(),Shortcuts=Shortcuts==null?null:Shortcuts.Fresh()
            };
        }

        internal void TrackingLost(ulong runtimeGeneration,double now)
        {
            if(!sessionInput || !RepeatResume || !Started) return;
            if(!Finite(now) || now<lastTick) {Cancel("clock_invalid",lastTick);return;}
            lastTick=now;
            if(runtimeGeneration!=generation) {Cancel("runtime_generation_changed",now);return;}
            Cancel("tracking_lost",now);
            trackingRemoved=neutralRequested && RemoveAttempts==1 && CleanupFailure==null &&
                Failure==null && !backend.NeedsCleanup && String.IsNullOrEmpty(backend.FaultReason);
        }

        internal void DisableForResume(double now)
        {
            bool repeat=sessionInput && RepeatResume;
            if(repeat && !started && !finished)
            {
                Reset("session_disabled");
                if(ExpiryRecovery && Finite(now) && now>=lastTick && ResumeCount<Int32.MaxValue)
                {
                    lastTick=now;
                    resumeRequested=true;
                }
                return;
            }
            // A callback may already have neutralized an expired feed and the policy
            // removed it before the user requested disable. Never retry from Tick.
            bool alreadyRemoved=repeat && (expiredSourceRemoved || trackingRemoved) && ResumeCount<Int32.MaxValue;
            bool eligible=Started && (!Resumed || (repeat && ResumeCount<Int32.MaxValue)) && !Expired(now);
            Cancel("session_disabled",now);
            if(!Finite(now) || now<lastTick || !(alreadyRemoved || eligible)) return;
            lastTick=now;
            resumeRequested=neutralRequested && CleanupFailure==null && RemoveAttempts==1 && !backend.NeedsCleanup &&
                ((Failure==null && String.IsNullOrEmpty(backend.FaultReason)) ||
                 (repeat && SourceRefreshExpired()));
        }
        bool SourceRefreshExpired()
        {
            return Failure!=null && Failure.Stage=="runtime_callback" && Failure.Category=="source_refresh_expired" &&
                backend.FaultReason=="source_expired_or_clock_invalid";
        }
        internal RewiredFiveInputDiagnostic ResumeOnce(double now)
        {
            if(!resumeRequested) return null;
            resumeRequested=false;
            if(!Finite(now) || now<lastTick || Expired(now)) return null;
            return new RewiredFiveInputDiagnostic(factory,duration,deadzone,"refuse",captureReadback,profile,sessionInput)
                {ResumeCount=ResumeCount+1,RepeatResume=RepeatResume,startedAt=this.startedAt,identity=this.identity,lastTick=now,hasTick=true,
                    Movement=this.Movement,Motion=Motion?.Fresh(),Shortcuts=Shortcuts==null?null:Shortcuts.Fresh()};
        }
        // Only a clean callback timeout observed after validating this tick's
        // controller pair may start a replacement in the same VR generation.
        internal RewiredFiveInputDiagnostic TakeExpiryRecovery(double now)
        {
            if(!validatedExpiry) return null;
            validatedExpiry=false;
            if(!expiredSourceRemoved || ExpiryRecovery || generation==0 || !Finite(now) || now<lastTick)
                return null;
            expiredSourceRemoved=false;
            return new RewiredFiveInputDiagnostic(factory,duration,deadzone,"refuse",captureReadback,profile,sessionInput)
            {
                ResumeCount=this.ResumeCount, RepeatResume=true, recoveryGeneration=generation,
                startedAt=this.startedAt, identity=this.identity, lastTick=now, hasTick=true,
                Movement=this.Movement,Motion=Motion?.Fresh(),Shortcuts=Shortcuts==null?null:Shortcuts.Fresh()
            };
        }
        void Map(double x,double y,out double ox,out double oy)
        {double length=Math.Sqrt(x*x+y*y);ox=oy=0;if(length<=deadzone) return;double scale=Math.Min(1,(length-deadzone)/(1-deadzone))/length;ox=x*scale;oy=y*scale;}
        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,RewiredPairSample input,double now,
            Func<RewiredPairSample,bool,bool> reserveForPanel=null)
        {
            if(finished) return;
            if(!Finite(now) || hasTick && now<lastTick) {if(started || Resumed) Cancel("clock_invalid",lastTick);else Reset("clock_invalid");return;}
            hasTick=true;lastTick=now;
            if(ExpiryRecovery && !started && (runtimeGeneration!=recoveryGeneration || !focused))
            {
                Cancel(!focused?"focus_lost":"runtime_generation_changed",now);
                return;
            }
            if(Resumed && !started && Expired(now)) {Cancel("window_deadline",now);return;}
            if(!enabled || !focused) {if(started) Cancel(!enabled?"session_disabled":"focus_lost",now);else Reset(!enabled?"session_disabled":"focus_lost");return;}
            if(!started)
            {
                if(managerWait.Waiting(now))return;
                if(Resumed && Valid(input,now))
                {
                    if(!Same(identity,input)) {Cancel("pair_source_identity_or_context_changed",now);return;}
                    if(input.CompletedAt<=identity.CompletedAt || input.StartedAt<identity.CompletedAt) {Cancel("pair_query_not_new",now);return;}
                    if(!Packets(identity,input)) {Cancel("pair_packet_regressed",now);return;}
                    identity=input;
                }
                if(runtimeGeneration==0 || !Valid(input,now) || !Neutral(input)) {Reset(!Valid(input,now)?input.UnavailableReason ?? "pair_source_unavailable":!Neutral(input)?"pair_not_neutral":"runtime_generation_unavailable");return;}
                if(NeutralReads!=0 && (input.CompletedAt<=candidate.CompletedAt || input.StartedAt<candidate.CompletedAt)) {Reset("pair_query_not_new");return;}
                if(NeutralReads!=0 && Same(candidate,input) && candidateGeneration==runtimeGeneration && !Packets(candidate,input)) {Reset("pair_packet_regressed");return;}
                if(NeutralReads==0 || !Same(candidate,input) || candidateGeneration!=runtimeGeneration) NeutralReads=1;else ++NeutralReads;
                candidate=input;candidateGeneration=runtimeGeneration;Reason="neutral_pair_admission_pending";
                if(NeutralReads<RequiredNeutralReads) return;
                try
                {
                    backend=factory();
                    if(backend!=null && managerWait.Defer(backend.UnavailableReason,backend.NeedsCleanup,now))
                    {
                        Reset(backend.UnavailableReason);backend=null;return;
                    }
                    if(backend==null || !String.IsNullOrEmpty(backend.UnavailableReason)) {CaptureFailure(null,"factory","backend_unavailable");Cancel(backend==null?"backend_unavailable":backend.UnavailableReason,now);return;}
                    started=true;if(!Resumed) startedAt=now;identity=input;generation=runtimeGeneration;
                    ++AddAttempts;backend.Add();backend.SetDesired(new RewiredFiveValues(),SampleExpiry(now));Status="active";Reason="";CaptureReadback(now);
                }
                catch(Exception error) {CaptureFailure(error,"add_five_channel_input","public_api_exception");Cancel("public_creation_failed",now);}return;
            }
            if(Expired(now)) {Cancel("window_deadline",now);return;}
            if(generation!=runtimeGeneration) {Cancel("runtime_generation_changed",now);return;}
            var monitor=backend as IRewiredRuntimeMonitor;
            if(monitor!=null) try {monitor.CheckRuntime();}catch(Exception error) {CaptureFailure(error,"runtime_monitor","public_runtime_monitor_failed");Cancel(String.IsNullOrEmpty(backend.FaultReason)?"public_runtime_monitor_failed":backend.FaultReason,now);return;}
            if(!Valid(input,now)) {Cancel("pair_source_unavailable:"+(input.UnavailableReason ?? "validation_failed"),now);return;}
            if(!Same(identity,input)) {Cancel("pair_source_identity_or_context_changed",now);return;}
            if(input.CompletedAt<=identity.CompletedAt || input.StartedAt<identity.CompletedAt) {Cancel("pair_query_not_new",now);return;}
            if(!Packets(identity,input)) {Cancel("pair_packet_regressed",now);return;}identity=input;
            if(!String.IsNullOrEmpty(backend.FaultReason))
            {
                CaptureFailure(null,"backend_fault_observed","backend_fault_observed");
                Cancel(backend.FaultReason,now);
                validatedExpiry=expiredSourceRemoved;
                return;
            }
            bool reserved = false;
            try { reserved = sessionInput && reserveForPanel != null && reserveForPanel(input, Neutral(input)); }
            catch (Exception error)
            {
                CaptureFailure(error, "panel_input", "panel_input_failed");
                Cancel("panel_input_failed", now);
                return;
            }
            var values=new RewiredFiveValues {Trigger=input.Right.Trigger,
                Pause=PublicOwnedRewiredInput.HasPause(profile) &&
                      (input.Left.Pressed & (1UL<<(int)EVRButtonId.k_EButton_A))!=0,
                Confirm=PublicOwnedRewiredInput.HasConfirm(profile) &&
                        (input.Right.Pressed & (1UL<<(int)EVRButtonId.k_EButton_A))!=0};
            Map(input.Left.X,input.Left.Y,out values.MoveX,out values.MoveY);Map(input.Right.X,input.Right.Y,out values.LookX,out values.LookY);
            if(!reserved && sessionInput && Shortcuts!=null && Shortcuts.Consume(input.Right.Pressed,input.Left.X,input.Left.Y,
                input.Right.X,input.Right.Y,Neutral(input),input.Left.Pressed==0 && input.Right.Trigger==0,now)) reserved=true;
            if(sessionInput && (Motion!=null || Movement!=null))
            {
                // Menu navigation always follows the original filtered left stick.
                values.UiX=values.MoveX;
                values.UiY=values.MoveY;
                if(Motion!=null)
                    Motion.Apply(now,reserved,input.Left.Pressed,input.Left.Forward,input.Right.Pressed,input.Right.Forward,
                        ref values.MoveX,ref values.MoveY,ref values.LookX,ref values.LookY);
                if(!reserved && Movement!=null) Movement.Apply(generation,now,ref values.MoveX,ref values.MoveY);
            }
            if(reserved) values=new RewiredFiveValues();
            if(!values.Confirm) confirmQueuedAt=-1;
            else if(confirmQueuedAt<0) confirmQueuedAt=backend.AppliedUpdates;
            try {backend.SetDesired(values,SampleExpiry(now));CaptureReadback(now);}catch(Exception error) {CaptureFailure(error,"set_five_channel_input","public_api_exception");Cancel("public_state_failed",now);}
        }
        void CaptureReadback(double now)
        {
            if(!captureReadback || now<nextReadback) return;nextReadback=now+1;var reader=backend as IRewiredActionReadback;if(reader==null) return;
            try {Readback=reader.CaptureReadback();}catch {Readback=new RewiredActionReadback {ChannelCount=ChannelCount,FailedFields=(1u<<(3+2*ChannelCount))-1};}
            ReadbackAtSeconds=now;++ReadbackSamples;
        }
        void CaptureFailure(Exception error,string stage,string category)
        {if(Failure!=null) return;var d=backend as IRewiredFailureDiagnostics;Failure=d!=null && d.LastFailure!=null?d.LastFailure:RewiredFailureInfo.Capture(error,stage,category);}
        public void Cancel(string reason,double now)
        {
            resumeRequested=false;
            validatedExpiry=expiredSourceRemoved=trackingRemoved=false;
            if(finished) return;Reason=reason;finished=true;
            if(backend!=null)
            {
                try {var details=backend as IRewiredFailureDiagnostics;if(Failure==null && details!=null && details.LastFailure!=null)Failure=details.LastFailure;}catch { }
                try {backend.SetDesired(new RewiredFiveValues(),now);neutralRequested=true;}catch {}
                for(int i=0;i<2 && backend.NeedsCleanup;++i) {++RemoveAttempts;try {backend.Remove();}catch(Exception error) {CaptureCleanupFailure(error);}finally {CaptureCleanupFailure(null);}}
            }
            Status=backend!=null && backend.NeedsCleanup?"cleanup_unconfirmed":"complete";
            expiredSourceRemoved=sessionInput && RepeatResume && started && reason=="source_expired_or_clock_invalid" &&
                neutralRequested && RemoveAttempts==1 && CleanupFailure==null && !backend.NeedsCleanup && SourceRefreshExpired();
        }
        void CaptureCleanupFailure(Exception error)
        {
            try {if(CleanupFailure!=null)return;var details=backend as IRewiredCleanupFailureDiagnostics;
                if(details!=null && details.LastCleanupFailure!=null)CleanupFailure=details.LastCleanupFailure;
                else if(error!=null)CleanupFailure=RewiredFailureInfo.Capture(error,"cleanup_remove","public_cleanup_failed");}catch { }
        }
    }
}
