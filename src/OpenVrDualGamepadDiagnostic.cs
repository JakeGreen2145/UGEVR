using System;
using Valve.VR;

namespace Ugevr
{
    public struct OwnedDualPadState
    {
        public OwnedPadState Pad;
        public double LookX,LookY,RightTrigger;
        public bool SouthDown,EastDown,StartDown;
        public bool Neutral {get {return !StartDown && RightTrigger==0 && !EastDown && !SouthDown && Pad.Neutral && Math.Abs(LookX)<.001 && Math.Abs(LookY)<.001;}}

        internal bool Matches(OwnedDualPadState other,double tolerance)
        {
            return Pad.ButtonDown==other.Pad.ButtonDown && SouthDown==other.SouthDown &&
                EastDown==other.EastDown && StartDown==other.StartDown &&
                Same(Pad.X,other.Pad.X,tolerance) && Same(Pad.Y,other.Pad.Y,tolerance) &&
                Same(LookX,other.LookX,tolerance) && Same(LookY,other.LookY,tolerance) &&
                Same(RightTrigger,other.RightTrigger,tolerance);
        }
        static bool Same(double a,double b,double tolerance) {return a==b || Math.Abs(a-b)<tolerance;}

        internal static OwnedDualPadState FromSticks(ControllerStick move,ControllerStick look)
        {
            return new OwnedDualPadState {Pad=new OwnedPadState {X=move.X,Y=move.Y},LookX=look.X,LookY=look.Y};
        }
    }
    public interface IOwnedDualGamepad : IOwnedGamepad
    {
        bool CleanupConfirmed {get;}
        OwnedDualPadState ReadDual();
        void QueueDual(bool down,double moveX,double moveY,double lookX,double lookY,bool south=false,bool east=false,double rightTrigger=0,bool pause=false);
    }
    public sealed class OpenVrDualGamepadDiagnostic : OwnedGamepadSession
    {
        readonly Func<IOwnedDualGamepad> factory;
        readonly double lookDeadzone;
        CameraShortcuts shortcuts;
        internal bool SupportsRightTriggerShortcuts {get {return sessionInput && analog && !rightConfirm;}}
        internal CameraShortcuts Shortcuts
        {
            get {return shortcuts;}
            set
            {
                if(value!=null && value.UsesRightTrigger && !SupportsRightTriggerShortcuts)
                    throw new ArgumentException("RT shortcuts require paired analog gameplay without menu-trigger Confirm.");
                shortcuts=value;
            }
        }
        internal MovementConversion Movement;
        internal MotionSticks Motion;
        internal Func<LegacyPairSample, bool, double, bool> ReservePanelInput { get; set; }
        internal override IOwnedGamepad CreatePad() {return factory();}
        internal override OwnedDualPadState ReadState() {return ((IOwnedDualGamepad)pad).ReadDual();}
        internal override void WriteState(OwnedDualPadState state)
        {
            ((IOwnedDualGamepad)pad).QueueDual(state.Pad.ButtonDown,state.Pad.X,state.Pad.Y,state.LookX,state.LookY,
                state.SouthDown,state.EastDown,state.RightTrigger,state.StartDown);
        }
        internal PublicOwnedGamepad FeedbackOwner(uint left, uint right)
        {
            return started && !ending && !finished && sessionInput &&
                source.Left.Index == left && source.Right.Index == right ? pad as PublicOwnedGamepad : null;
        }
        LegacyPairSample source;
        readonly bool triggerConfirm,triggerCancel,analog,rightConfirm;
        enum MenuGesture { Ready, OtherAction, Pulling, Pressed, HoldingPause, Releasing }
        MenuGesture gesture;
        const double TriggerNeutral=.02;
        double pauseSince,lastPauseSample;
        bool retryPending;
        double retryAfter;
        string firstAddFailure;
        public const int RequiredNeutralReads=3;
        internal bool RepeatResume;
        bool resumeConsumed,restartRequested;
        // Focus or tracking alone must never recreate a device. Only an explicit
        // disable can arm recovery, including while neutral release drains.
        bool Interrupted {get {return Reason=="focus_lost" || Reason=="tracking_lost" || Reason=="camera_lost";}}
        internal bool RestartAvailable {get {return sessionInput && RepeatResume && started && ending && Interrupted && CanResume;}}
        public int ResumeCount {get;private set;}
        public bool Resumed {get {return ResumeCount!=0;}}
        internal bool CanResume {get {return !resumeConsumed && (!Resumed || (sessionInput && RepeatResume && ResumeCount<Int32.MaxValue));}}
        public override string CleanupStatus {get {return base.CleanupStatus+
            (GameplayRefusal==null?"":";gameplayRefusal="+GameplayRefusal)+
            (firstAddFailure==null?"":";firstAddCleanup="+firstAddFailure);}}
        public OpenVrDualGamepadDiagnostic(Func<IOwnedDualGamepad> factory,double seconds,double deadzone,string conflictPolicy,bool triggerConfirm=false,bool sessionInput=false,bool triggerCancel=false,bool analog=false,bool rightConfirm=false)
            : this(factory,seconds,deadzone,conflictPolicy,triggerConfirm,sessionInput,triggerCancel,analog,rightConfirm,false) {}

        internal OpenVrDualGamepadDiagnostic(Func<IOwnedDualGamepad> factory,double seconds,double deadzone,string conflictPolicy,bool triggerConfirm,bool sessionInput,bool triggerCancel,bool analog,bool rightConfirm,bool triggerInteract)
            : this(factory,seconds,deadzone,deadzone,conflictPolicy,triggerConfirm,sessionInput,triggerCancel,analog,rightConfirm,triggerInteract)
        {
            // Preserve the double-precision limit for existing single-radius callers.
            if(deadzone>.8) throw new ArgumentOutOfRangeException("deadzone");
        }

        readonly bool triggerInteract;
        internal OpenVrDualGamepadDiagnostic(Func<IOwnedDualGamepad> factory,double seconds,double deadzone,double lookDeadzone,string conflictPolicy,bool triggerConfirm,bool sessionInput,bool triggerCancel,bool analog,bool rightConfirm,bool triggerInteract=false)
            : base(factory,seconds,deadzone,conflictPolicy,sessionInput)
        {
            if(triggerInteract && (triggerConfirm || sessionInput)) throw new ArgumentException("Trigger interact requires the standalone diagnostic.");
            this.triggerInteract=triggerInteract;
            if(analog && !triggerCancel) throw new ArgumentException("Analog input requires paired triggers.");
            if(rightConfirm && !analog) throw new ArgumentException("Right-hand confirm requires analog input.");
            this.rightConfirm=rightConfirm;
            this.analog=analog;
            if(triggerCancel && !triggerConfirm) throw new ArgumentException("Paired triggers require confirm.");
            this.triggerCancel=triggerCancel;this.triggerConfirm=triggerConfirm;
            if(!ValidRadius(lookDeadzone)) throw new ArgumentOutOfRangeException("lookDeadzone");
            this.lookDeadzone=lookDeadzone;
            this.factory=factory;
        }
        // OpenXR axes and explicitly selected radii are floats. Keep the exact
        // single-precision upper endpoint for an at-radius sample.
        static bool ValidRadius(double value) {return value>=.1 && (value<=.8 || value==.8f);}
        bool Valid(LegacyPairSample pair)
        {return pair.ValidSticks() && (!analog || (pair.Right.Trigger>=0 && pair.Right.Trigger<=1));}
        bool Neutral(LegacyPairSample input)
        {return (!analog || input.Right.Trigger<=TriggerNeutral) && input.Neutral(deadzone,lookDeadzone);}
        // A modified pull owns both hands until release. A preceding gameplay
        // action or camera gesture cannot turn into Confirm midway through.
        bool ConsumeMenuGesture(LegacyPairSample input,double now,out bool south,out bool pause)
        {
            const ulong menu=1UL<<(int)EVRButtonId.k_EButton_ApplicationMenu;
            const ulong click=1UL<<(int)EVRButtonId.k_EButton_Axis1;
            south=pause=false;
            if(Neutral(input))
            {
                gesture=MenuGesture.Ready;
                return false; // Let camera shortcuts release their own latch.
            }
            bool modified=(input.Right.Pressed & menu)!=0;
            bool centered=input.Left.X*input.Left.X+input.Left.Y*input.Left.Y<=.04 &&
                input.Right.X*input.Right.X+input.Right.Y*input.Right.Y<=.04;
            bool isolated=modified && centered && (input.Right.Pressed & ~(menu|click))==0 && input.Left.Pressed==0;
            double pressure=input.Right.Trigger;
            bool pauseChord=centered && input.Right.Pressed==menu && input.Left.Pressed==click && pressure<=TriggerNeutral;
            if(gesture==MenuGesture.Ready && pauseChord)
            {
                gesture=MenuGesture.HoldingPause;
                pauseSince=lastPauseSample=now;
            }
            if(gesture==MenuGesture.HoldingPause)
            {
                // A missed sample cannot complete a hold or repeat Start.
                if(!pauseChord || now-lastPauseSample>.2) gesture=MenuGesture.Releasing;
                else pause=now-pauseSince>=1;
                lastPauseSample=now;
                return true;
            }
            if(gesture==MenuGesture.Ready)
            {
                if(!isolated) gesture=MenuGesture.OtherAction;
                else if(pressure>TriggerNeutral || (input.Right.Pressed & click)!=0) gesture=MenuGesture.Pulling;
                else return false;
            }
            if(gesture==MenuGesture.OtherAction) return false;
            if(!isolated || pressure<=TriggerNeutral) gesture=MenuGesture.Releasing;
            if(gesture==MenuGesture.Pulling && pressure>=.8) gesture=MenuGesture.Pressed;
            if(gesture==MenuGesture.Pressed && pressure<.6) gesture=MenuGesture.Releasing;
            south=gesture==MenuGesture.Pressed;
            return true;
        }
        internal bool CleanupConfirmed {get {return pad!=null && ((IOwnedDualGamepad)pad).CleanupConfirmed;}}
        internal OpenVrDualGamepadDiagnostic ResumeOnce(double now,ulong sceneGeneration=0)
        {
            bool scene=Reason=="camera_lost" && sceneGeneration!=0 && generation==sceneGeneration &&
                RestartAvailable && RemoveAttempts==1;
            if(!CanResume || !finished || !ReleaseObserved ||
               (Reason!="session_disabled" && !scene && !(restartRequested && RestartAvailable && RemoveAttempts==1)) ||
               !CleanupConfirmed || !Finite(now) || now<lastTick || Expired(now))
                return null;
            resumeConsumed=true;
            // Keep the original deadline and identity, but no queued values or device references.
            return new OpenVrDualGamepadDiagnostic(factory,duration,deadzone,lookDeadzone,preferOwned?"prefer-owned":"refuse",triggerConfirm,sessionInput,triggerCancel,analog,rightConfirm)
                {ResumeCount=ResumeCount+1,RepeatResume=RepeatResume,start=this.start,lastTick=now,source=this.source,Movement=this.Movement,
                    ReservePanelInput=ReservePanelInput,ReleasePanelInput=ReleasePanelInput,
                    Motion=Motion==null?null:Motion.Fresh(),Shortcuts=Shortcuts==null?null:Shortcuts.Fresh()};
        }
        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,LegacyPairSample input,double now)
        {
            if(!BeginTick(now,Resumed || retryPending)) return;
            if(retryPending && (!enabled || !focused || generation!=runtimeGeneration || !Valid(input)))
            {Cancel("add_retry_context_lost",now);return;}
            if(Resumed && !started && Expired(now)) {Cancel("window_deadline",now);return;}
            if(!CanSample(enabled,focused,runtimeGeneration,now)) return;
            if(!started)
            {
                if((Resumed || retryPending) && Valid(input))
                {
                    if(!source.Matches(input)) {Cancel("hand_identity_or_context_changed",now);return;}
                    if(input.RegressedFrom(source))
                    {Cancel("hand_packet_regressed",now);return;}
                    source=input;
                }
                if(retryPending && now<retryAfter) return;
                if(!Valid(input)) {Reason=input.UnavailableReason ?? "pair_unavailable";NeutralReads=0;return;}
                // Timed dual diagnostics measure consecutive neutral levels, including a device counter reset.
                if(!AdmitPair(input,runtimeGeneration,Neutral(input),requirePacketOrder:sessionInput)) return;
                source=input;
                try
                {
                    Open(runtimeGeneration,now,Resumed,retryPending);
                    retryPending=false;
                }
                catch
                {
                    End(GameplayRefusal ?? "public_device_creation_failed",now,true);
                    // Retry only a pre-device failure. Removal must have found
                    // no layout users and confirmed the private layout is gone.
                    var failed=pad as PublicOwnedGamepad;
                    if(sessionInput && !retryPending && AddAttempts==1 && ReleaseAttempts==0 &&
                       RemoveAttempts==1 && failed!=null && failed.CanRetryFailedAdd)
                    {
                        firstAddFailure=failed.CleanupStatus;
                        pad=null;started=ending=finished=false;
                        retryPending=true;retryAfter=now+.5;
                        ResetAdmission();Status="waiting_neutral";Reason="add_retry_pending";
                    }
                }
                return;
            }
            if(!Valid(input)) {End("pair_unavailable:"+(input.UnavailableReason ?? "validation_failed"),now,false);return;}
            if(!source.Matches(input)) {End("hand_identity_or_context_changed",now,false);return;}
            if(input.RegressedFrom(source)) {End("hand_packet_regressed",now,false);return;}source=input;
            try
            {
                if(!Observe(now)) return;
                var move=input.Left.Stick(deadzone);
                var look=input.Right.Stick(lookDeadzone);
                var interact=triggerInteract?EVRButtonId.k_EButton_Axis1:EVRButtonId.k_EButton_A;
                bool button=(input.Right.Pressed&(1UL<<(int)interact))!=0;
                bool east=triggerCancel && (input.Left.Pressed & (1UL<<(int)EVRButtonId.k_EButton_Axis1))!=0;
                double trigger=analog && input.Right.Trigger>TriggerNeutral ? input.Right.Trigger : 0;
                bool south=analog ? (input.Left.Pressed & (1UL<<(int)EVRButtonId.k_EButton_A))!=0 :
                    triggerConfirm && (input.Right.Pressed & (1UL<<(int)EVRButtonId.k_EButton_Axis1))!=0;
                bool pause=false;
                // The validated, exclusive gamepad is the only source for this menu.
                // Suppress both hands before interpreting any gameplay or shortcut chord.
                bool reserved=sessionInput && analog && ReservePanelInput!=null && ReservePanelInput(input,Neutral(input),now);
                if(reserved)
                {
                    button=south=east=false;trigger=0;
                    gesture=MenuGesture.Ready;
                }
                else if(rightConfirm && ConsumeMenuGesture(input,now,out south,out pause))
                {
                    button=east=false;trigger=0;
                    reserved=true;
                }
                else if(sessionInput && Shortcuts!=null && Shortcuts.Consume(input.Right.Pressed,input.Left.X,input.Left.Y,
                    input.Right.X,input.Right.Y,Neutral(input),input.Left.Pressed==0 && (Shortcuts.UsesRightTrigger || trigger==0),now,trigger))
                {
                    button=south=east=false;trigger=0;
                    reserved=true;
                }
                if(sessionInput || reserved)
                    ControllerInput.Route(ref move,ref look,reserved,sessionInput?Motion:null,sessionInput?Movement:null,generation,now);
                var state=OwnedDualPadState.FromSticks(move,look);
                state.Pad.ButtonDown=button;
                state.SouthDown=south;
                state.EastDown=east;
                state.StartDown=pause;
                state.RightTrigger=trigger;
                Send(state);
            }
            catch {End(GameplayRefusal ?? "public_queue_or_read_failed",now,true);}
        }
        internal void TrackingLost(ulong runtimeGeneration,double now)
        {
            if(!sessionInput || !RepeatResume || !Started || ending) return;
            if(!Finite(now) || now<lastTick) {End("clock_invalid",lastTick,true);return;}
            lastTick=now;
            End(runtimeGeneration==generation?"tracking_lost":"runtime_generation_changed",now,false);
        }
        internal bool PauseForScene(ulong runtimeGeneration,double now)
        {
            if(!sessionInput || !RepeatResume || !Started || ending || !CanResume ||
               runtimeGeneration!=generation || !Finite(now) || now<lastTick) return false;
            lastTick=now;
            End("camera_lost",now,false);
            return true;
        }
        public override void Pause(string reason,double now)
        {
            restartRequested=reason=="session_disabled" && RestartAvailable && Finite(now) && now>=lastTick;
            if(restartRequested) {lastTick=now;return;}
            if(Interrupted) resumeConsumed=true;
            if(finished) return;
            if(retryPending) {Cancel(reason,now);return;}
            base.Pause(reason,now);
        }
        public override void Cancel(string reason,double now)
        {
            restartRequested=false;
            if(Interrupted) resumeConsumed=true;
            base.Cancel(reason,now);
        }
    }
}
