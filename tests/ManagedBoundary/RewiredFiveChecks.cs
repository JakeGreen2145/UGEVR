using System;
using System.Runtime.InteropServices;
using System.Text;
using Ugevr;
using Valve.VR;

static partial class RewiredFiveChecks
{
    sealed class Runtime
    {
        public string Fault="";
        public int States,Properties,Metadata;
        public bool Primed;
        public bool Declared;
        public double Clock;
        public float LX,LY,RX,RY,Trigger;
        public uint LeftPacket=1,RightPacket=1;
        public ulong LeftPressed=0,RightPressed=0;
        public IVRSystem Table()
        {
            var t=new IVRSystem();
            t.GetTrackedDeviceIndexForControllerRole=delegate(ETrackedControllerRole role) {return Fault=="invalid_index"?64u:Fault=="duplicate_index"?1u:role==ETrackedControllerRole.LeftHand?2u:1u;};
            t.GetTrackedDeviceClass=delegate(uint index) {return Fault=="initial_class" || Fault=="post_class" && States>0?ETrackedDeviceClass.HMD:ETrackedDeviceClass.Controller;};
            t.GetControllerRoleForTrackedDeviceIndex=delegate(uint index) {return Fault=="initial_role" || Fault=="post_role" && States>0?ETrackedControllerRole.Invalid:index==2?ETrackedControllerRole.LeftHand:ETrackedControllerRole.RightHand;};
            t.GetStringTrackedDeviceProperty=delegate(uint index,ETrackedDeviceProperty property,StringBuilder value,uint capacity,ref ETrackedPropertyError error)
            {
                if(capacity!=257 || index!=1 && index!=2) throw new Exception("Unexpected bounded pair property query.");
                if(Fault=="throw_property") throw new InvalidOperationException("Controlled property fault.");
                ++Properties;bool model=property==ETrackedDeviceProperty.Prop_ModelNumber_String;
                error=Fault=="property_error" || Fault=="bootstrap" && !Primed?ETrackedPropertyError.TrackedProp_UnknownProperty:ETrackedPropertyError.TrackedProp_Success;
                string text=model?index==2?OpenVrRewiredPairReader.LeftModel:OpenVrRewiredPairReader.RightModel:Fault=="duplicate_serial"?"same":"private-hand-"+index;
                if(Declared && model)text="Test controller "+index;
                if(Fault=="wrong_left_model" && index==2 && model) text=OpenVrRewiredPairReader.RightModel;
                if(Fault=="serial_changed" && States>0 && !model || Fault=="model_changed" && States>0 && model || Fault=="left_changes_during_right_post" && Properties>8 && index==2 && !model) text="replacement";
                if(Fault=="bootstrap_model" && !Primed && model) text="Deckard MP";
                if(Fault!="empty_identity") value.Append(text);return Fault=="oversized_identity"?258u:Fault=="zero_identity"?0u:(uint)(text.Length+1);
            };
            t.GetInt32TrackedDeviceProperty=delegate(uint index,ETrackedDeviceProperty property,ref ETrackedPropertyError error)
            {
                ++Metadata;error=Fault=="metadata_unknown" || Fault=="bootstrap" && !Primed?ETrackedPropertyError.TrackedProp_UnknownProperty:ETrackedPropertyError.TrackedProp_Success;
                int axis=(int)property-(int)ETrackedDeviceProperty.Prop_Axis0Type_Int32;
                if(axis<0 || axis>4) throw new Exception("Unexpected metadata.");
                return Fault=="post_metadata" && States>0 || Fault=="left_metadata" && index==2?0:axis==0?2:axis<(Declared?2:3)?3:0;
            };
            t.GetControllerStateWithPose=delegate(ETrackingUniverseOrigin origin,uint index,ref VRControllerState_t state,uint size,ref TrackedDevicePose_t pose)
            {
                if(size!=(uint)Marshal.SizeOf(typeof(VRControllerState_t)) || origin!=ETrackingUniverseOrigin.TrackingUniverseStanding) throw new Exception("Wrong SDK state ABI.");
                ++States;Primed=true;if(Fault=="throw_joint") throw new InvalidOperationException("Controlled joint fault.");
                state=new VRControllerState_t {unPacketNum=index==2?LeftPacket:RightPacket,ulButtonPressed=index==2?LeftPressed:RightPressed,rAxis0=new VRControllerAxis_t {x=index==2?LX:RX,y=index==2?LY:RY},rAxis1=new VRControllerAxis_t {x=Trigger},rAxis2=new VRControllerAxis_t {x=.9f}};
                pose=new TrackedDevicePose_t {bDeviceIsConnected=Fault!="disconnected",bPoseIsValid=Fault!="invalid_pose",mDeviceToAbsoluteTracking=new HmdMatrix34_t {m0=1,m5=1,m10=Fault=="nonfinite_pose"?Single.NaN:1}};
                if(Fault=="query_long") Clock+=.2;if(Fault=="query_regressed") Clock-=.01;
                return Fault!="joint_false" && !(Fault=="right_joint_false" && index==1);
            };return t;
        }
    }
    static RewiredPairSample Read(Runtime r,string profile=PublicOwnedRewiredInput.FiveChannelProfile)
    {
        r.States=r.Properties=r.Metadata=0;var table=r.Table();IntPtr pointer=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IVRSystem)));
        try {Marshal.StructureToPtr(table,pointer,false);var value=OpenVrRewiredPairReader.ReadSafely(new CVRSystem(pointer),()=>r.Clock,profile);GC.KeepAlive(table);return value;}finally {Marshal.FreeHGlobal(pointer);}
    }
    sealed class Backend : IOwnedFiveRewiredInput,IRewiredActionReadback
    {
        public int Adds,Removes,Sets,Readbacks;
        public bool Added,Preserve,ThrowAdd,ThrowSet;
        public RewiredFiveValues Values;
        public double Expires;
        public string UnavailableReason {get;set;}
        public string FaultReason {get;set;}
        public string CleanupStatus {get {return Added?"owned_active":"owned_resources_removed";}}
        public bool NeedsCleanup {get {return Added;}}
        public int AppliedUpdates {get {return Sets;}}
        public Action OnAdd;
        public void Add() {++Adds;Added=true;OnAdd?.Invoke();if(ThrowAdd) throw new InvalidOperationException();}
        public void SetDesired(double x,double y,double t,double e) {throw new Exception("Legacy setter must not receive paired state.");}
        public void SetDesired(RewiredFiveValues value,double expires) {++Sets;Values=value;Expires=expires;if(ThrowSet) throw new InvalidOperationException();}
        public void Remove() {++Removes;if(!Preserve) Added=false;}
        public RewiredActionReadback CaptureReadback() {++Readbacks;return new RewiredActionReadback {ChannelCount=5};}
    }
    static PublicOwnedRewiredInput Adapter(Func<double> clock,Func<bool> focused=null)
    {return new PublicOwnedRewiredInput(typeof(Rewired.ReInput).Assembly,new Rewired.InputManager_Base(),clock,focused??(()=>true),false,RewiredChannelDescriptor.Five);}
    static RewiredPairSample Sample(double now,uint packet=1)
    {
        return new RewiredPairSample {Available=true,Profile=PublicOwnedRewiredInput.FiveChannelProfile,StartedAt=now,CompletedAt=now,Left=new RewiredHandSample {Index=2,Packet=packet,Role=ETrackedControllerRole.LeftHand,Identity="left",Model=OpenVrRewiredPairReader.LeftModel,Signature=OpenVrRewiredPairReader.Signature},Right=new RewiredHandSample {Index=1,Packet=packet,Role=ETrackedControllerRole.RightHand,Identity="right",Model=OpenVrRewiredPairReader.RightModel,Signature=OpenVrRewiredPairReader.Signature}};
    }
    static void Admit(RewiredFiveInputDiagnostic d)
    {d.Tick(true,true,1,Sample(0),0);d.Tick(true,true,1,Sample(.01),.01);d.Tick(true,true,1,Sample(.02),.02);}
    static void CheckTrackingRecovery(Action<bool,string> check)
    {
        foreach(string mode in new[]{"restart","changed","cleanup","release","fault","cancel","clock","generation","disabled","timed"})
        {
            int adds=0;
            var device=new Backend();
            var feed=new RewiredFiveInputDiagnostic(()=>++adds==1?device:new Backend(),5,.2,"refuse",sessionInput:mode!="timed")
                {RepeatResume=mode!="disabled"};
            Admit(feed);
            var held=Sample(.03,2);held.Right.Trigger=1;
            feed.Tick(true,true,1,held,.03);
            check(device.Values.Trigger==1,"Rewired trigger held before tracking interruption");
            device.Preserve=mode=="cleanup";
            device.ThrowSet=mode=="release";
            if(mode=="fault") device.FaultReason="public_state_failed";
            feed.TrackingLost(mode=="generation"?2UL:1UL,mode=="clock"?.01:.04);
            feed.Tick(false,true,1,default,.05);
            check(feed.Complete && device.Values.Trigger==0 && device.Removes>=1 &&
                feed.ResumeOnce(.06)==null && feed.TakeExpiryRecovery(.06)==null,
                "Tracking loss releases input without auto restart "+mode);
            feed.Tick(true,true,1,Sample(.07,3),.07);
            if(mode=="cancel") feed.Cancel("game_lifecycle_end",.08);
            feed.DisableForResume(.09);
            var next=feed.ResumeOnce(.1);
            if(mode!="restart" && mode!="changed")
            {
                check(next==null,"Unsafe tracking restart refused "+mode);
                continue;
            }
            check(next!=null && feed.ResumeOnce(.11)==null,"Only one replacement per explicit restart");
            held=Sample(.12,3);held.Right.Trigger=1;
            next.Tick(true,true,2,held,.12);
            check(adds==1 && next.NeutralReads==0,"No held trigger replay after tracking loss");
            for(int i=0;i<3;i++)
            {
                double now=.13+i*.01;
                var neutral=Sample(now,4);
                if(mode=="changed") neutral.Right.Identity="replacement";
                next.Tick(true,true,2,neutral,now);
                if(i<2) check(adds==1,"Tracking restart requires three neutral reads");
            }
            check(mode=="changed"?next.Complete && adds==1:next.Started && adds==2,
                "Tracking recovery checks original identity "+mode);
            next.Cancel("test_end",.2);
        }
    }
    static void CheckExpiredSourceRecovery(Action<bool,string> check)
    {
        foreach(var scenario in new[]{"expired","before_tick","clock","lifecycle","timed","single","held","changed"})
        {
            Rewired.ReInput.Reset();
            double time=.02;
            var feed=new RewiredFiveInputDiagnostic(()=>Adapter(()=>time),5,.2,"refuse",sessionInput:scenario!="timed")
                {RepeatResume=scenario!="single"};
            Admit(feed);
            var pull=Sample(.03,2);pull.Right.Trigger=1;
            time=.03;feed.Tick(true,true,1,pull,time);Rewired.ReInput.Pulse();
            var originalDevice=Rewired.ReInput.controllers.CustomControllers[0];
            check(originalDevice.Values[4]==1,"Active before callback gap: "+scenario);
            time=scenario=="clock"?.025:.6;Rewired.ReInput.Pulse();
            check(Array.TrueForAll(originalDevice.Values,v=>v==0),"Callback neutralizes before recovery: "+scenario);
            time=.61;
            if(scenario!="before_tick") feed.Tick(true,true,1,Sample(time,3),time);
            if(scenario=="lifecycle") feed.Cancel("component_disabled",.62);
            check(feed.ResumeOnce(.63)==null,"No recovery without explicit disable: "+scenario);
            feed.DisableForResume(.64);
            var replacement=feed.ResumeOnce(.65);
            check(!Rewired.ReInput.controllers.CustomControllers.Contains(originalDevice) && feed.ResumeOnce(.66)==null,
                "Removed original and consumed request once: "+scenario);
            if(scenario=="clock" || scenario=="lifecycle" || scenario=="timed" || scenario=="single")
            {
                check(replacement==null,"Only opted-in session callback expiry can recover: "+scenario);
                continue;
            }
            check(replacement!=null && replacement.ResumeCount==1,"Explicit recovery after source expiry: "+scenario);
            var firstSample=Sample(.7,4);
            if(scenario=="held") firstSample.Right.Trigger=1;
            if(scenario=="changed") firstSample.Left.Identity="replacement";
            replacement.Tick(true,true,2,firstSample,.7);
            replacement.Tick(true,true,2,Sample(.8,5),.8);
            check(replacement.AddAttempts==0,"Still waiting for three fresh neutral samples: "+scenario);
            time=.9;replacement.Tick(true,true,2,Sample(time,6),time);
            if(scenario=="held")
            {
                check(replacement.AddAttempts==0,"Held trigger did not contribute to neutral count");
                time=1;replacement.Tick(true,true,2,Sample(time,7),time);
            }
            if(scenario=="changed") check(replacement.Complete && replacement.AddAttempts==0,"Changed source cannot resume");
            else check(replacement.Started && replacement.AddAttempts==1,"Fresh owned controller admitted: "+scenario);
            replacement.Cancel("test_end",1.1);
        }
        Rewired.ReInput.Reset();
    }

    static void CheckSameGenerationRecovery(Action<bool,string> check)
    {
        foreach(var scenario in new[]{"recover","restart","clock","timed","single","focus","generation",
                                      "replacement","regression","unavailable","cancel","late_clock"})
        {
            Rewired.ReInput.Reset();
            double time=.02;
            var feed=new RewiredFiveInputDiagnostic(()=>Adapter(()=>time),5,.2,"refuse",sessionInput:scenario!="timed")
                {RepeatResume=scenario!="single"};
            Admit(feed);
            var pull=Sample(.03,2);pull.Right.Trigger=1;
            time=.03;feed.Tick(true,true,1,pull,time);Rewired.ReInput.Pulse();
            var device=Rewired.ReInput.controllers.CustomControllers[0];
            time=scenario=="clock"?.025:.6;
            Rewired.ReInput.Pulse();
            check(Array.TrueForAll(device.Values,v=>v==0),"No stale trigger during expiry: "+scenario);
            var sample=Sample(.61,3);
            if(scenario=="unavailable") sample.Available=false;
            time=.61;feed.Tick(true,true,1,sample,time);
            if(scenario=="cancel") feed.Cancel("component_disabled",.62);
            if(scenario=="recover") check(feed.FeedState=="expired","Clean timeout is visible before recovery");
            var next=feed.TakeExpiryRecovery(scenario=="late_clock"?.5:.63);
            check(feed.TakeExpiryRecovery(.64)==null && !Rewired.ReInput.controllers.CustomControllers.Contains(device),
                "One claim after confirmed removal: "+scenario);
            if(scenario=="clock" || scenario=="timed" || scenario=="single" || scenario=="unavailable" ||
               scenario=="cancel" || scenario=="late_clock")
            {
                check(next==null,"Reject unsafe recovery: "+scenario);
                continue;
            }
            check(next!=null && next.ExpiryRecovery && next.FeedState=="recovering" && next.ResumeCount==0,"Keep explicit revision count: "+scenario);
            var first=Sample(.7,4);
            first.Right.Trigger=1;
            if(scenario=="replacement") first.Right.Identity="other";
            if(scenario=="regression") first.Right.Packet=1;
            next.Tick(true,scenario!="focus",scenario=="generation"?2UL:1UL,first,.7);
            if(scenario=="restart")
            {
                next.DisableForResume(.71);
                next=next.ResumeOnce(.72);
                check(next!=null && !next.ExpiryRecovery && next.ResumeCount==1,"Disable during recovery allows explicit restart");
            }
            ulong generation=scenario=="restart"?2UL:1UL;
            next.Tick(true,true,generation,Sample(.8,5),.8);
            next.Tick(true,true,generation,Sample(.9,6),.9);
            check(next.AddAttempts==0,"Held input cannot contribute to recovery: "+scenario);
            time=1;next.Tick(true,true,generation,Sample(time,7),time);
            if(scenario!="recover" && scenario!="restart")
            {
                check(next.Complete && next.AddAttempts==0,"Recovery must fail closed: "+scenario);
                continue;
            }
            check(next.Started && next.NeutralReads==3 && next.AddAttempts==1,"Recovered with three neutral samples");
            check(next.FeedState==(scenario=="recover"?"recovered":"active"),"Separate automatic recovery from explicit resume");
            Rewired.ReInput.Pulse();
            var fresh=Rewired.ReInput.controllers.CustomControllers[0];
            check(fresh!=device && Array.TrueForAll(fresh.Values,v=>v==0),"Recreated device starts neutral");
            var motion=Sample(1.1,8);motion.Right.Trigger=.5;
            time=1.1;next.Tick(true,true,generation,motion,time);Rewired.ReInput.Pulse();
            check(fresh.Values[4]==.5f,"Only new trigger state reaches the replacement");
            time=1.7;Rewired.ReInput.Pulse();
            time=1.71;next.Tick(true,true,generation,Sample(time,9),time);
            if(scenario=="recover")
            {
                check(next.TakeExpiryRecovery(1.72)==null,"Only one automatic recovery per activation");
                next.DisableForResume(1.73);
                check(next.ResumeOnce(1.74)!=null,"A second expiry still permits explicit recovery");
            }
        }
        Rewired.ReInput.Reset();
    }

    internal static void CheckMovement(Action<bool,string> check)
    {
        Rewired.ReInput.Reset();
        const string profile=PublicOwnedRewiredInput.ObservedMenuPairProfile;
        var runtime=new Runtime();
        var adapter=new PublicOwnedRewiredInput(typeof(Rewired.ReInput).Assembly,new Rewired.InputManager_Base(),
            ()=>runtime.Clock,()=>true,false,PublicOwnedRewiredInput.PairChannels(profile));
        var local=new object();
        var sample=new MovementSample {Recipient=local,IsLocal=true,Generation=1,Context=StickContext.Gameplay,
            Body=350,Head=80,RightHand=260};
        var feed=new RewiredFiveInputDiagnostic(()=>adapter,5,.2,"refuse",false,profile,true)
            {Movement=new MovementConversion(local,MovementReference.RightHand,()=>sample)};
        for(int i=0;i<6;i++)
        {
            sample.Tick=runtime.Clock=i*.01;
            if(i==3)
            {
                runtime.LY=1;runtime.RX=-1;runtime.Trigger=.75f;
                runtime.LeftPressed=runtime.RightPressed=1UL<<(int)EVRButtonId.k_EButton_A;
            }
            if(i==4) sample.Body=null;
            if(i==5) {sample.Body=350;sample.Recipient=new object();}
            feed.Tick(true,true,1,Read(runtime,profile),runtime.Clock);
            if(i<3) continue;
            Rewired.ReInput.Pulse();
            var state=adapter.CaptureReadback();
            check(state.FailedFields==0 && state.PlayerAction29==(i==3?-1:0) &&
                Math.Abs(state.PlayerAction30.Value)<1e-6 && state.PlayerAction17==0 && state.PlayerAction18==1 &&
                state.PlayerAction31==-1 && state.PlayerAction32==0 && state.PlayerAction36==.75 &&
                state.PlayerAction23==1 && state.PlayerAction33==1,
                "Rewired changes only movement and releases it on missing body or wrong owner "+i);
        }
        feed.Cancel("end",.06);
        check(Rewired.ReInput.Subscribers==0,"Movement feed cleanup");
        Rewired.ReInput.Reset();
    }
    public static void Run(Action<bool,string> check)
    {
        var interrupted=new Backend();
        var opening=new RewiredFiveInputDiagnostic(()=>interrupted,5,.2,"refuse");
        interrupted.OnAdd=()=>opening.Cancel("focus_lost",.02);
        Admit(opening);
        check(opening.Complete && opening.Status=="complete" && opening.Reason=="focus_lost" &&
              interrupted.Removes==1 && interrupted.Sets==1 && interrupted.Expires==.02,
              "Cancellation during Add removes once and never publishes a fresh feed after cleanup");
        CheckTrackingRecovery(check);
        CheckExpiredSourceRecovery(check);
        CheckSameGenerationRecovery(check);
        var chordBackend=new Backend();
        int selected=-1,actions=0;
        var chord=new RewiredFiveInputDiagnostic(()=>chordBackend,5,.2,"refuse",sessionInput:true);
        int centers=0;
        chord.Shortcuts=new CameraShortcuts((slot,dx,dy)=>{selected=slot;++actions;},()=>++centers);
        Admit(chord);
        var gesture=Sample(.1,2);gesture.Right.Pressed=2;gesture.Right.Y=-1;gesture.Right.Trigger=1;
        chord.Tick(true,true,1,gesture,.1);
        check(actions==1 && selected==3 && chordBackend.Values.Trigger==0 && chordBackend.Values.LookY==0,
            "Rewired chord consumes trigger and look before public feed");
        gesture=Sample(.2,3);gesture.Right.Trigger=1;gesture.Left.X=.9;
        chord.Tick(true,true,1,gesture,.2);
        check(chordBackend.Values.Trigger==0 && chordBackend.Values.MoveX==0,"Rewired release tail remains neutral");
        chord.Tick(true,true,1,Sample(.3,4),.3);
        gesture=Sample(.4,5);gesture.Right.Trigger=1;
        chord.Tick(true,true,1,gesture,.4);
        check(chordBackend.Values.Trigger==1,"Rewired rearmed for gameplay");
        Series.Check(check, "Rewired hold requires released trigger and fires once", 5, 27, i =>
        {
            var held = Sample(i * .1, (uint)i + 1);
            held.Right.Pressed = 2 | 128;
            held.Right.Trigger = i < 16 ? 1 : 0;
            chord.Tick(true, true, 1, held, i * .1);
            return chordBackend.Values.Trigger == 0 && centers == (i < 24 ? 0 : 1);
        });
        chord.Tick(true,true,1,Sample(2.7,28),2.7);
        gesture=Sample(2.8,29);gesture.Right.Pressed=2;gesture.Right.X=1;
        chord.Tick(true,false,1,gesture,2.8);
        check(actions==1 && chordBackend.Values.Trigger==0,"Focus loss cannot invoke a shortcut");
        var longBackend=new Backend();
        var longRun=new RewiredFiveInputDiagnostic(()=>longBackend,5,.2,"refuse",sessionInput:true);
        Admit(longRun);
        var pressed=Sample(301,2);pressed.Right.Trigger=1;
        longRun.Tick(true,true,1,pressed,301);
        check(longRun.Status=="active" && longBackend.Values.Trigger==1 && longBackend.Expires==301.5,"Session Rewired extends only lifetime, retains sample expiry");
        longRun.DisableForResume(302);
        check(longBackend.Values.Trigger==0 && longBackend.Removes==1,"Long Rewired session disables neutral");
        var recovered=longRun.ResumeOnce(310);
        for(int i=0;i<3;++i) recovered.Tick(true,true,2,Sample(311+i,3),311+i);
        recovered.Tick(true,true,2,Sample(640,4),640);
        check(recovered.Status=="active" && longBackend.Expires==640.5,"Recovered Rewired session accepts later fresh samples");
        recovered.Tick(true,false,2,Sample(641,5),641);
        check(recovered.Complete && recovered.Reason=="focus_lost" && longBackend.Removes==2,"Long Rewired session releases on focus loss");
        int admissions=0;
        Backend currentDevice=null;
        var repeated=new RewiredFiveInputDiagnostic(()=>{admissions++;return currentDevice=new Backend();},5,.2,"refuse",sessionInput:true)
            {RepeatResume=true};
        repeated.DisableForResume(0);
        Admit(repeated);
        for(int cycle=1;cycle<=3;cycle++)
        {
            var previous=repeated;
            var previousDevice=currentDevice;
            var down=Sample(cycle,(uint)cycle+1);down.Right.Trigger=1;
            repeated.Tick(true,true,(ulong)cycle,down,cycle);
            repeated.DisableForResume(cycle+.1);
            repeated=previous.ResumeOnce(cycle+.2);
            check(previousDevice.Removes==1 && previousDevice.Values.Trigger==0 && previous.ResumeOnce(cycle+.21)==null,
                "Rewired release before repeated resume "+cycle);
            down=Sample(cycle+.3,(uint)cycle+1);down.Right.Trigger=1;
            repeated.Tick(true,true,(ulong)cycle+1,down,cycle+.3);
            check(repeated.NeutralReads==0 && admissions==cycle,"Rewired held controls block replacement "+cycle);
            for(int i=4;i<=6;i++)
            {
                double now=cycle+i*.1;
                repeated.Tick(true,true,(ulong)cycle+1,Sample(now,(uint)cycle+1),now);
            }
            check(repeated.ResumeCount==cycle && repeated.Status=="active" && admissions==cycle+1,
                "Fresh Rewired session admission "+cycle);
        }
        currentDevice.Preserve=true;
        repeated.DisableForResume(4);
        check(repeated.ResumeOnce(4.1)==null,"Unconfirmed cleanup blocks even a repeated session resume");
        foreach(string scenario in new[]{"normal","expired","changed","packet","cleanup","release","cancel","clock"})
        {
            var oldPad=new Backend();
            var fresh=new Backend();
            int created=0;
            var original=new RewiredFiveInputDiagnostic(()=>++created==1?oldPad:fresh,5,.2,"refuse");
            Admit(original);
            var held=Sample(.03,3);held.Right.Trigger=1;
            original.Tick(true,true,1,held,.03);
            oldPad.Preserve=scenario=="cleanup";oldPad.ThrowSet=scenario=="release";
            original.DisableForResume(.04);
            if(scenario=="cancel") original.Cancel("component_disabled",.05);
            var next=original.ResumeOnce(scenario=="clock"?.035:.06);
            check(original.ResumeOnce(.07)==null,"One recovery per explicit pause: "+scenario);
            if(scenario=="cleanup" || scenario=="release" || scenario=="cancel" || scenario=="clock")
            {
                check(next==null && created==1,"No recovery after "+scenario);
                continue;
            }
            held.StartedAt=held.CompletedAt=.08;
            next.Tick(true,true,2,held,.08);
            check(next.Resumed && next.NeutralReads==0 && created==1,"No held trigger replay");
            for(int i=0;i<3;i++)
            {
                double at=.1+i*.01;
                var reading=Sample(at,scenario=="packet"?1u:4u);
                if(scenario=="changed")reading.Left.Identity="other";
                next.Tick(true,true,2,reading,at);
                if(i<2)check(created==1,"Fresh neutral pair required");
            }
            if(scenario=="changed" || scenario=="packet")
            {
                check(next.Complete && created==1,"No controller substitution on recovery: "+scenario);
                continue;
            }
            check(next.Started && fresh.Adds==1 && fresh.Values.Trigger==0,"Recovered controller starts neutral");
            next.Tick(true,true,2,Sample(5.01,5),5.01);
            check(fresh.Expires<=5.02,"Recovered callback respects original deadline");
            if(scenario=="expired")
            {
                next.Tick(true,true,2,Sample(5.03,6),5.03);
                check(next.Complete && next.Reason=="window_deadline","Recovery does not renew the diagnostic window");
            }
            else
            {
                next.DisableForResume(5.011);
                check(next.ResumeOnce(5.012)==null && fresh.Removes==1,"No second recovery");
            }
        }
        foreach(string scenario in new[]{"clean","preserved","fault","clock","generation","held","replacement"})
        {
            var original=new Backend {Preserve=scenario=="preserved"};
            var resumedDevice=new Backend();
            int calls=0;
            var initial=new RewiredFiveInputDiagnostic(()=>calls++==0?original:resumedDevice,15,.2,"refuse",sessionInput:true){RepeatResume=true};
            Admit(initial);
            if(scenario=="fault") original.FaultReason="runtime_not_ready";
            var resumed=initial.PauseForLoading(scenario=="clock"?.01:.03,scenario=="generation"?2UL:1UL);
            check(initial.Complete && original.Removes>=1 && original.Values.Trigger==0,"Remove and neutralize before unloading");
            if(scenario=="clean" || scenario=="held" || scenario=="replacement")
            {
                check(resumed!=null && resumed.ResumeCount==1 && !resumed.Started,"Loading pauses through clean removal");
                foreach(double now in new[]{1,1.01,1.02})
                {
                    var pair=Sample(now);
                    if(scenario=="held")pair.Right.Trigger=1;
                    if(scenario=="replacement")pair.Left.Identity="foreign";
                    resumed.Tick(true,true,1,pair,now);
                }
                check(resumedDevice.Adds==(scenario=="clean"?1:0),"Only the same neutral pair can resume after loading");
            }
            else check(resumed==null,"Refuse loading restart after "+scenario);
        }
        var descriptor=RewiredChannelDescriptor.WithConfirm;
        check(descriptor.Count==6 && descriptor.ActionId(5)==23 && descriptor.ActionName(5)=="ConfirmButton",
            "Confirm profile requires a separate named action");
        for(int i=0;i<5;++i)check(descriptor.ActionId(i)==RewiredChannelDescriptor.Five.ActionId(i),"Preserve paired channels");
        const string observedConfirm=PublicOwnedRewiredInput.ObservedConfirmPairProfile;
        check(!Read(new Runtime {Declared=true},observedConfirm).Available &&
            !Read(new Runtime(),PublicOwnedRewiredInput.ConfirmPairProfile).Available,
            "Confirm profiles refuse the other axis declaration");
        foreach(string fault in new[]{"duplicate_serial","wrong_left_model","model_changed","left_metadata","post_metadata","metadata_unknown","invalid_pose"})
            check(!Read(new Runtime {Fault=fault},observedConfirm).Available,"Observed Confirm rejects "+fault);
        const string menuProfile=PublicOwnedRewiredInput.ObservedMenuPairProfile;
        check(!Read(new Runtime {Declared=true},menuProfile).Available,"Menu requires observed hands");
        Rewired.ReInput.Reset();
        var menuAdapter=new PublicOwnedRewiredInput(typeof(Rewired.ReInput).Assembly,new Rewired.InputManager_Base(),
            ()=>.1,()=>true,false,PublicOwnedRewiredInput.PairChannels(menuProfile));
        menuAdapter.Add();
        var menuDevice=Rewired.ReInput.controllers.CustomControllers[0];
        menuAdapter.SetDesired(new RewiredFiveValues {MoveX=.5,MoveY=-.75,Pause=true},1);
        Rewired.ReInput.Pulse();
        var menuState=menuAdapter.CaptureReadback();
        check(menuState.ChannelCount==9 && menuState.FailedFields==0 && menuState.PlayerAction17==.5 &&
              menuState.PlayerAction18==-.75 && menuState.PlayerAction29==.5 && menuState.PlayerAction30==-.75 &&
              menuState.PlayerAction33==1 && menuState.PlayerAction23==0,"Signed menu axes share movement without sending Confirm");
        menuAdapter.SetDesired(new RewiredFiveValues {Confirm=true},1);
        Rewired.ReInput.Pulse();
        menuState=menuAdapter.CaptureReadback();
        check(menuState.PlayerAction17==0 && menuState.PlayerAction18==0 && menuState.PlayerAction33==0 &&
              menuState.PlayerAction23==1,"Confirm after releasing navigation and pause");
        menuAdapter.Remove();
        check(menuAdapter.CleanupStatus=="owned_resources_removed" && Rewired.ReInput.Subscribers==0 &&
              Array.TrueForAll(menuDevice.Values,v=>v==0),"Menu removal neutralizes every channel and detaches callback");
        Rewired.ReInput.Reset();
        const string pauseProfile=PublicOwnedRewiredInput.ObservedPausePairProfile;
        var pauseDescriptor=RewiredChannelDescriptor.WithPause;
        check(pauseDescriptor.Count==7 && pauseDescriptor.ActionId(6)==33 && pauseDescriptor.ActionName(6)=="PauseButton",
            "Pause maps to the reviewed seventh channel");
        for(int i=0;i<6;i++) check(pauseDescriptor.ActionId(i)==RewiredChannelDescriptor.WithConfirm.ActionId(i),"Preserve Confirm profile channels");
        check(!Read(new Runtime {Declared=true},pauseProfile).Available,"Pause refuses declared hands");
        foreach(string confirmProfile in new[]{PublicOwnedRewiredInput.ConfirmPairProfile,observedConfirm,pauseProfile})
        {
            var confirmRuntime=new Runtime {Declared=confirmProfile==PublicOwnedRewiredInput.ConfirmPairProfile};
            var confirmDevice=new Backend();
            var confirmPair=new RewiredFiveInputDiagnostic(()=>confirmDevice,15,.2,"refuse",false,confirmProfile,true);
            foreach(double t in new[]{0,.01,.02,.03,.04,.05,.06,.07})
            {
                confirmRuntime.Clock=t;
                var input=Read(confirmRuntime,confirmProfile);
                if((t==0 && confirmProfile!=pauseProfile) || t==.04 || t==.05)input.Right.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
                if((t==0 && confirmProfile==pauseProfile) || t==.06)input.Left.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
                confirmPair.Tick(true,true,1,input,t);
                if(t>=.03)check(confirmDevice.Values.Pause==(confirmProfile==pauseProfile && t==.06),
                    "Pause only follows left A on the opted-in profile and releases");
                if(t>=.03)check(confirmPair.ConfirmDelivered==(t==.04 || t==.05),"Confirm delivery only follows a non-neutral update");
                if(t==.02)check(confirmDevice.Adds==0,"Held confirm blocks neutral admission");
                if(t>=.04)check(confirmDevice.Adds==1 && confirmDevice.Values.Confirm==(t==.04 || t==.05) && confirmDevice.Values.Trigger==0,
                    "Only right A confirms and release is neutral");
            }
        }
        const string declared=PublicOwnedRewiredInput.DeclaredPairProfile;
        var runtime=new Runtime {Declared=true};
        check(!Read(runtime).Available && !Read(new Runtime(),declared).Available,"Pair profiles never substitute for each other");
        foreach(string fault in new[]{"duplicate_serial","model_changed","left_metadata","post_metadata","metadata_unknown","invalid_pose"})
            check(!Read(new Runtime {Declared=true,Fault=fault},declared).Available,"Declared profile rejects "+fault);
        var declaredDevice=new Backend();
        var paired=new RewiredFiveInputDiagnostic(()=>declaredDevice,15,.2,"refuse",false,declared);
        foreach(double t in new[]{0,.01,.02,.03})
        {
            runtime.Clock=t;
            if(t==.03){runtime.LY=.8f;runtime.RX=-.6f;runtime.Trigger=1;}
            paired.Tick(true,true,1,Read(runtime,declared),t);
        }
        check(declaredDevice.Adds==1 && declaredDevice.Values.MoveY>0 && declaredDevice.Values.LookX<0 && declaredDevice.Values.Trigger==1,"Declared controllers feed both sticks and right trigger");
        runtime.Clock=.04;
        var replacement=Read(runtime,declared);
        replacement.Left.Model="Replacement";
        paired.Tick(true,true,1,replacement,.04);
        check(paired.Complete && declaredDevice.Removes==1,"Changing a declared controller model ends the window");
        var r=new Runtime {LX=.35f,LY=.6f,RX=-.6f,RY=.1f,Trigger=.5984252f};var sample=Read(r);
        check(sample.Available && sample.Left.X==r.LX && sample.Right.Trigger==r.Trigger && r.States==2 && r.Properties==12 && r.Metadata==30,"Both joint reads publish only after independent initial/post/final complete property brackets and exact repeated signatures");
        foreach(string fault in new[]{"invalid_index","duplicate_index","initial_class","initial_role","property_error","empty_identity","oversized_identity","zero_identity","wrong_left_model","duplicate_serial","serial_changed","model_changed","left_changes_during_right_post","metadata_unknown","post_metadata","left_metadata","post_class","post_role","disconnected","invalid_pose","nonfinite_pose","joint_false","right_joint_false","throw_joint","throw_property","query_long","query_regressed"})
        {
            r=new Runtime {Fault=fault};sample=Read(r);check(!sample.Available && sample.Left.X==0 && sample.Right.Trigger==0,"Rejected pair never publishes partial hand output: "+fault);
            if(fault=="invalid_index" || fault=="duplicate_index" || fault=="initial_class" || fault=="initial_role") check(r.States==0,"Foreign initial context never polls joint state: "+fault);
        }
        foreach(string fault in new[]{"bootstrap","bootstrap_model"})
        {r=new Runtime {Fault=fault};check(!Read(r).Available && r.States==2,"Role-valid initial properties may prime without publication: "+fault);check(Read(r).Available,"Next stable pair establishes its own complete brackets after priming: "+fault);}
        foreach(float value in new[]{Single.NaN,Single.PositiveInfinity,-1.01f,1.01f}) foreach(int channel in new[]{0,1,2,3})
        {r=new Runtime();if(channel==0)r.LX=value;if(channel==1)r.LY=value;if(channel==2)r.RX=value;if(channel==3)r.RY=value;check(!Read(r).Available,"Every signed paired source component refuses invalid raw bounds: "+channel);}
        foreach(float value in new[]{Single.NaN,Single.PositiveInfinity,-.01f,1.01f}) {r=new Runtime {Trigger=value};check(!Read(r).Available,"Observed right axis1X rejects invalid trigger without normalization");}
        var b=new Backend();var d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");d.Tick(false,true,1,Sample(0),0);d.Tick(true,true,1,Sample(.01),.01);d.Tick(true,true,1,Sample(.02),.02);check(b.Adds==0,"Disabled state does not count toward three neutral owner updates");d.Tick(true,true,1,Sample(.03),.03);check(b.Adds==1,"Three fresh neutral pair reads admit one compiled five-channel backend");
        var moving=Sample(.1,2);moving.Left.X=.6;moving.Left.Y=-.4;moving.Right.X=-.6;moving.Right.Y=.4;moving.Right.Trigger=.7;d.Tick(true,true,1,moving,.1);
        check(b.Values.MoveX>0 && b.Values.MoveY<0 && b.Values.LookX<0 && b.Values.LookY>0 && b.Values.Trigger==.7 && Math.Abs(b.Expires-.6)<1e-9 && b.Readbacks==0,"Independent radial sticks and raw trigger retain signs with500ms expiry and no default readback queries");
        var panelBackend = new Backend();
        var panelFeed = new RewiredFiveInputDiagnostic(() => panelBackend, 5, .2, "refuse", sessionInput: true);
        var reservation = new PairedPanelReservation();
        bool panelOpen = true;
        bool panelWasOpen = false;
        int panelReads = 0;
        Func<RewiredPairSample,bool,bool> reserve = (pair, neutral) =>
        {
            ++panelReads;
            bool blocked = reservation.Sample(panelWasOpen, panelOpen, false, neutral);
            panelWasOpen = panelOpen;
            return blocked;
        };
        Admit(panelFeed);
        panelFeed.Tick(true, true, 1, moving, .1, reserve);
        check(panelReads == 1 && panelBackend.Values.Trigger == 0 && panelBackend.Values.MoveX == 0 &&
            panelBackend.Values.LookX == 0, "Open panel neutralizes the validated gameplay feed");
        panelOpen = false;
        moving.StartedAt = moving.CompletedAt = .12;
        panelFeed.Tick(true, true, 1, moving, .12, reserve);
        check(panelBackend.Values.Trigger == 0, "Closing panel does not pass through a held trigger");
        panelFeed.Tick(true, true, 1, Sample(.13, 3), .13, reserve);
        moving = Sample(.14, 4);
        moving.Right.Trigger = .7;
        panelFeed.Tick(true, true, 1, moving, .14, reserve);
        check(panelBackend.Values.Trigger == .7, "Fresh neutral re-arms gameplay after the panel closes");
        panelFeed.Tick(true, false, 1, Sample(.15, 5), .15, reserve);
        check(panelReads == 4 && panelBackend.Values.Trigger == 0 && panelBackend.Removes == 1,
            "Focus loss skips panel input and releases the real feed lifecycle");
        check(reservation.Sample(false, false, true, false), "Reserved stick press never passes through");
        check(!reservation.Sample(false, false, false, true), "Release after failed UI open restores input");

        var activity=new RenderActivity();
        var camera=new RenderActivity();
        for(int i=0;i<16;i++) camera.Submitted(i*.125,11);
        check(!camera.CameraReady(11,2),"Wall time alone cannot complete start camera admission");
        camera.Submitted(2,11);
        check(camera.CameraReady(11,2) && !camera.CameraReady(12,2),"Only the acknowledged camera can open input");
        check(!camera.CameraReady(11,2.25) && !camera.CameraReady(11,1.99),"Stale and regressed clocks block start camera admission");
        camera.Submitted(2.25,11);
        check(!camera.CameraReady(11,2.25),"A quarter-second submission gap restarts camera settling");
        for(int i=1;i<=16;i++) camera.Submitted(2.25+i*.125,11);
        camera.Submitted(4.375,12);
        check(!camera.CameraReady(12,4.375),"A replacement camera cannot inherit another camera's submission history");
        for(int i=1;i<=16;i++) camera.Submitted(4.375+i*.125,12);
        camera.SkipPanelPair();
        camera.Submitted(6.5,12);
        check(!camera.CameraReady(12,6.5),"Skipped UI pair resets pending admission");
        for(int i=1;i<=16;i++) camera.Submitted(6.5+i*.125,12);
        camera.Interrupt();
        camera.Submitted(8.625,12);
        check(!camera.CameraReady(12,8.625),"Disable and camera loss reset pending admission");
        activity.SkipPanelPair();
        check(!activity.AllowsInput(true,.1),"A skip before first submit cannot authorize input");
        activity.Submitted(.125);
        activity.SkipPanelPair();
        check(!activity.Active && !activity.AllowsInput(false,.15),"A discarded pair reports inactive and cannot admit new input");
        check(!activity.AllowsInput(true,.12) && !activity.AllowsInput(true,double.NaN),"Invalid retry clocks refuse input");
        d.Tick(activity.AllowsInput(d.Started,.15),true,1,Sample(.15,3),.15);
        check(d.Started && b.Removes==0 && b.Values.Trigger==0 && b.Values.MoveX==0,"Existing pair processes neutral release during panel retry");
        activity.SkipPanelPair();
        activity.SkipPanelPair();
        check(activity.AllowsInput(true,.374) && !activity.AllowsInput(true,.375),"Retries cannot extend the last submit by 250ms or more");
        activity.Submitted(.2);
        d.Tick(activity.AllowsInput(d.Started,.21),true,1,Sample(.21,4),.21);
        check(activity.Active && d.Started && b.Adds==1,"Submission resumes with the same admitted controller");
        activity.SkipPanelPair();
        activity.Interrupt();
        activity.SkipPanelPair();
        d.Tick(activity.AllowsInput(d.Started,.22),true,1,Sample(.22,5),.22);
        check(d.Complete && b.Removes==1 && d.Reason=="session_disabled","Interruption clears retry permission and removes input immediately");
        foreach(string fault in new[]{"left_identity","right_identity","left_role","left_model","right_signature","left_packet","right_packet","missing","old_query","generation","focus","clock"})
        {
            b=new Backend();d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");Admit(d);moving=Sample(.1);ulong generation=1;bool focus=true;double now=.1;
            if(fault=="left_identity")moving.Left.Identity="replacement";if(fault=="right_identity")moving.Right.Identity="replacement";if(fault=="left_role")moving.Left.Role=ETrackedControllerRole.RightHand;if(fault=="left_model")moving.Left.Model="unknown";if(fault=="right_signature")moving.Right.Signature="2,3,0,0,0";if(fault=="left_packet")moving.Left.Packet=0;if(fault=="right_packet")moving.Right.Packet=0;if(fault=="missing")moving.Available=false;if(fault=="old_query")moving.StartedAt=moving.CompletedAt=-1;if(fault=="generation")generation=2;if(fault=="focus")focus=false;if(fault=="clock")now=.001;
            d.Tick(true,focus,generation,moving,now);check(d.Complete && b.Removes==1 && b.Values.MoveX==0 && b.Values.LookY==0 && b.Values.Trigger==0,"Any admitted hand/session/source fault releases all five channels: "+fault);d.Tick(true,true,1,Sample(.2),.2);check(b.Adds==1,"Completed pair never recreates or resubscribes: "+fault);
        }
        foreach(string held in new[]{"left_diagonal","right_diagonal","trigger","left_button","right_button"})
        {
            b=new Backend();d=new RewiredFiveInputDiagnostic(()=>b,15,.1,"refuse");moving=Sample(0);
            if(held=="left_diagonal")moving.Left.X=moving.Left.Y=.095;if(held=="right_diagonal")moving.Right.X=moving.Right.Y=.095;if(held=="trigger")moving.Right.Trigger=Double.Epsilon;if(held=="left_button")moving.Left.Pressed=1;if(held=="right_button")moving.Right.Pressed=1;
            for(int i=0;i<3;++i) {moving.StartedAt=moving.CompletedAt=i*.01;d.Tick(true,true,1,moving,i*.01);}check(b.Adds==0 && d.NeutralReads==0,"Both radial sticks, exact trigger zero and all pressed buttons protect initial admission: "+held);
        }
        b=new Backend();d=new RewiredFiveInputDiagnostic(()=>b,5,.2,"refuse",true);Admit(d);check(b.Readbacks==1,"Five-channel fixed readback captures once after creation when opted in");for(int i=3;i<50;++i)d.Tick(true,true,1,Sample(i*.01),(i*.01));check(b.Readbacks==1,"Repeated normal updates do not exceed1Hz public readback bound");d.Tick(true,true,1,Sample(6),6);check(d.Complete && b.Removes==1 && d.Reason=="window_deadline","Five-channel window ends and removes at bounded deadline");
        b=new Backend {Preserve=true};d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");Admit(d);d.Cancel("stop",.1);check(d.Status=="cleanup_unconfirmed" && b.Removes==2,"Unknown ownership cleanup stays bounded and disclosed");
        foreach(bool addFault in new[]{true,false})
        {b=new Backend {ThrowAdd=addFault,ThrowSet=!addFault};d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");Admit(d);check(d.Complete && b.Removes==1,"Partial creation or desired-state failure still performs bounded owned cleanup");}
        b=new Backend();d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");d.Tick(true,true,1,Sample(0),0);d.Tick(true,true,1,Sample(0),.01);check(d.NeutralReads==0 && b.Adds==0,"Replayed query interval cannot become three fresh neutral reads");
        b=new Backend();d=new RewiredFiveInputDiagnostic(()=>b,15,.2,"refuse");moving=Sample(0,uint.MaxValue);d.Tick(true,true,1,moving,0);moving=Sample(.01,0);d.Tick(true,true,1,moving,.01);moving=Sample(.02,0);d.Tick(true,true,1,moving,.02);check(b.Adds==1,"Independent wrap-aware packet rules allow new neutral samples across packet wrap");
        moving=Sample(.03,0);d.Tick(true,true,1,moving,.03);check(!d.Complete,"Repeated SDK packets are permitted with freshly completed bounded queries");
        moving=Sample(.03,0);d.Tick(true,true,1,moving,.04);check(d.Complete && b.Removes==1,"An old complete query cannot refresh an admitted source expiry");
        Rewired.ReInput.Reset();double clock=0;var adapter=Adapter(()=>clock);adapter.Add();var device=Rewired.ReInput.controllers.CustomControllers[0];var values=new RewiredFiveValues {MoveX=.3,MoveY=-.4,LookX=-.5,LookY=.6,Trigger=.7};adapter.SetDesired(values,1);values.MoveX=.99;clock=.1;Rewired.ReInput.Pulse();var rb=adapter.CaptureReadback();
        check(device.Values.Length==5 && device.Values[0]==.3f && device.Values[4]==.7f && rb.PlayerAction29==device.Values[0] && rb.PlayerAction30==device.Values[1] && rb.PlayerAction31==device.Values[2] && rb.PlayerAction32==device.Values[3] && rb.PlayerAction36==device.Values[4] && rb.FailedFields==0,"Actual public fixture aggregates exactly ordered actions29/30/31/32/36 and copies desired struct");
        check(Rewired.ReInput.players.SystemPlayer.controllers.maps.Content[0].enabled && Rewired.ReInput.Subscribers==1,"Five-channel map uses the admitted owned enabled-child transition and one ordinary public callback");
        if(Environment.GetEnvironmentVariable("UGEVR_BENCH_REWIRED")=="1")
        {
            for(int round=0;round<4;++round)
            {
                var timer=new System.Diagnostics.Stopwatch();
                long allocated=GC.GetAllocatedBytesForCurrentThread();
                int initial=adapter.AppliedUpdates;
                timer.Start();
                for(int pulse=0;pulse<1000;++pulse) Rewired.ReInput.Pulse();
                timer.Stop();
                long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
                check(adapter.AppliedUpdates==initial+1000,"Benchmark feeds every update");
                Console.WriteLine("Rewired callback {0:F1} us, {1} bytes per update",timer.Elapsed.TotalMilliseconds,bytes/1000);
            }
        }
        clock=1;Rewired.ReInput.Pulse();check(Array.TrueForAll(device.Values,v=>v==0) && adapter.FaultReason=="source_expired_or_clock_invalid","Callback expiry releases every intact owned channel");adapter.Remove();check(!adapter.NeedsCleanup && Rewired.ReInput.Data.Deletes==1,"Intact five-channel resources remove through exact owned public lifecycle");
        foreach(double delayed in new[]{1.0,1.25,.05,double.NaN,double.PositiveInfinity})
        {
            Rewired.ReInput.Reset();
            int reads=0;
            bool stall=false;
            adapter=Adapter(()=>!stall ? 0 : ++reads==1 ? .1 : delayed);
            adapter.Add();
            device=Rewired.ReInput.controllers.CustomControllers[0];
            adapter.SetDesired(new RewiredFiveValues {MoveX=.7,Trigger=.8},1);
            Rewired.ReInput.Pulse();
            stall=true;
            Rewired.ReInput.Pulse();
            stall=false;
            check(adapter.AppliedUpdates==1 && Array.TrueForAll(device.Values,v=>v==0) &&
                adapter.LastFailure.Category==(delayed==1 || delayed==1.25 ? "source_refresh_expired" : "backend_clock_invalid"),
                "Reject stale or invalid time after callback ownership validation");
            if(delayed==1.25) check(adapter.CallbackTiming().Contains("expiryOverrunMs=250.000"),"Record source overrun");
            adapter.Remove();
            check(!adapter.NeedsCleanup,"Late callback keeps owned cleanup available");
        }
        foreach(int channel in new[]{0,1,2,3,4}) foreach(string change in new[]{"definition_axis","runtime_axis","calibration","curve","identifier","map"})
        {
            Rewired.ReInput.Reset();clock=0;adapter=Adapter(()=>clock);adapter.Add();device=Rewired.ReInput.controllers.CustomControllers[0];adapter.SetDesired(new RewiredFiveValues {MoveX=.3,MoveY=.4,LookX=.5,LookY=.6,Trigger=.7},1);clock=.1;Rewired.ReInput.Pulse();
            if(change=="definition_axis")Rewired.ReInput.Data.Definitions[0].axes[channel].invert=true;if(change=="runtime_axis")device.Axes[channel].pollingDeadZone=.2f;if(change=="calibration")device.calibrationMap.Axes[channel].invert=true;if(change=="curve")device.calibrationMap.Axes[channel].sensitivityCurve.postWrapMode=1;if(change=="identifier")device.AxisElementIdentifiers[channel].name="changed";if(change=="map")Rewired.ReInput.players.SystemPlayer.controllers.maps.Content[0].Entries[channel].actionId=99;
            clock=1;Rewired.ReInput.Pulse();try {adapter.Remove();}catch {}
            check(adapter.NeedsCleanup && Rewired.ReInput.controllers.Destroys==0 && Rewired.ReInput.Data.Deletes==0,"Changes to any of five original channels preserve uncertain resources: "+channel+"/"+change);
            check(change=="map"?Array.TrueForAll(device.Values,v=>v==0):device.Values[4]==.7f,"Only intact original channels can receive release after changed mappings/configuration: "+channel+"/"+change);
        }
        Rewired.ReInput.Reset();clock=0;adapter=Adapter(()=>clock);adapter.Add();bool invalid=false;try {adapter.SetDesired(new RewiredFiveValues {MoveX=Double.NaN},1);}catch(ArgumentException){invalid=true;}check(invalid,"Caller cannot replace complete desired state with invalid values");adapter.Remove();Rewired.ReInput.Reset();
        foreach(string xmlFault in new[]{"missing","duplicate","numeric","nested"})
        {
            Rewired.ReInput.Reset();clock=0;Rewired.ControllerMap.XmlTransform=xml=>xmlFault=="missing"?xml.Replace("<enabled>false</enabled>",""):xmlFault=="duplicate"?xml.Replace("<enabled>false</enabled>","<enabled>false</enabled><enabled>false</enabled>"):xmlFault=="numeric"?xml.Replace("<enabled>false</enabled>","<enabled>0</enabled>"):xml.Replace("<enabled>false</enabled>","<wrapper><enabled>false</enabled></wrapper>");
            adapter=Adapter(()=>clock);bool refused=false;try {adapter.Add();}catch {refused=true;}check(refused && Rewired.ReInput.Subscribers==0,"Five-entry activation does not mask missing/duplicate/numeric/nested serialized enabled fields: "+xmlFault);try {adapter.Remove();}catch {}
        }
        Rewired.ReInput.Reset();clock=0;adapter=Adapter(()=>clock);adapter.Add();Rewired.Player.NonfiniteActionRead=true;rb=adapter.CaptureReadback();check(rb.PlayerAction29==null && rb.PlayerAction30==null && rb.PlayerAction31==null && rb.PlayerAction32==null && rb.PlayerAction36==null && rb.NonfiniteFields!=0,"Unavailable/nonfinite fixed five-action observations never become zero values");Rewired.Player.NonfiniteActionRead=false;adapter.Remove();Rewired.ReInput.Reset();
    }
}
