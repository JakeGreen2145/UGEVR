using System;
using Valve.VR;

namespace Ugevr
{

    public sealed class RewiredFiveInputDiagnostic : RewiredInputSession
    {
        readonly Func<IOwnedFiveRewiredInput> factory;
        internal CameraShortcuts Shortcuts;
        internal MovementConversion Movement;
        internal MotionSticks Motion;
        readonly string profile;
        internal string CallbackTiming()
        {
            var adapter=backend as PublicOwnedRewiredInput;
            return adapter==null?"":adapter.CallbackTiming();
        }
        RewiredPairSample candidate,identity;
        ulong candidateGeneration;
        bool resumeRequested,expiredSourceRemoved,trackingRemoved;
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
        internal override int ChannelCount {get {return PublicOwnedRewiredInput.PairChannels(profile).Count;}}
        internal override void Write(RewiredFiveValues values,double expires)
        {
            ((IOwnedFiveRewiredInput)backend).SetDesired(values,expires);
        }
        public RewiredFiveInputDiagnostic(Func<IOwnedFiveRewiredInput> factory,double seconds,double deadzone,string conflictPolicy,bool captureReadback=false,string profile=PublicOwnedRewiredInput.FiveChannelProfile,bool sessionInput=false)
            : base(factory,seconds,deadzone,conflictPolicy,captureReadback,sessionInput)
        {
            if(!PublicOwnedRewiredInput.IsPairProfile(profile))throw new ArgumentException("Unknown paired Rewired profile.");
            this.profile=profile;
            this.factory=factory;
        }
        bool Hand(RewiredHandSample h,ETrackedControllerRole role)
        {return h.Index<OpenVR.k_unMaxTrackedDeviceCount && h.Role==role && !String.IsNullOrEmpty(h.Identity) && h.Identity.Length<=256 && OpenVrRewiredPairReader.MatchesProfile(profile,h) && Finite(h.X) && Finite(h.Y) && Math.Abs(h.X)<=1 && Math.Abs(h.Y)<=1;}
        bool Valid(RewiredPairSample p,double now)
        {return p.Available && p.Profile==profile && Hand(p.Left,ETrackedControllerRole.LeftHand) && Hand(p.Right,ETrackedControllerRole.RightHand) && p.Left.Index!=p.Right.Index && p.Left.Identity!=p.Right.Identity && Finite(p.Right.Trigger) && p.Right.Trigger>=0 && p.Right.Trigger<=1 && Finite(p.StartedAt) && Finite(p.CompletedAt) && p.CompletedAt>=p.StartedAt && p.CompletedAt-p.StartedAt<=OpenVrRewiredPairReader.MaximumQuerySeconds && now>=p.CompletedAt && now-p.CompletedAt<=OpenVrRewiredPairReader.MaximumQuerySeconds;}
        static bool Same(RewiredHandSample a,RewiredHandSample b) {return a.Index==b.Index && a.Role==b.Role && a.Identity==b.Identity && a.Model==b.Model && a.Signature==b.Signature;}
        static bool Same(RewiredPairSample a,RewiredPairSample b) {return Same(a.Left,b.Left) && Same(a.Right,b.Right) && a.Profile==b.Profile;}
        static bool Packets(RewiredPairSample old,RewiredPairSample current)
        {return !ControllerInput.Regressed(old.Left.Packet,current.Left.Packet) && !ControllerInput.Regressed(old.Right.Packet,current.Right.Packet);}
        bool Neutral(RewiredPairSample p)
        {return p.Left.Pressed==0 && p.Right.Pressed==0 && p.Right.Trigger==0 && ControllerInput.Centered(p.Left.X,p.Left.Y,deadzone) && ControllerInput.Centered(p.Right.X,p.Right.Y,deadzone);}
        void Reset(string reason) {NeutralReads=0;candidate=new RewiredPairSample();candidateGeneration=0;Reason=reason;}
        internal RewiredFiveInputDiagnostic PauseForLoading(double now,ulong runtimeGeneration,bool afterConfirm=false)
        {
            if(!sessionInput || !RepeatResume || !Started) return null;
            bool eligible=Finite(now) && now>=lastTick && generation==runtimeGeneration &&
                runtimeGeneration!=0 && ResumeCount<Int32.MaxValue;
            Cancel(afterConfirm?"menu_confirm":"loading_camera",now);
            return eligible && CleanRemoval ? Replacement(now,ResumeCount+1,recoveryGeneration) : null;
        }

        bool RemovedOnce {get {return neutralRequested && RemoveAttempts==1 && CleanupFailure==null && !backend.NeedsCleanup;}}
        bool CleanRemoval {get {return RemovedOnce && Failure==null && String.IsNullOrEmpty(backend.FaultReason);}}

        RewiredFiveInputDiagnostic Replacement(double now,int resumes,ulong recovery)
        {
            return new RewiredFiveInputDiagnostic(factory,duration,deadzone,"refuse",captureReadback,profile,sessionInput)
            {
                ResumeCount=resumes,RepeatResume=RepeatResume,startedAt=this.startedAt,identity=this.identity,
                lastTick=now,hasTick=true,recoveryGeneration=recovery,
                Movement=Movement,Motion=Motion?.Fresh(),Shortcuts=Shortcuts?.Fresh()
            };
        }

        internal void TrackingLost(ulong runtimeGeneration,double now)
        {
            if(!sessionInput || !RepeatResume || !Started) return;
            if(!Finite(now) || now<lastTick) {Cancel("clock_invalid",lastTick);return;}
            lastTick=now;
            if(runtimeGeneration!=generation) {Cancel("runtime_generation_changed",now);return;}
            Cancel("tracking_lost",now);
            trackingRemoved=CleanRemoval;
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
            resumeRequested=CleanRemoval || (repeat && RemovedOnce && SourceRefreshExpired());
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
            return Replacement(now,ResumeCount+1,0);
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
            return Replacement(now,ResumeCount,generation);
        }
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
                if(Waiting(now))return;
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
                identity=input;
                if(!Open(factory,runtimeGeneration,now,Resumed) && !finished) Reset(Reason);
                return;
            }
            if(!CheckRuntime(runtimeGeneration,now)) return;
            if(!Valid(input,now)) {Cancel("pair_source_unavailable:"+(input.UnavailableReason ?? "validation_failed"),now);return;}
            if(!Same(identity,input)) {Cancel("pair_source_identity_or_context_changed",now);return;}
            if(input.CompletedAt<=identity.CompletedAt || input.StartedAt<identity.CompletedAt) {Cancel("pair_query_not_new",now);return;}
            if(!Packets(identity,input)) {Cancel("pair_packet_regressed",now);return;}identity=input;
            if(!CheckFeed(now))
            {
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
            var move=input.Left.Stick(deadzone);
            var look=input.Right.Stick(deadzone);
            if(!reserved && sessionInput && Shortcuts!=null && Shortcuts.Consume(input.Right.Pressed,input.Left.X,input.Left.Y,
                input.Right.X,input.Right.Y,Neutral(input),input.Left.Pressed==0 && input.Right.Trigger==0,now)) reserved=true;
            if(sessionInput && (Motion!=null || Movement!=null))
            {
                // Menu navigation always follows the original filtered left stick.
                values.UiX=move.X;
                values.UiY=move.Y;
                ControllerInput.Route(ref move,ref look,reserved,Motion,Movement,generation,now);
            }
            if(reserved) values=new RewiredFiveValues();
            else
            {
                values.MoveX=move.X;
                values.MoveY=move.Y;
                values.LookX=look.X;
                values.LookY=look.Y;
            }
            if(!values.Confirm) confirmQueuedAt=-1;
            else if(confirmQueuedAt<0) confirmQueuedAt=backend.AppliedUpdates;
            Feed(values,now);
        }

        public override void Cancel(string reason,double now)
        {
            resumeRequested=false;
            validatedExpiry=expiredSourceRemoved=trackingRemoved=false;
            if(finished) return;
            base.Cancel(reason,now);
            expiredSourceRemoved=sessionInput && RepeatResume && started && reason=="source_expired_or_clock_invalid" &&
                RemovedOnce && SourceRefreshExpired();
        }
    }
}
