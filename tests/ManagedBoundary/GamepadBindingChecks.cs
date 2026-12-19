using System;
using System.Reflection;
using System.Threading;
using Ugevr;
using Valve.VR;
using Hub=UnityEngine.InputSystem.InputSystem;
using Pad=UnityEngine.InputSystem.Gamepad;

static class GamepadBindingChecks
{
    sealed class Fixture
    {
        public int SingleFactories,DualFactories,SingleReads,DualReads;
        public bool ThrowPair;
        public LegacyRightSample Single=new LegacyRightSample {Available=true,Identity="invented-right",Index=2,Packet=17};
        public LegacyPairSample Pair=new LegacyPairSample {Available=true,
            Left=new LegacyHandSample {Available=true,Index=1,Role=ETrackedControllerRole.LeftHand,Identity="invented-left",Axis0Type=2,Packet=17},
            Right=new LegacyHandSample {Available=true,Index=2,Role=ETrackedControllerRole.RightHand,Identity="invented-right",Axis0Type=2,Packet=17}};
        public GamepadDiagnosticBinding Binding(string profile=OuterGamepadCompatibilityProfile.DualName,int neutral=3,bool activation=true,bool session=true,bool rewired=false,bool engine=false,bool sessionInput=false,string policy="refuse")
        {
            return new GamepadDiagnosticBinding(activation,session,rewired,engine,profile,5,.2,policy,neutral,
                delegate {++SingleFactories;return new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,false);},
                delegate {++DualFactories;return new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true);},
                delegate {++SingleReads;return Single;},delegate {++DualReads;if(ThrowPair)throw new InvalidOperationException("No private identity in reason.");return Pair;},sessionInput:sessionInput);
        }
    }
    internal static void CheckMovement(Action<bool,string> check)
    {
        foreach(var mode in new[]{"default","game","head","left","right","timed"})
        {
            Hub.Reset();
            var fixture=new Fixture();
            var binding=fixture.Binding(sessionInput:mode!="timed");
            var local=new object();
            var sample=new MovementSample {Recipient=local,IsLocal=true,Generation=1,Context=StickContext.Gameplay,
                Body=30,Head=120,LeftHand=-60,RightHand=210};
            int reads=0;
            var reference=mode=="game"?MovementReference.Game:mode=="left"?MovementReference.LeftHand:
                mode=="right"?MovementReference.RightHand:MovementReference.Head;
            if(mode!="default") binding.Dual.Movement=new MovementConversion(local,reference,()=>{
                ++reads;
                if(sample.Tick==2) throw new InvalidOperationException();
                return sample;
            });
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            fixture.Pair.Left.Y=.6;
            fixture.Pair.Right.X=-.6;
            fixture.Pair.Right.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
            void Observe(double time,double x,double y,string label)
            {
                binding.Tick(true,true,1,time);
                Hub.NormalUpdate();
                var pad=Pad.current;
                var stick=pad.leftStick.Value;
                check(Math.Abs(stick.x-x)<1e-6 && Math.Abs(stick.y-y)<1e-6 &&
                      pad.rightStick.Value.x==-.5f && pad.rightStick.Value.y==0 && pad.buttonWest.isPressed,
                      "Owned stick, look and action: "+label);
            }
            sample.Tick=.3;
            Observe(.3,mode=="head"?.5:mode=="left"?-.5:0,
                mode=="right"?-.5:mode=="head" || mode=="left"?0:.5,mode);
            if(mode=="game" || mode=="default" || mode=="timed")
            {
                var raw=Pad.current.leftStick.Value;
                check(reads==0 && BitConverter.SingleToInt32Bits(raw.x)==0 &&
                    BitConverter.SingleToInt32Bits(raw.y)==BitConverter.SingleToInt32Bits(.5f),
                    "Unconverted routes retain exact stick bits without sampling player state");
            }
            if(mode=="head")
            {
                sample.Tick=.35;sample.Head=-60;
                Observe(.35,-.5,0,"heading change with held stick and unchanged packets");
                Observe(.4,0,0,"stale tick releases held motion");
                sample.Tick=.5;sample.Recipient=new object();
                Observe(.5,0,0,"different player");
                sample.Tick=.6;sample.Recipient=local;sample.IsLocal=false;
                Observe(.6,0,0,"lost local authority");
                sample.Tick=.7;sample.IsLocal=true;sample.Generation=2;
                Observe(.7,0,0,"wrong generation");
                sample.Tick=.8;sample.Generation=1;sample.Head=double.NaN;
                Observe(.8,0,0,"nonfinite head");
                sample.Tick=.9;sample.Context=StickContext.Menu;
                Observe(.9,0,.5,"menu uses original axes");
                sample.Tick=1;sample.Context=StickContext.Unknown;
                Observe(1,0,0,"unknown context");
                sample.Tick=1.1;sample.Context=StickContext.Gameplay;sample.Head=75;
                fixture.Pair.Left.X=.6;
                Observe(1.1,(Math.Sqrt(.72)-.2)/.8,0,"diagonal magnitude");
                sample.Tick=2;
                Observe(2,0,0,"provider failure");
            }
            if(mode=="left")
            {
                sample.Tick=.4;sample.LeftHand=null;
                Observe(.4,0,0,"no fallback to other hand or head");
            }
            binding.Cancel("end",2.1);
        }
        Hub.Reset();
    }
    static void CheckInitialPacketOrder(Action<bool,string> check)
    {
        foreach(bool left in new[]{true,false})
        {
            Hub.Reset();
            var fixture=new Fixture();
            var binding=fixture.Binding(sessionInput:true);
            fixture.Pair.Left.X=.8;
            fixture.Pair.Right.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
            binding.Tick(true,true,1,0);
            binding.Tick(true,false,1,.1);
            fixture.Pair.Left.X=.1;
            fixture.Pair.Right.Pressed=0;
            if(left) fixture.Pair.Left.Packet=16;else fixture.Pair.Right.Packet=16;
            for(int i=0;i<3;i++) binding.Tick(true,true,1,.2+i*.1);
            check(binding.Dual.Reason=="hand_packet_regressed" && binding.Dual.NeutralReads==0 &&
                fixture.DualFactories==0 && Hub.Queues==0,"Older neutral packets cannot supersede held input across focus loss");

            fixture.Pair.Left.Packet=fixture.Pair.Right.Packet=18;
            binding.Tick(true,true,1,.5);
            binding.Tick(true,true,1,.6);
            fixture.Pair.Right.Packet=17;
            binding.Tick(true,true,1,.7);
            check(binding.Dual.NeutralReads==0 && Hub.Adds==0,"Regression on the third read discards both neutral reads");
            fixture.Pair.Right.Packet=19;
            for(int i=0;i<3;i++) binding.Tick(true,true,1,.8+i*.1);
            binding.Tick(true,true,1,1.1);
            check(Hub.Adds==1 && Hub.Queues==0,"Steady packets with deadzone drift admit without replay");
            fixture.Pair.Right.Packet++;
            fixture.Pair.Right.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
            binding.Tick(true,true,1,1.2);
            Hub.NormalUpdate();
            var owned=UnityEngine.InputSystem.Gamepad.current;
            check(Hub.Queues==1 && owned.buttonWest.isPressed && owned.leftStick.Value.x==0,
                "Only the new press reaches the owned pad");
            binding.Tick(true,false,1,1.3);
            Hub.NormalUpdate();
            binding.Tick(true,false,1,1.4);
            check(!owned.buttonWest.isPressed && !owned.added && Hub.Removes==1 && Hub.Queues==2,
                "Focus cancellation neutralizes the held button once before removal");
        }
        foreach(string context in new[]{"generation","device","wrap","timed"})
        {
            Hub.Reset();
            var fixture=new Fixture();
            var binding=fixture.Binding(sessionInput:context!="timed");
            if(context=="wrap") fixture.Pair.Left.Packet=UInt32.MaxValue;
            binding.Tick(true,true,1,0);
            binding.Tick(true,true,1,.1);
            fixture.Pair.Left.Packet=0;
            if(context=="device") fixture.Pair.Left.Identity="replacement";
            ulong generation=context=="generation"?2UL:1UL;
            binding.Tick(true,true,generation,.2);
            if(context=="generation" || context=="device")
            {
                check(Hub.Adds==0 && binding.Dual.NeutralReads==1,"New context starts its own neutral count "+context);
                binding.Tick(true,true,generation,.3);
                binding.Tick(true,true,generation,.4);
            }
            check(Hub.Adds==1 && Hub.Queues==0,"Admission preserves packet wrap, independent contexts and timed diagnostics "+context);
            binding.Cancel("test_end",.5);
        }
    }
    static void CheckGameplayCompetition(Action<bool,string> check)
    {
        const string conflict="competing_gamepad_disconnect_and_restart";
        Hub.Reset();
        for(int i=0;i<256;i++) Hub.Devices.Add(new UnityEngine.InputSystem.InputDevice());
        var crowded=new Fixture().Binding(sessionInput:true);
        for(int i=0;i<3;i++) crowded.Tick(true,true,1,i*.1);
        check(crowded.Dual.Reason=="gamepad_inventory_unconfirmed" && Hub.Registers==0,
            "An incomplete public inventory cannot authorize ownership");
        foreach(string mode in new[]{"current","idle","registration","active","pending","draining","remove_failed","timed"})
        {
            Hub.Reset();
            var physical=new Pad {added=true,enabled=true,layout="physical"};
            physical.buttonWest.isPressed=mode!="idle";
            void Connect()
            {
                Hub.Devices.Add(physical);
                if(mode!="idle") physical.MakeCurrent();
            }
            if(mode=="current" || mode=="idle" || mode=="timed") Connect();
            if(mode=="registration") Hub.onLayoutChange+=(name,change)=>{
                if(change==UnityEngine.InputSystem.InputControlLayoutChange.Added) Connect();
            };
            var f=new Fixture();
            var binding=f.Binding(sessionInput:mode!="timed",policy:"prefer-owned");
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            if(mode=="timed")
            {
                check(binding.DualFeedState=="active" && Pad.current!=physical,"Timed prefer-owned still selects its own pad");
                binding.Cancel("end",.3);
                check(Pad.current==physical,"Timed cleanup restores prior current");
                continue;
            }
            if(mode=="current" || mode=="idle" || mode=="registration")
            {
                check(Hub.Registers==(mode=="registration"?1:0) && Hub.Adds==0 && Hub.Queues==0 &&
                    Pad.current==(mode=="idle"?null:physical),"Gameplay cannot seize an existing pad "+mode);
            }
            else
            {
                f.Pair.Left.X=.1;
                binding.Tick(true,true,1,.3);
                check(Hub.Queues==0,"Drift sends no state");
                f.Pair.Left.X=.85;f.Pair.Right.Pressed=1UL<<(int)EVRButtonId.k_EButton_A;
                f.Pair.Left.Packet++;f.Pair.Right.Packet++;
                binding.Tick(true,true,1,.4);
                check(Hub.Queues==1 && Hub.Pending[0].Item2.leftStick.x>.7f,"Deliberate VR movement reaches owned pad");
                if(mode!="pending") Hub.NormalUpdate();
                if(mode=="draining") binding.Pause("session_disabled",.45);
                Connect();
                Hub.RemoveAlwaysThrow=mode=="remove_failed";
                binding.Tick(true,true,1,.5);
                Hub.NormalUpdate();
                check(Pad.current==physical && physical.buttonWest.isPressed && Hub.Queues==(mode=="draining"?2:1) &&
                    !binding.Dual.ReleaseObserved,"Conflict never queues another event or claims release "+mode);
                if(mode=="remove_failed")
                {
                    check(binding.DualFeedState=="cleanup_unconfirmed" && binding.Dual.Reason==conflict && Hub.Removes==2,
                        "Cleanup failure retains the conflict and bounded removal attempts");
                    continue;
                }
            }
            check(binding.Complete && binding.Dual.Reason==(mode=="draining"?"session_disabled":conflict) &&
                binding.Dual.CleanupStatus.Contains("gameplayRefusal="+conflict) &&
                Hub.Layouts.Count==0 && Hub.DeviceObservers==0 && Hub.Devices.Count==2 && Hub.Devices.Contains(physical),
                "Only the injector's device and layout are removed "+mode);
            int adds=Hub.Adds;
            Hub.RemoveDevice(physical);
            binding.RequestDualResume();
            f.Pair=new Fixture().Pair;
            for(int i=6;i<10;i++) binding.Tick(true,true,1,i*.1);
            check(binding.DualFeedState=="stopped" && Hub.Adds==adds,"Neutral input cannot reopen a refused feed "+mode);
        }
    }
    public static void Run(Action<bool,string> check)
    {
        CheckGameplayCompetition(check);
        CheckInitialPacketOrder(check);
        Hub.Reset();var f=new Fixture();var binding=f.Binding("invalid",0,false,false,true,true);binding.Tick(true,true,1,0);binding.Pause("pause",.1);binding.Cancel("cancel",.2);
        check(binding.Single==null && binding.Dual==null && f.SingleFactories==0 && f.DualFactories==0 && f.SingleReads==0 && f.DualReads==0 && Hub.Registers==0,"Explicit activation off selects no policy, reader or backend even with invalid/conflicting configuration");
        foreach(string fault in new[]{"missing-session","rewired","engine","unknown-profile","dual-neutral1","dual-neutral2","dual-neutral4","dual-neutral10"})
        {
            f=new Fixture();bool refused=false;int count=fault=="dual-neutral1"?1:fault=="dual-neutral2"?2:fault=="dual-neutral4"?4:fault=="dual-neutral10"?10:3;
            try {f.Binding(fault=="unknown-profile"?"none":OuterGamepadCompatibilityProfile.DualName,count,true,fault!="missing-session",fault=="rewired",fault=="engine");}catch(ArgumentException){refused=true;}
            check(refused && f.SingleFactories==0 && f.DualFactories==0 && f.SingleReads==0 && f.DualReads==0,"Activation preflight refuses its selected conflict/profile/neutral value before any reader/backend: "+fault);
        }
        foreach(string profile in new[]{OuterGamepadCompatibilityProfile.Name,OuterGamepadCompatibilityProfile.WakeName,OuterGamepadCompatibilityProfile.ButtonOnlyWakeName,OuterGamepadCompatibilityProfile.ObservedAxis0Name})
        {
            Hub.Reset();f=new Fixture();binding=f.Binding(profile,1);binding.Tick(true,true,1,0);
            check(binding.Single!=null && binding.Dual==null && binding.SupportsIdentityCapture && binding.Single.Status=="active" && f.SingleReads==1 && f.SingleFactories==1 && f.DualFactories==0 && f.DualReads==0,"Existing explicit single-hand profile retains only its reader/backend and private identity support: "+profile);
            binding.Cancel("end",.1);check(binding.Complete && Hub.Devices.Count==1,"Single-hand lifecycle cancellation removes only its selected owned device: "+profile);
        }
        foreach(int count in new[]{1,10})
        {Hub.Reset();f=new Fixture();binding=f.Binding(OuterGamepadCompatibilityProfile.WakeName,count);for(int n=0;n<count;++n)binding.Tick(true,true,1,n*.1);check(binding.Single.RequiredNeutralReads==count && f.SingleFactories==1,"Single-hand route retains configured neutral-read endpoint: "+count);binding.Cancel("end",2);}
        Hub.Reset();f=new Fixture();binding=f.Binding();
        check(binding.Dual!=null && binding.Single==null && !binding.SupportsIdentityCapture && f.DualFactories==0 && f.SingleFactories==0,"Dual selection owns only its pair policy and explicitly declines single-hand private identity capture");
        binding.Tick(false,true,1,0);binding.Tick(true,false,1,.1);
        check(f.SingleReads==0 && f.DualReads==0 && Hub.Registers==0,"Disabled/focus guards suppress both readers and backend creation in the actual binding");
        binding.Tick(true,true,1,.2);binding.Pause("session_disabled",.3);binding.Tick(false,true,1,.4);
        check(binding.Dual.NeutralReads==0 && !binding.Complete && f.DualFactories==0,"Reversible pause before dual admission retains the first authorized window while resetting pair stability");
        binding.Tick(true,true,1,.5);binding.Tick(true,true,1,.6);check(f.DualFactories==0,"Dual binding cannot create its backend after only two post-pause reads");binding.Tick(true,true,1,.7);
        check(binding.Dual.Status=="active" && f.DualFactories==1 && f.SingleFactories==0 && f.SingleReads==0 && Hub.Adds==1,"Exactly three pair reads enter the dual backend exclusively through Injector's binding route");
        f.Pair.Left.X=.6;f.Pair.Right.Y=-.6;f.Pair.Right.Pressed=128;binding.Tick(true,true,1,.8);Hub.NormalUpdate();binding.Tick(true,true,1,.9);
        check(binding.Dual.Queues==1 && binding.Dual.AppliedSamples==1 && Hub.Pending.Count==0,"Selected dual route queues both hands and observes normal public engine processing without single-hand reads");
        int reads=f.DualReads;binding.Tick(false,true,1,1);Hub.NormalUpdate();binding.Tick(false,true,1,1.1);
        check(binding.Complete && binding.Dual.ReleaseObserved && binding.Dual.RemoveAttempts==1 && f.DualReads==reads && Hub.Devices.Count==1,"Disabled dual route drains and observes both-stick neutral release without any source read");
        binding.Tick(true,true,2,1.2);binding.Pause("later",1.3);binding.Cancel("lifecycle",1.4);
        check(f.DualFactories==1 && f.SingleFactories==0 && f.DualReads==reads && Hub.Adds==1,"Ended selected dual window cannot restart or fall through to a single-hand backend on retry");
        foreach(string finish in new[]{"processed","timeout","teardown"})
        {
            Hub.Reset();f=new Fixture();binding=f.Binding();
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            f.Pair.Left.X=.6;f.Pair.Right.Y=-.6;f.Pair.Right.Pressed=128;
            binding.Tick(true,true,1,.3);Hub.NormalUpdate();
            int polls=f.DualReads;
            binding.Pause("session_disabled",.4);
            check(binding.Releasing && !binding.Dual.ReleaseObserved && Hub.Pending.Count==1 && Hub.Removes==0,
                "Explicit disable retains the device for a processed release: "+finish);
            binding.Tick(true,true,2,.5);
            check(binding.Releasing && f.DualReads==polls && Hub.Removes==0,
                "Rapid enable cannot poll or falsely acknowledge held controls: "+finish);
            if(finish=="processed") Hub.NormalUpdate();
            if(finish=="teardown") binding.Cancel("component_disabled",.6);
            else binding.Tick(true,true,2,finish=="timeout"?2.5:.6);
            check(binding.Complete && binding.Dual.ReleaseObserved==(finish=="processed") &&
                f.DualReads==polls && Hub.Removes==1 && Hub.Devices.Count==1,
                "Disable distinguishes observed neutral from forced cleanup: "+finish);
        }
        check(GameplayInput.Select("none",true,true,false,false)==GameplayRoute.None,"Timed input remains independent");
        foreach(var profile in new[]{OuterGamepadCompatibilityProfile.RightConfirmName,OuterGamepadCompatibilityProfile.AnalogName,OuterGamepadCompatibilityProfile.DualTriggersName,OuterGamepadCompatibilityProfile.DualConfirmName,OuterGamepadCompatibilityProfile.DualName,
            PublicOwnedRewiredInput.FiveChannelProfile,PublicOwnedRewiredInput.DeclaredPairProfile,
            PublicOwnedRewiredInput.ConfirmPairProfile,PublicOwnedRewiredInput.ObservedConfirmPairProfile})
        {
            check(GameplayInput.Select(profile,true,false,false,false)==(PublicOwnedRewiredInput.IsPairProfile(profile)?GameplayRoute.Rewired:GameplayRoute.Gamepad),"Explicit paired session route "+profile);
            check(GameplayInput.Select(profile,false,false,false,false)==GameplayRoute.Refused &&
                GameplayInput.Select(profile,true,true,false,false)==GameplayRoute.Refused &&
                GameplayInput.Select(profile,true,false,true,false)==GameplayRoute.Refused &&
                GameplayInput.Select(profile,true,false,false,true)==GameplayRoute.Refused,"No ambiguous or standalone session input "+profile);
        }
        check(GameplayInput.Select("unsupported",true,false,false,false)==GameplayRoute.Refused,"Unknown gameplay profile refused");
        Hub.Reset();f=new Fixture();binding=f.Binding(sessionInput:true);
        for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
        f.Pair.Left.Y=.8;binding.Tick(true,true,1,301);Hub.NormalUpdate();
        check(binding.Dual.Status=="active" && binding.Dual.Queues==1,"Session gamepad accepts fresh input past 300 seconds");
        binding.Pause("session_disabled",302);Hub.NormalUpdate();binding.Tick(false,true,1,302.1);
        check(binding.DualFeedState=="stopped","Released gamepad has no pending replacement");
        binding.RequestDualResume();f.Pair.Left.Y=0;
        check(binding.DualFeedState=="waiting","Enable acknowledgment waits for the next binding tick");
        for(int i=0;i<3;i++) binding.Tick(true,true,2,303+i*.1);
        binding.Tick(true,true,2,650);
        check(binding.DualFeedState=="active","Admitted replacement reports active");
        check(binding.Dual.Resumed && binding.Dual.Status=="active" && Hub.Adds==2,"Recovered session gamepad retains lifetime");
        binding.Tick(true,false,2,651);Hub.NormalUpdate();binding.Tick(true,false,2,651.1);
        check(binding.Complete && binding.Dual.ReleaseObserved && binding.Dual.Reason=="focus_lost","Session gamepad releases on focus loss");
        foreach(string scenario in new[]{"stable","changed","focus","late_focus","generation","timed","timeout","cancel","off"})
        {
            var activity=new RenderActivity();
            using var lifetime=new CameraLifetime(activity);
            var original=new UnityEngine.Camera {enabled=true};
            var selected=lifetime.Select(original);
            lifetime.Submitted(selected,0);
            Hub.Reset();f=new Fixture();binding=f.Binding(sessionInput:scenario!="timed");
            binding.Dual.RepeatResume=scenario!="off";
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            f.Pair.Left.Y=.8;binding.Tick(true,true,1,.3);Hub.NormalUpdate();
            bool eligible=scenario!="timed" && scenario!="off";
            int recycled=original.GetInstanceID();
            UnityEngine.Object.Destroy(original);
            check(lifetime.TakeLoss() && !lifetime.Submitted(selected,.4),"Destroyed input camera rejects delayed acknowledgement "+scenario);
            check(!binding.PauseForScene(2,.4) && binding.PauseForScene(1,.4)==eligible &&
                  !binding.PauseForScene(1,.4),"Only live repeated session can pause once on camera loss "+scenario);
            if(!eligible) {binding.Cancel("test_end",.5);continue;}
            if(scenario=="cancel")binding.Cancel("component_disabled",.45);
            if(scenario!="timeout")Hub.NormalUpdate();
            binding.Tick(false,scenario!="focus",scenario=="generation"?2UL:1UL,2.6);
            check(Hub.Removes==1 && Hub.Adds==1,"Scene release drains the old device "+scenario);
            var replacement=new UnityEngine.Camera {enabled=true,InstanceIdOverride=recycled};
            long current=lifetime.Select(replacement);
            int beforeSettle=f.DualReads;
            for(int i=0;i<16;i++)
            {
                double now=2.75+i*.125;
                lifetime.Submitted(current,now);
                binding.Tick(activity.CameraReady(recycled,now),scenario!="late_focus" || i!=4,1,now);
            }
            check(f.DualReads==beforeSettle,"No source sampling until replacement camera settles "+scenario);
            lifetime.Submitted(current,4.75);
            binding.Tick(activity.CameraReady(recycled,4.75),true,1,4.75);
            check(Hub.Adds==1,"Unsettled camera and held movement cannot readmit "+scenario);
            f.Pair.Left.Y=0;
            if(scenario=="changed")f.Pair.Left.Identity="changed";
            for(int i=0;i<2;i++) binding.Tick(true,true,1,5+i*.1);
            check(Hub.Adds==1,"Two fresh neutral samples insufficient "+scenario);
            binding.Tick(true,true,1,5.2);
            check(scenario=="stable"?Hub.Adds==2 && binding.Dual.Queues==0 && binding.DualFeedState=="active":
                  Hub.Adds==1,"Camera recovery requires confirmed release, identity, focus and generation "+scenario);
            binding.Cancel("test_end",6);
        }
        foreach(bool tracking in new[]{false,true})
        foreach(string mode in new[]{"restart","draining","changed","lost_packet","timeout","unconfirmed","disabled","timed","cancelled","fault"})
        {
            Hub.Reset();f=new Fixture();binding=f.Binding(sessionInput:mode!="timed");
            binding.Dual.RepeatResume=mode!="disabled";
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            f.Pair.Left.Y=.8;binding.Tick(true,true,1,.3);Hub.NormalUpdate();
            var previous=binding.Dual;
            bool trackedRelease=tracking && mode!="timed" && mode!="disabled";
            if(tracking) previous.TrackingLost(1,.4);
            if(!trackedRelease) binding.Tick(!tracking,tracking,1,.4);
            if(mode=="draining")binding.Pause("session_disabled",.45);
            if(mode=="unconfirmed")Hub.RemoveAlwaysThrow=true;
            if(mode!="timeout")Hub.NormalUpdate();
            binding.Tick(!tracking,tracking,1,mode=="timeout"?2.5:.5);
            string reason=trackedRelease?"tracking_lost":tracking?"session_disabled":"focus_lost";
            check(previous.Complete && previous.Reason==reason &&
                (mode=="draining" || reason=="session_disabled" || previous.ResumeOnce(2.6)==null),
                "Interrupted input requires explicit restart "+reason+" "+mode);
            if(mode!="draining")
            {
                binding.RequestDualResume();
                binding.Tick(true,true,1,2.6);
                check(binding.Dual==previous && Hub.Adds==1,"Regaining focus or tracking alone cannot re-admit "+mode);
                if(mode=="cancelled")binding.Cancel("component_disabled",2.7);
                if(mode=="fault")binding.Pause("vr_failure",2.7);
                binding.Pause("session_disabled",2.8);
            }
            binding.RequestDualResume();
            binding.Tick(true,true,2,3);
            check(Hub.Adds==1 && previous.ReleaseAttempts>=1,"Held movement blocks focus recovery "+mode);
            f.Pair.Left.Y=0;
            if(mode=="changed") f.Pair.Right.Identity="changed";
            if(mode=="lost_packet") f.Pair.Left.Packet=1;
            binding.Tick(true,false,2,3.1);
            binding.Tick(true,true,2,3.2);binding.Tick(true,true,2,3.3);
            check(Hub.Adds==1,"Need three fresh focused samples "+mode);
            binding.Tick(true,true,2,3.4);
            if(mode=="restart" || mode=="draining")
                check(Hub.Adds==2 && binding.DualFeedState=="active" && binding.Dual.ResumeCount==1 && binding.Dual.Queues==0,
                    "Explicit restart restores a released session without replay "+mode);
            else check(Hub.Adds==1 && binding.DualFeedState!="active","Unsafe input recovery refused "+reason+" "+mode);
            binding.Cancel("test_end",3.5);
        }
        Hub.Reset();f=new Fixture();binding=f.Binding(sessionInput:true);
        binding.Dual.RepeatResume=true;
        for(int i=0;i<3;i++)binding.Tick(true,true,1,i*.1);
        for(int cycle=1;cycle<=3;cycle++)
        {
            var priorPad=binding.Dual;
            f.Pair.Left.Y=1;
            binding.Tick(true,true,(ulong)cycle,cycle);Hub.NormalUpdate();
            binding.Pause("session_disabled",cycle+.1);
            binding.RequestDualResume();
            check(binding.DualFeedState=="releasing","Pending resume must not hide gamepad release");
            Hub.NormalUpdate();binding.Tick(false,true,(ulong)cycle,cycle+.2);
            check(binding.DualFeedState=="waiting","Drained gamepad waits for re-admission");
            binding.Tick(true,true,(ulong)cycle+1,cycle+.3);
            check(priorPad.ReleaseObserved && priorPad.ResumeOnce(cycle+.31)==null && Hub.Removes==cycle &&
                Hub.Adds==cycle && binding.Dual.NeutralReads==0,"Each pause drains once and rejects a held replacement "+cycle);
            f.Pair.Left.Y=0;
            for(int i=4;i<=6;i++)binding.Tick(true,true,(ulong)cycle+1,cycle+i*.1);
            check(binding.Dual.ResumeCount==cycle && binding.Dual.Status=="active" && Hub.Adds==cycle+1,
                "Fresh gamepad session admission "+cycle);
        }
        binding.Cancel("test_end",4);
        check(Hub.Removes==4 && Hub.LayoutRemoves==4,"Every session gamepad and layout was removed");
        foreach(string scenario in new[]{"resume","rapid","timeout","changed","regressed","expired","cancel"})
        {
            Hub.Reset();f=new Fixture();binding=f.Binding();
            for(int i=0;i<3;i++) binding.Tick(true,true,1,i*.1);
            f.Pair.Left.Y=.8;binding.Tick(true,true,1,.3);Hub.NormalUpdate();
            binding.Pause("session_disabled",.4);
            if(scenario=="rapid") binding.RequestDualResume();
            if(scenario!="timeout") Hub.NormalUpdate();
            binding.Tick(false,true,1,scenario=="timeout"?2.5:.5);
            if(scenario!="rapid") binding.RequestDualResume();
            if(scenario=="cancel") binding.Cancel("component_disabled",.55);
            binding.Tick(true,true,2,scenario=="timeout"?2.6:.6);
            if(scenario=="cancel" || scenario=="timeout")
            {
                check(binding.Complete && !binding.Dual.Resumed && Hub.Adds==1,"No resume after "+scenario);
                continue;
            }
            check(binding.Dual.Resumed && binding.Dual.NeutralReads==0 && Hub.Adds==1,"Held stick blocks resume: "+scenario);
            f.Pair.Left.Y=0;
            if(scenario=="changed") f.Pair.Right.Identity="replacement";
            if(scenario=="regressed") f.Pair.Left.Packet=1;
            binding.Tick(true,true,2,.7);binding.Tick(true,true,2,.8);
            check(Hub.Adds==1,"Two neutral reads cannot resume: "+scenario);
            binding.Tick(true,true,2,scenario=="expired"?5.3:.9);
            if(scenario=="resume" || scenario=="rapid")
            {
                check(binding.Dual.Status=="active" && Hub.Adds==2 && binding.Dual.Queues==0,"Fresh neutral admission without replay: "+scenario);
                f.Pair.Right.X=.7;binding.Tick(true,true,2,1);Hub.NormalUpdate();
                check(binding.Dual.Queues==1,"New input reaches resumed pad");
                if(scenario=="resume")
                {
                    binding.Pause("session_disabled",1.1);Hub.NormalUpdate();binding.Tick(false,true,2,1.2);
                    binding.RequestDualResume();binding.Tick(true,true,3,1.3);
                    check(binding.Complete && Hub.Adds==2 && binding.DualFeedState=="stopped","Second resume refused");
                }
                else
                {
                    binding.Tick(true,true,2,5.3);Hub.NormalUpdate();binding.Tick(true,true,2,5.4);
                    check(binding.Complete && binding.Dual.Reason=="window_deadline","Resume retains first admission deadline");
                }
            }
            else check(binding.Complete && Hub.Adds==1,"Resume rejected: "+scenario);
        }
        foreach(string operation in new[]{"tick","pause","cancel"})
        {
            Hub.Reset();f=new Fixture();binding=f.Binding();binding.Tick(true,true,1,0);binding.Tick(true,true,1,.1);binding.Tick(true,true,1,.2);int prior=f.DualReads;
            var worker=new Thread(new ThreadStart(delegate {if(operation=="tick")binding.Tick(true,true,1,.3);if(operation=="pause")binding.Pause("foreign",.3);if(operation=="cancel")binding.Cancel("foreign",.3);}));worker.Start();worker.Join();
            check(binding.LastError=="owner_thread_required" && f.DualReads==prior && !binding.Complete && Hub.Removes==0,"Foreign-thread binding operation cannot read, pause or remove the owner-thread backend: "+operation);
            binding.Cancel("owner_teardown",.4);check(binding.Complete && Hub.Devices.Count==1,"Owner-thread teardown remains available after a rejected foreign-thread operation: "+operation);
        }
        Hub.Reset();f=new Fixture {ThrowPair=true};binding=f.Binding();binding.Tick(true,true,1,0);
        check(binding.LastPair.UnavailableReason=="reader_exception:System.InvalidOperationException" && binding.Dual.AddAttempts==0 && f.SingleReads==0,"Pair read exception is categorized without its message or falling through to the old reader");binding.Cancel("end",.1);
        Hub.Reset();f=new Fixture();binding=f.Binding();binding.Tick(true,true,1,0);binding.Cancel("component_disabled",.1);binding.Tick(true,true,1,.2);
        check(binding.Complete && f.DualFactories==0 && f.DualReads==1 && Hub.Registers==0,"Terminal lifecycle cancellation before admission prevents subsequent SDK reads or first device creation");
        Hub.Reset();f=new Fixture();binding=f.Binding();binding.Tick(true,true,1,0);binding.Tick(true,true,1,.1);binding.Tick(true,true,1,.2);f.Pair.Right.X=.6;binding.Tick(true,true,1,.3);Hub.NormalUpdate();
        binding.Pause("vr_failure",.4);int previousReads=f.DualReads;binding.Tick(false,true,1,.5);binding.Tick(true,true,2,.6);
        check(binding.Complete && binding.Dual.Reason=="vr_failure" && f.DualFactories==1 && f.SingleFactories==0 && f.DualReads==previousReads && Hub.Devices.Count==1,"VR failure pause after admission releases/removes exclusively through the selected dual policy and cannot start another window");
        int sdkGets=0;binding=GamepadDiagnosticBinding.Create(false,false,true,true,"none",0,0,"invalid",0,delegate {++sdkGets;return null;});binding.Tick(true,true,1,0);
        check(sdkGets==0 && binding.Single==null && binding.Dual==null,"Production factory's default-off route never gets the SDK or creates either public backend");
        Hub.Reset();
    }
}
