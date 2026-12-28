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
    }
    public interface IOwnedDualGamepad : IOwnedGamepad
    {
        bool CleanupConfirmed {get;}
        OwnedDualPadState ReadDual();
        void QueueDual(bool down,double moveX,double moveY,double lookX,double lookY,bool south=false,bool east=false,double rightTrigger=0,bool pause=false);
    }
    public sealed class OpenVrDualGamepadDiagnostic
    {
        readonly Func<IOwnedDualGamepad> factory;
        readonly double duration,deadzone,lookDeadzone;
        readonly bool sessionInput;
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
        internal Action ReleasePanelInput { get; set; }
        bool Expired(double now) {return !sessionInput && now-start>=duration;}
        readonly bool preferOwned;
        IOwnedDualGamepad pad;
        internal PublicOwnedGamepad FeedbackOwner(uint left, uint right)
        {
            return started && !ending && !finished && sessionInput &&
                source.Left.Index == left && source.Right.Index == right ? pad as PublicOwnedGamepad : null;
        }
        string GameplayRefusal {get {return sessionInput && pad is PublicOwnedGamepad ? ((PublicOwnedGamepad)pad).GameplayRefusal : null;}}
        LegacyPairSample candidate,source;
        ulong candidateGeneration,generation;
        double start,lastTick,releaseDeadline,lastMoveX,lastMoveY,lastLookX,lastLookY;
        readonly bool triggerConfirm,triggerCancel,analog,rightConfirm;
        enum MenuGesture { Ready, OtherAction, Pulling, Pressed, HoldingPause, Releasing }
        MenuGesture gesture;
        const double TriggerNeutral=.02;
        double lastTrigger,pauseSince,lastPauseSample;
        bool started,ending,finished,lastButton,lastSouth,lastEast,lastPause;
        bool retryPending;
        double retryAfter;
        string firstAddFailure;
        public string Status {get;private set;}
        public string Reason {get;private set;}
        public int NeutralReads {get;private set;}
        public const int RequiredNeutralReads=3;
        public int AddAttempts {get;private set;}
        public int Queues {get;private set;}
        public int AppliedSamples {get;private set;}
        public int ReleaseAttempts {get;private set;}
        public int RemoveAttempts {get;private set;}
        public bool ReleaseObserved {get;private set;}
        public bool Started {get {return started && !finished;}}
        public bool Complete {get {return finished;}}
        internal bool RepeatResume;
        internal bool SingleRelease { get; set; }
        bool resumeConsumed,restartRequested;
        // Focus or tracking alone must never recreate a device. Only an explicit
        // disable can arm recovery, including while neutral release drains.
        bool Interrupted {get {return Reason=="focus_lost" || Reason=="tracking_lost" || Reason=="camera_lost";}}
        internal bool RestartAvailable {get {return sessionInput && RepeatResume && started && ending && Interrupted && CanResume;}}
        public int ResumeCount {get;private set;}
        public bool Resumed {get {return ResumeCount!=0;}}
        internal bool CanResume {get {return !resumeConsumed && (!Resumed || (sessionInput && RepeatResume && ResumeCount<Int32.MaxValue));}}
        public string CleanupStatus {get {return (pad==null?"not_created":pad.CleanupStatus)+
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
        {
            if(triggerInteract && (triggerConfirm || sessionInput)) throw new ArgumentException("Trigger interact requires the standalone diagnostic.");
            this.triggerInteract=triggerInteract;
            if(analog && !triggerCancel) throw new ArgumentException("Analog input requires paired triggers.");
            if(rightConfirm && !analog) throw new ArgumentException("Right-hand confirm requires analog input.");
            this.rightConfirm=rightConfirm;
            this.analog=analog;
            if(triggerCancel && !triggerConfirm) throw new ArgumentException("Paired triggers require confirm.");
            this.triggerCancel=triggerCancel;this.triggerConfirm=triggerConfirm;this.sessionInput=sessionInput;
            if(factory==null || (!sessionInput && (!Finite(seconds) || seconds<5 || seconds>300)) || !ValidRadius(deadzone) || (conflictPolicy!="refuse" && conflictPolicy!="prefer-owned")) throw new ArgumentException("Select bounded dual input duration5..300, deadzone.1...8 and an explicit current-device policy.");
            if(!ValidRadius(lookDeadzone)) throw new ArgumentOutOfRangeException("lookDeadzone");
            this.lookDeadzone=lookDeadzone;
            this.factory=factory;duration=seconds;this.deadzone=deadzone;preferOwned=conflictPolicy=="prefer-owned";Status="waiting_neutral";Reason="";
        }
        static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        // OpenXR axes and explicitly selected radii are floats. Keep the exact
        // single-precision upper endpoint for an at-radius sample.
        static bool ValidRadius(double value) {return value>=.1 && (value<=.8 || value==.8f);}
        static bool ValidHand(LegacyHandSample hand,ETrackedControllerRole role)
        {return hand.Available && hand.Index<OpenVR.k_unMaxTrackedDeviceCount && hand.Role==role && !String.IsNullOrEmpty(hand.Identity) && hand.Identity.Length<=256 && hand.Axis0Type==(int)EVRControllerAxisType.k_eControllerAxis_Joystick && Finite(hand.X) && Finite(hand.Y) && Math.Abs(hand.X)<=1 && Math.Abs(hand.Y)<=1;}
        bool Valid(LegacyPairSample pair)
        {return pair.Available && (!analog || (Finite(pair.Right.Trigger) && pair.Right.Trigger>=0 && pair.Right.Trigger<=1)) && ValidHand(pair.Left,ETrackedControllerRole.LeftHand) && ValidHand(pair.Right,ETrackedControllerRole.RightHand) && pair.Left.Index!=pair.Right.Index && pair.Left.Identity!=pair.Right.Identity;}
        static bool Same(LegacyHandSample a,LegacyHandSample b) {return a.Index==b.Index && a.Identity==b.Identity && a.Role==b.Role && a.Axis0Type==b.Axis0Type;}
        static bool Same(LegacyPairSample a,LegacyPairSample b) {return Same(a.Left,b.Left) && Same(a.Right,b.Right);}
        static bool PacketsRegressed(LegacyPairSample previous,LegacyPairSample current)
        {
            return unchecked(current.Left.Packet-previous.Left.Packet)>0x7fffffffu ||
                   unchecked(current.Right.Packet-previous.Right.Packet)>0x7fffffffu;
        }
        bool Neutral(LegacyPairSample input)
        {return (!analog || input.Right.Trigger<=TriggerNeutral) && input.Left.Pressed==0 && input.Right.Pressed==0 && Math.Sqrt(input.Left.X*input.Left.X+input.Left.Y*input.Left.Y)<=deadzone && Math.Sqrt(input.Right.X*input.Right.X+input.Right.Y*input.Right.Y)<=lookDeadzone;}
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
        void ResetAdmission() {NeutralReads=0;candidate=new LegacyPairSample();candidateGeneration=0;}
        internal OpenVrDualGamepadDiagnostic ResumeOnce(double now,ulong sceneGeneration=0)
        {
            bool scene=Reason=="camera_lost" && sceneGeneration!=0 && generation==sceneGeneration &&
                RestartAvailable && RemoveAttempts==1;
            if(!CanResume || !finished || !ReleaseObserved ||
               (Reason!="session_disabled" && !scene && !(restartRequested && RestartAvailable && RemoveAttempts==1)) ||
               pad==null || !pad.CleanupConfirmed || !Finite(now) || now<lastTick || Expired(now))
                return null;
            resumeConsumed=true;
            // Keep the original deadline and identity, but no queued values or device references.
            return new OpenVrDualGamepadDiagnostic(factory,duration,deadzone,lookDeadzone,preferOwned?"prefer-owned":"refuse",triggerConfirm,sessionInput,triggerCancel,analog,rightConfirm)
                {ResumeCount=ResumeCount+1,RepeatResume=RepeatResume,start=this.start,lastTick=now,source=this.source,Movement=this.Movement,
                    ReservePanelInput=ReservePanelInput,ReleasePanelInput=ReleasePanelInput,
                    Motion=Motion==null?null:Motion.Fresh(),Shortcuts=Shortcuts==null?null:Shortcuts.Fresh()};
        }
        static void Map(double inputX,double inputY,double deadzone,out double x,out double y)
        {double magnitude=Math.Sqrt(inputX*inputX+inputY*inputY);x=y=0;if(magnitude<=deadzone) return;double scale=Math.Min(1,(magnitude-deadzone)/(1-deadzone))/magnitude;x=inputX*scale;y=inputY*scale;}
        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,LegacyPairSample input,double now)
        {
            if(finished) return;
            if(!Finite(now) || ((started || Resumed || retryPending) && now<lastTick)) {End("clock_invalid",lastTick,true);return;}lastTick=now;
            if(ending) {Drain(now);return;}
            if(retryPending && (!enabled || !focused || generation!=runtimeGeneration || !Valid(input)))
            {Cancel("add_retry_context_lost",now);return;}
            if(Resumed && !started && Expired(now)) {Cancel("window_deadline",now);return;}
            if(!enabled || !focused)
            {
                if(started) End(!enabled?"session_disabled":"focus_lost",now,false);
                else if(enabled && sessionInput) NeutralReads=0;
                else ResetAdmission();
                return;
            }
            if(!started)
            {
                if((Resumed || retryPending) && Valid(input))
                {
                    if(!Same(source,input)) {Cancel("hand_identity_or_context_changed",now);return;}
                    if(PacketsRegressed(source,input))
                    {Cancel("hand_packet_regressed",now);return;}
                    source=input;
                }
                if(retryPending && now<retryAfter) return;
                if(!Valid(input)) {Reason=input.UnavailableReason ?? "pair_unavailable";NeutralReads=0;return;}
                // Keep the latest valid pair even through held controls and focus gaps.
                // Older neutral packets must never count toward gameplay admission.
                if(candidateGeneration!=runtimeGeneration || !Same(candidate,input)) NeutralReads=0;
                else if(sessionInput && PacketsRegressed(candidate,input))
                {Reason="hand_packet_regressed";NeutralReads=0;return;}
                candidate=input;candidateGeneration=runtimeGeneration;
                if(!Neutral(input)) {Reason="pair_not_neutral";NeutralReads=0;return;}
                ++NeutralReads;
                if(NeutralReads<RequiredNeutralReads) {Reason="neutral_pair_admission_pending";return;}
                started=true;if(!Resumed) start=now;source=input;generation=runtimeGeneration;
                try
                {
                    pad=factory();if(pad==null || !String.IsNullOrEmpty(pad.UnavailableReason)) {End(pad==null?"backend_unavailable":pad.UnavailableReason,now,true);return;}
                    var backend=pad as PublicOwnedGamepad;
                    if(sessionInput && backend!=null) backend.RequireExclusiveGameplay=true;
                    ++AddAttempts;pad.Add(!sessionInput && preferOwned && !retryPending);var initial=pad.ReadDual();
                    if(!initial.Pad.Added || !initial.Pad.Enabled || !initial.Pad.Current || !initial.Neutral) {End("owned_device_not_ready_or_neutral",now,true);return;}
                    retryPending=false;Status="active";Reason="";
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
            if(Expired(now)) {End("window_deadline",now,false);return;}
            if(runtimeGeneration!=generation) {End("runtime_generation_changed",now,false);return;}
            if(!Valid(input)) {End("pair_unavailable:"+(input.UnavailableReason ?? "validation_failed"),now,false);return;}
            if(!Same(source,input)) {End("hand_identity_or_context_changed",now,false);return;}
            if(PacketsRegressed(source,input)) {End("hand_packet_regressed",now,false);return;}source=input;
            try
            {
                var current=pad.ReadDual();if(!current.Pad.Added || !current.Pad.Enabled || !current.Pad.Current) {End("owned_device_or_current_changed",now,true);return;}
                if(Queues>0 && current.Pad.ButtonDown==lastButton && current.SouthDown==lastSouth && current.EastDown==lastEast && current.StartDown==lastPause && Math.Abs(current.RightTrigger-lastTrigger)<.001 && Math.Abs(current.Pad.X-lastMoveX)<.001 && Math.Abs(current.Pad.Y-lastMoveY)<.001 && Math.Abs(current.LookX-lastLookX)<.001 && Math.Abs(current.LookY-lastLookY)<.001) ++AppliedSamples;
                double moveX,moveY,lookX,lookY;
                Map(input.Left.X,input.Left.Y,deadzone,out moveX,out moveY);
                Map(input.Right.X,input.Right.Y,lookDeadzone,out lookX,out lookY);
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
                // A captured grip must lose its center even if the menu closes in this sample.
                if(sessionInput && Motion!=null)
                    Motion.Apply(now,reserved,input.Left.Pressed,input.Left.Forward,input.Right.Pressed,input.Right.Forward,
                        ref moveX,ref moveY,ref lookX,ref lookY);
                if(reserved) moveX=moveY=lookX=lookY=0;
                else if(sessionInput && Movement!=null) Movement.Apply(generation,now,ref moveX,ref moveY);
                if(button==lastButton && south==lastSouth && east==lastEast && pause==lastPause && trigger==lastTrigger && moveX==lastMoveX && moveY==lastMoveY && lookX==lastLookX && lookY==lastLookY) return;
                lastButton=button;lastMoveX=moveX;lastMoveY=moveY;lastLookX=lookX;lastLookY=lookY;
                lastSouth=south;lastEast=east;lastPause=pause;lastTrigger=trigger;
                pad.QueueDual(button,moveX,moveY,lookX,lookY,south,east,trigger,pause);++Queues;
            }
            catch {End(GameplayRefusal ?? "public_queue_or_read_failed",now,true);}
        }
        void End(string reason,double now,bool immediate)
        {
            if(finished) return;
            if(!ending)
            {
                ending=true;Reason=reason;Status="releasing";releaseDeadline=now+2;
                // Panel cleanup must never prevent neutral release and device removal.
                try { if (ReleasePanelInput != null) ReleasePanelInput(); } catch { }
            }
            if(pad==null || !pad.NeedsCleanup) {Finish();return;}if(!pad.HasOwnedDevice) {Remove();return;}
            try {if(!pad.ReadDual().Pad.Current) immediate=true;}catch {immediate=true;}
            // Even a queued neutral event can make this pad current again.
            if(GameplayRefusal!=null) {Remove();return;}
            if(ReleaseAttempts<2) {++ReleaseAttempts;try {pad.QueueDual(false,0,0,0,0);}catch {}}
            if(immediate) Remove();
        }
        void Drain(double now)
        {
            if(pad==null || !pad.HasOwnedDevice) {Remove();return;}
            try {var state=pad.ReadDual();if(!state.Pad.Added || !state.Pad.Current) {Remove();return;}if(state.Neutral) {ReleaseObserved=true;Remove();return;}}catch {}
            if(GameplayRefusal!=null) {Remove();return;}
            if(now>=releaseDeadline) {if(!SingleRelease && ReleaseAttempts<2) {++ReleaseAttempts;try {pad.QueueDual(false,0,0,0,0);}catch {}}Remove();}
        }
        void Remove()
        {if(pad!=null && pad.NeedsCleanup) for(int i=0;i<2 && pad.NeedsCleanup;++i) {++RemoveAttempts;try {pad.Remove();}catch {}}Finish();}
        void Finish() {finished=true;Status=pad!=null && pad.NeedsCleanup?"cleanup_unconfirmed":"complete";}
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
        public void Pause(string reason,double now)
        {
            restartRequested=reason=="session_disabled" && RestartAvailable && Finite(now) && now>=lastTick;
            if(restartRequested) {lastTick=now;return;}
            if(Interrupted) resumeConsumed=true;
            if(finished) return;
            if(retryPending) {Cancel(reason,now);return;}
            if(started) End(reason,now,reason!="session_disabled");
            else {ResetAdmission();Reason=reason;Status="waiting_neutral";}
        }
        public void Cancel(string reason,double now) {restartRequested=false;if(Interrupted) resumeConsumed=true;if(finished) return;if(started) End(reason,now,true);else {Reason=reason;finished=true;Status="complete";}}
    }
}
