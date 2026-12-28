using System;

namespace Ugevr
{
    public struct LegacyRightSample
    {
        public bool Available,A,AxesAvailable,SurfaceEngaged;
        public uint Index,Packet;
        public string Identity;
        public string UnavailableReason,AxesSource,Axis0Metadata;
        public int? Axis0Type;
        public ControllerIdentitySnapshot IdentityDiagnostics;
        public double X,Y;
    }
    public struct OwnedPadState
    {
        public bool Added,Enabled,Current,ButtonDown;
        public double X,Y;
        public bool Neutral {get {return !ButtonDown && Math.Abs(X)<0.001 && Math.Abs(Y)<0.001;}}
    }
    public interface IOwnedGamepad
    {
        string UnavailableReason {get;}
        bool HasOwnedDevice {get;}
        bool NeedsCleanup {get;}
        void Add(bool preferOwned);
        OwnedPadState Read();
        void Queue(bool down,double x,double y);
        // Removes only the captured reference. Current restoration is conditional.
        void Remove();
        string CleanupStatus {get;}
    }
    // One owner for admission, output, and retirement across the single-hand,
    // paired, and paired-cancel layouts. The layout adapters only read and write
    // their own controls. OpenXR gameplay uses the same paired session.
    public abstract class OwnedGamepadSession
    {
        internal readonly double duration, deadzone;
        internal readonly bool preferOwned, sessionInput;
        internal IOwnedGamepad pad;
        internal ulong generation, candidateGeneration;
        internal double start, lastTick;
        internal bool started, ending, finished;
        internal bool SingleRelease {get;set;}
        internal Action ReleasePanelInput {get;set;}
        double releaseDeadline;
        bool hasTick;
        OwnedDualPadState last;
        LegacyPairSample candidate;

        public string Status {get;internal set;}
        public string Reason {get;internal set;}
        public int NeutralReads {get;internal set;}
        public int AddAttempts {get;private set;}
        public int Queues {get;private set;}
        public int AppliedSamples {get;private set;}
        public int ReleaseAttempts {get;private set;}
        public int RemoveAttempts {get;private set;}
        public bool ReleaseObserved {get;private set;}
        public bool Started {get {return started && !finished;}}
        public bool Complete {get {return finished;}}
        public virtual string CleanupStatus {get {return pad==null?"not_created":pad.CleanupStatus;}}

        internal OwnedGamepadSession(Delegate factory, double seconds, double radius, string policy, bool session=false)
        {
            if(factory==null || (!session && !(seconds>=5 && seconds<=300)) ||
                !(radius>=.1 && (radius<=.8 || radius==.8f)) || (policy!="refuse" && policy!="prefer-owned"))
                throw new ArgumentException("Select a bounded gamepad duration, radial deadzone and current-device policy.");
            duration=seconds;
            deadzone=radius;
            preferOwned=policy=="prefer-owned";
            sessionInput=session;
            Status="waiting_neutral";
            Reason="";
        }

        internal static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        internal bool Expired(double now) {return !sessionInput && now-start>=duration;}
        internal string GameplayRefusal {get {return sessionInput && pad is PublicOwnedGamepad ? ((PublicOwnedGamepad)pad).GameplayRefusal : null;}}
        internal abstract IOwnedGamepad CreatePad();
        internal abstract OwnedDualPadState ReadState();
        internal abstract void WriteState(OwnedDualPadState state);

        internal virtual void ResetAdmission()
        {
            NeutralReads=0;
            candidate=default(LegacyPairSample);
            candidateGeneration=0;
        }

        internal virtual string ClockRegression {get {return "clock_invalid";}}
        internal bool BeginTick(double now, bool recovering=false, bool resetOnInvalid=false)
        {
            if(finished) return false;
            if(!Finite(now) || (resetOnInvalid && now<0) || ((started || recovering || (resetOnInvalid && hasTick)) && now<lastTick))
            {
                if(started || !resetOnInvalid) End(Finite(now) ? ClockRegression : "clock_invalid",lastTick,true);
                else {ResetAdmission();Reason="clock_invalid";}
                return false;
            }
            hasTick=true;
            lastTick=now;
            if(!ending) return true;
            Drain(now);
            return false;
        }

        internal bool CanSample(bool enabled, bool focused, ulong runtimeGeneration, double now)
        {
            if(!enabled || !focused)
            {
                if(started) End(!enabled?"session_disabled":"focus_lost",now,false);
                else if(enabled && sessionInput) NeutralReads=0;
                else ResetAdmission();
                return false;
            }
            if(started && Expired(now)) {End("window_deadline",now,false);return false;}
            if(started && runtimeGeneration!=generation) {End("runtime_generation_changed",now,false);return false;}
            return true;
        }

        internal bool AdmitPair(LegacyPairSample input, ulong runtimeGeneration, bool neutral, bool requirePacketOrder)
        {
            // Keep the newest sample across held controls. Old packets must
            // never supply a neutral read after a newer, non-neutral sample.
            if(candidateGeneration!=runtimeGeneration || !candidate.Matches(input)) NeutralReads=0;
            else if(requirePacketOrder && input.RegressedFrom(candidate))
            {
                Reason="hand_packet_regressed";
                NeutralReads=0;
                return false;
            }
            candidate=input;
            candidateGeneration=runtimeGeneration;
            if(!neutral) {Reason="pair_not_neutral";NeutralReads=0;return false;}
            if(++NeutralReads>=3) return true;
            Reason="neutral_pair_admission_pending";
            return false;
        }

        internal void Open(ulong runtimeGeneration, double now, bool resumed=false, bool retry=false)
        {
            started=true;
            if(!resumed) start=now;
            generation=runtimeGeneration;
            pad=CreatePad();
            if(pad==null || !String.IsNullOrEmpty(pad.UnavailableReason))
            {
                End(pad==null?"backend_unavailable":pad.UnavailableReason,now,true);
                return;
            }
            var backend=pad as PublicOwnedGamepad;
            if(sessionInput && backend!=null) backend.RequireExclusiveGameplay=true;
            ++AddAttempts;
            pad.Add(!sessionInput && preferOwned && !retry);
            if(!ending && !finished && Observe(now,true))
            {
                Status="active";
                Reason="";
            }
        }

        internal virtual string OwnershipFailure(OwnedPadState device,bool initial)
        {
            return initial?"owned_device_not_ready_or_neutral":"owned_device_or_current_changed";
        }

        internal bool Observe(double now,bool initial=false)
        {
            var state=ReadState();
            if(ending || finished) return false;
            if(!state.Pad.Added || !state.Pad.Enabled || !state.Pad.Current || (initial && !state.Neutral))
            {
                End(OwnershipFailure(state.Pad,initial),now,true);
                return false;
            }
            if(Queues>0 && last.Matches(state,.001)) ++AppliedSamples;
            return true;
        }

        internal void Send(OwnedDualPadState state)
        {
            if(ending || finished || last.Matches(state,0)) return;
            // A throwing queue may already have enqueued the state.
            last=state;
            WriteState(state);
            ++Queues;
        }

        internal void End(string reason, double now, bool immediate)
        {
            if(finished) return;
            if(!ending)
            {
                ending=true;
                Reason=reason;
                Status="releasing";
                releaseDeadline=now+2;
                try {if(ReleasePanelInput!=null) ReleasePanelInput();} catch { }
                if(finished) return;
            }
            if(pad==null || !pad.NeedsCleanup || !pad.HasOwnedDevice) {Remove();return;}
            // A queued event can make a stolen pad current again. Do not
            // leave it attached during takeover or a failed ownership check.
            try {if(!ReadState().Pad.Current) immediate=true;} catch {immediate=true;}
            if(GameplayRefusal!=null) {Remove();return;}
            Release();
            if(immediate) Remove();
        }

        void Release()
        {
            if(ReleaseAttempts >= (SingleRelease ? 1 : 2)) return;
            ++ReleaseAttempts;
            try {WriteState(default(OwnedDualPadState));} catch { }
        }

        void Drain(double now)
        {
            if(!pad.HasOwnedDevice) {Remove();return;}
            try
            {
                var state=ReadState();
                if(!state.Pad.Added || !state.Pad.Current) {Remove();return;}
                // Only a subsequent Unity update can acknowledge the release.
                if(state.Neutral) {ReleaseObserved=true;Remove();return;}
            }
            catch { }
            if(GameplayRefusal!=null) {Remove();return;}
            if(now>=releaseDeadline) {Release();Remove();}
        }

        void Remove()
        {
            finished=true;
            for(int i=0;i<2 && pad!=null && pad.NeedsCleanup;++i)
            {
                ++RemoveAttempts;
                try {pad.Remove();} catch { }
            }
            Status=pad!=null && pad.NeedsCleanup?"cleanup_unconfirmed":"complete";
        }

        public virtual void Pause(string reason,double now)
        {
            if(finished) return;
            if(started) End(reason,now,reason!="session_disabled");
            else {ResetAdmission();Reason=reason;Status="waiting_neutral";}
        }

        public virtual void Cancel(string reason,double now)
        {
            if(finished) return;
            if(started) End(reason,now,true);
            else {Reason=reason;finished=true;Status="complete";}
        }
    }

    public sealed class OpenVrGamepadDiagnostic : OwnedGamepadSession
    {
        readonly Func<IOwnedGamepad> factory;
        LegacyRightSample source;
        internal override string OwnershipFailure(OwnedPadState device,bool initial)
        {
            if(initial) return "owned_device_not_ready";
            return !device.Added || !device.Enabled ? "owned_device_removed_or_disabled" : "current_device_conflict";
        }
        internal override string ClockRegression {get {return "clock_regressed";}}
        internal override void ResetAdmission()
        {
            base.ResetAdmission();
            source=default(LegacyRightSample);
        }
        public ControllerIdentitySnapshot LastIdentitySnapshot {get;private set;}
        public string NativeUnavailableReason {get;private set;}
        public int RequiredNeutralReads {get;private set;}

        internal override IOwnedGamepad CreatePad() {return factory();}
        internal override OwnedDualPadState ReadState() {return new OwnedDualPadState {Pad=pad.Read()};}
        internal override void WriteState(OwnedDualPadState state) {pad.Queue(state.Pad.ButtonDown,state.Pad.X,state.Pad.Y);}

        public OpenVrGamepadDiagnostic(Func<IOwnedGamepad> factory,double seconds,double deadzone,string conflictPolicy)
            :this(factory,seconds,deadzone,conflictPolicy,3) {}
        public OpenVrGamepadDiagnostic(Func<IOwnedGamepad> factory,double seconds,double deadzone,string conflictPolicy,int requiredNeutralReads)
            : base(factory,seconds,deadzone,conflictPolicy)
        {
            if(requiredNeutralReads<1 || requiredNeutralReads>10) throw new ArgumentOutOfRangeException("requiredNeutralReads","Select 1 through 10 consecutive neutral reads.");
            RequiredNeutralReads=requiredNeutralReads;NativeUnavailableReason="";
            if(deadzone>.8) throw new ArgumentOutOfRangeException("deadzone");
            this.factory=factory;
        }
        static bool Valid(LegacyRightSample s) {return s.Available && !String.IsNullOrEmpty(s.Identity) && Finite(s.X) && Finite(s.Y) && Math.Abs(s.X)<=1 && Math.Abs(s.Y)<=1;}
        static bool SameAdmission(LegacyRightSample a,LegacyRightSample b)
        {return a.Index==b.Index && a.Identity==b.Identity && a.AxesAvailable==b.AxesAvailable && a.AxesSource==b.AxesSource && a.Axis0Metadata==b.Axis0Metadata && a.Axis0Type==b.Axis0Type;}
        string RecordUnavailable(LegacyRightSample input)
        {
            NativeUnavailableReason=!String.IsNullOrEmpty(input.UnavailableReason)?input.UnavailableReason:
                !input.Available?"source_sample_unavailable":String.IsNullOrEmpty(input.Identity)?"controller_identity_unavailable":"controller_axis_invalid";
            return NativeUnavailableReason;
        }
        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,LegacyRightSample input,double now)
        {
            if(!BeginTick(now) || !CanSample(enabled,focused,runtimeGeneration,now)) return;
            if(input.IdentityDiagnostics!=null) LastIdentitySnapshot=input.IdentityDiagnostics;
            if(!started)
            {
                if(!Valid(input)) {Reason=RecordUnavailable(input);ResetAdmission();return;}
                if(candidateGeneration!=runtimeGeneration || !SameAdmission(source,input)) NeutralReads=0;
                else if(ControllerInput.Regressed(source.Packet,input.Packet))
                {Reason="controller_packet_regressed";NeutralReads=0;return;}
                source=input;
                candidateGeneration=runtimeGeneration;
                if(input.A || input.SurfaceEngaged || !ControllerInput.Centered(input.X,input.Y,deadzone))
                {Reason="right_controller_not_neutral";NeutralReads=0;return;}
                if(++NeutralReads<RequiredNeutralReads) {Reason="neutral_admission_pending";return;}
                try {Open(runtimeGeneration,now);}
                catch {End("device_add_failed",now,true);}
                return;
            }
            if(!Valid(input)) {RecordUnavailable(input);End("controller_unavailable",now,false);return;}
            if(input.Index!=source.Index || input.Identity!=source.Identity) {End("controller_identity_changed",now,false);return;}
            if(source.Axis0Type==(int)Valve.VR.EVRControllerAxisType.k_eControllerAxis_TrackPad && !SameAdmission(source,input))
            {End("controller_input_context_changed",now,false);return;}
            if(ControllerInput.Regressed(source.Packet,input.Packet)) {End("controller_packet_regressed",now,false);return;}
            source.Packet=input.Packet;
            try
            {
                if(!Observe(now)) return;
                var state=new OwnedDualPadState();
                state.Pad.ButtonDown=input.A;
                ControllerInput.Map(input.X,input.Y,deadzone,out state.Pad.X,out state.Pad.Y);
                Send(state);
            }
            catch {End("public_input_queue_or_read_failed",now,true);}
        }
    }
}
