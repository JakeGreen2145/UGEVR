using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using PulseResult=Ugevr.OpenVrPulseOutput.Result;
using Ugevr;
using Valve.VR;
using Hub=UnityEngine.InputSystem.InputSystem;
using Pad=UnityEngine.InputSystem.Gamepad;

static partial class DualGamepadChecks
{
    sealed class Runtime
    {
        public string Fault="";
        public uint StateCalls,LeftSerialCalls,RightSerialCalls;
        public bool[] Polled=new bool[3];
        public bool PropertyBeforeJoint;
        public bool NeutralSticks;
        public ulong RightPressed,RightTouched,Supported=1UL<<33;
        public float Pressure=.43f;
        public IVRSystem Table()
        {
            var t=new IVRSystem();
            t.GetTrackedDeviceIndexForControllerRole = role =>
            {
                if (Fault == "duplicate_index") return 1u;
                if (role == ETrackedControllerRole.RightHand) return Fault == "hmd_as_right" ? 0u : 2u;
                return Fault == "left_index_during_right" && StateCalls == 2 ? 3u : 1u;
            };
            t.GetTrackedDeviceClass=delegate(uint index) {return Fault=="left_class_during_right" && StateCalls==2 && index==1?ETrackedDeviceClass.GenericTracker:ETrackedDeviceClass.Controller;};
            t.GetControllerRoleForTrackedDeviceIndex=delegate(uint index) {return Fault=="wrong_role" && index==2?ETrackedControllerRole.LeftHand:index==1?ETrackedControllerRole.LeftHand:ETrackedControllerRole.RightHand;};
            t.GetControllerStateWithPose=delegate(ETrackingUniverseOrigin origin,uint index,ref VRControllerState_t state,uint size,ref TrackedDevicePose_t pose)
            {
                if(origin!=ETrackingUniverseOrigin.TrackingUniverseStanding || size!=(uint)Marshal.SizeOf(typeof(VRControllerState_t))) throw new Exception("Wrong ABI.");
                ++StateCalls;Polled[index]=true;state=new VRControllerState_t {unPacketNum=17,rAxis1=new VRControllerAxis_t {x=Pressure},rAxis0=new VRControllerAxis_t {x=index==1?.3f:-.4f,y=index==1?.5f:.6f}};
                if(NeutralSticks) state.rAxis0=default(VRControllerAxis_t);
                if(index==2) {state.ulButtonPressed=RightPressed;state.ulButtonTouched=RightTouched;}
                if(Fault=="bad_axis" && index==2) state.rAxis0.x=float.NaN;
                pose=new TrackedDevicePose_t {bDeviceIsConnected=!(Fault=="disconnected" && index==2),bPoseIsValid=!(Fault=="pose_invalid" && index==1),mDeviceToAbsoluteTracking=new HmdMatrix34_t {m0=1,m5=1,m10=1}};
                if(Fault=="nonfinite_pose" && index==2) pose.mDeviceToAbsoluteTracking.m11=float.PositiveInfinity;
                return !(Fault=="state_false" && index==2);
            };
            t.GetInt32TrackedDeviceProperty=delegate(uint index,ETrackedDeviceProperty property,ref ETrackedPropertyError error)
            {
                if(!Polled[index]) PropertyBeforeJoint=true;
                error=Fault=="metadata_unknown" && index==2?ETrackedPropertyError.TrackedProp_UnknownProperty:ETrackedPropertyError.TrackedProp_Success;
                if(property==ETrackedDeviceProperty.Prop_Axis1Type_Int32)return (index==2?Fault!="wrong_trigger":Fault!="missing_left_trigger")?3:0;
                return (Fault=="metadata_trigger" && index==1) || (Fault=="left_metadata_during_right" && index==1 && StateCalls==2)?3:2;
            };
            t.GetStringTrackedDeviceProperty=delegate(uint index,ETrackedDeviceProperty property,StringBuilder value,uint size,ref ETrackedPropertyError error)
            {
                if(!Polled[index]) PropertyBeforeJoint=true;if(size!=257 || property!=ETrackedDeviceProperty.Prop_SerialNumber_String) throw new Exception("Wrong identity property/bound.");
                if(index==1) ++LeftSerialCalls;else ++RightSerialCalls;error=ETrackedPropertyError.TrackedProp_Success;
                value.Append(Fault=="duplicate_serial"?"same":Fault=="left_serial_during_right" && index==1 && StateCalls==2?"replacement":index==1?"left-fixture":"right-fixture");
                return Fault=="oversized_serial" && index==2?258u:14u;
            };
            t.GetUint64TrackedDeviceProperty=delegate(uint index,ETrackedDeviceProperty property,ref ETrackedPropertyError error)
            {
                if(index!=2 || property!=ETrackedDeviceProperty.Prop_SupportedButtons_Uint64 || !Polled[index])
                    throw new Exception("Wrong trigger capability context.");
                error=Fault=="trigger_mask_missing"?ETrackedPropertyError.TrackedProp_UnknownProperty:ETrackedPropertyError.TrackedProp_Success;
                if(Fault=="trigger_context_changed") Fault="left_class_during_right";
                return Supported;
            };
            if(Fault=="missing_state") t.GetControllerStateWithPose=null;
            return t;
        }
    }
    static LegacyPairSample Read(Runtime runtime,bool confirm=false,bool cancel=false,string profile=null)
    {
        var table=runtime.Table();var pointer=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IVRSystem)));
        try {Marshal.StructureToPtr(table,pointer,false);var system=new CVRSystem(pointer);var result=profile==null?OpenVrLegacyPairReader.ReadSafely(system,confirm,cancel):OuterGamepadCompatibilityProfile.ReadDualSafely(system,profile);GC.KeepAlive(table);return result;}
        finally {Marshal.FreeHGlobal(pointer);}
    }
    static PublicOwnedGamepad Backend(bool dual=true) {return new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,dual);}
    static LegacyPairSample Pair()
    {return new LegacyPairSample {Available=true,Left=new LegacyHandSample {Available=true,Index=1,Role=ETrackedControllerRole.LeftHand,Identity="left",Axis0Type=2,Packet=17},Right=new LegacyHandSample {Available=true,Index=2,Role=ETrackedControllerRole.RightHand,Identity="right",Axis0Type=2,Packet=17}};}
    static OpenVrDualGamepadDiagnostic Policy(double deadzone=.2) {return new OpenVrDualGamepadDiagnostic(()=>Backend(),5,deadzone,"refuse");}
    static void Admit(OpenVrDualGamepadDiagnostic d,LegacyPairSample p) {d.Tick(true,true,1,p,0);d.Tick(true,true,1,p,.1);d.Tick(true,true,1,p,.2);}
    static void TriggerInteractChecks(Action<bool,string> check)
    {
        const string original=OuterGamepadCompatibilityProfile.DualName;
        const string fallback=OuterGamepadCompatibilityProfile.TriggerInteractName;
        const ulong click=1UL<<(int)EVRButtonId.k_EButton_Axis1;
        const ulong a=1UL<<(int)EVRButtonId.k_EButton_A;
        check(GameplayInput.Select(fallback,true,false,false,false)==GameplayRoute.Refused &&
            !OuterGamepadCompatibilityProfile.Supports(fallback) && OuterGamepadCompatibilityProfile.SupportsDual(fallback),
            "Explicit trigger fallback selects the bounded pair route only");
        foreach(var missing in new[]{new Runtime {Fault="wrong_trigger"},new Runtime {Supported=a},
            new Runtime {Fault="trigger_mask_missing"},new Runtime {Fault="trigger_context_changed"},new Runtime {Fault="pose_invalid"}})
            check(!Read(missing,profile:fallback).Available,"Fallback refuses missing click, declaration or pair pose/context");
        foreach(string profile in new[]{original,fallback})
        {
            Hub.Reset();
            var runtime=new Runtime {NeutralSticks=true,Pressure=0};
            Func<GamepadDiagnosticBinding> create=()=>new GamepadDiagnosticBinding(true,true,false,false,profile,5,.2,"refuse",3,
                null,()=>Backend(),null,()=>Read(runtime,profile:profile));
            var binding=create();
            binding.Tick(true,true,1,0);
            binding.Tick(true,true,1,.1);
            runtime.RightPressed=profile==fallback?click:a;
            binding.Tick(true,true,1,.2);
            check(Hub.Adds==0 && binding.Dual.NeutralReads==0,"Held interact source resets admission for "+profile);
            runtime.RightPressed=0;
            binding.Tick(true,true,1,.3);
            binding.Tick(true,true,1,.4);
            binding.Tick(true,true,1,.5);
            var owned=Pad.current;
            runtime.Pressure=.4f;
            runtime.RightTouched=click;
            binding.Tick(true,true,1,.6);
            runtime.Pressure=1;
            runtime.RightPressed=profile==fallback?a:click;
            binding.Tick(true,true,1,.7);
            check(binding.Dual.Queues==0,"Pressure, touch and the other profile's press deliver nothing for "+profile);
            runtime.NeutralSticks=false;
            runtime.RightPressed=profile==fallback?click:a;
            binding.Tick(true,true,1,.8);
            Hub.NormalUpdate();
            check(owned!=null && owned.buttonWest.isPressed && !owned.buttonSouth.isPressed &&
                !owned.buttonEast.isPressed && owned.rightTrigger.Value==0 && owned.leftStick.Value.x>0 &&
                owned.rightStick.Value.y>0 && binding.Dual.Queues==1,
                "Declared interact press and both sticks reach one coherent owned state for "+profile);
            runtime.Fault="disconnected";
            binding.Tick(true,true,1,.9);
            Hub.NormalUpdate();
            binding.Tick(true,true,1,1);
            runtime.Fault="";
            binding.Tick(true,true,2,1.1);
            check(binding.Complete && binding.Dual.ReleaseObserved && !owned.added && Hub.Removes==1 &&
                binding.Dual.Queues==1,"Loss drains once and a reconnect cannot replay for "+profile);
            var fresh=create();
            fresh.Tick(true,true,2,1.2);
            check(Hub.Adds==1 && fresh.Dual.NeutralReads==0,"Fresh fallback requires neutral after reconnect for "+profile);
        }
    }
    static void PulseChecks(Action<bool,string> check)
    {
        var runtime = new Runtime();
        var table = runtime.Table();
        string trace = "";
        bool input = true;
        long now = 0;
        table.IsInputAvailable = () => input;
        table.TriggerHapticPulse = (index, axis, width) => trace += $"{index}/{axis}/{width} ";
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IVRSystem)));
        try
        {
            Marshal.StructureToPtr(table, pointer, false);
            var system = new CVRSystem(pointer);
            var poses = new[] {
                NativeInputFixtures.MakeOpenVrPose(0, 1.6f, 0),
                NativeInputFixtures.MakeOpenVrPose(-1, 1, 0),
                NativeInputFixtures.MakeOpenVrPose(1, 1, 0)
            };
            var adapter = new OpenVrSixDofPoseAdapter();
            var source = new OpenVrNativeInputControllerSource(system, poses, adapter);
            var native = new NativeInputControllerPair { AbiVersion = 99 };
            bool Sample(string fault, ulong time)
            {
                runtime.Fault = fault;
                runtime.StateCalls = 0;
                bool received = source.Sample(time, ref native);
                check(adapter.TrySampleRawSnapshot(out var sample) && sample.Hmd.IsTracked && sample.TimestampNs == time &&
                    sample.LeftHand.IsTracked == (native.Left.Connected != 0) &&
                    sample.RightHand.IsTracked == (native.Right.Connected != 0),
                    "Button and pose validity must agree for " + fault);
                return received;
            }
            check(Sample("", 1) && native.Left.Connected == 1 && native.Right.Trigger == runtime.Pressure,
                "Native input uses the joint poll for both hands");
            foreach (var fault in new[] { "hmd_as_right", "wrong_role", "nonfinite_pose", "bad_axis", "disconnected" })
                check(Sample(fault, 2) && native.Left.Connected == 1 && native.Right.Connected == 0 && native.Right.Trigger == 0,
                    "Native input clears only the invalid hand on " + fault);
            check(Sample("left_index_during_right", 3) && native.Left.Connected == 0 && native.Right.Connected == 1,
                "A role change during the other poll cannot replay the old controller");
            check(!Sample("duplicate_index", 4) && runtime.StateCalls == 0 && native.Left.Connected == 0 &&
                native.Right.Connected == 0 && native.TimestampNs == 3 && native.AbiVersion == 99,
                "Aliased controllers release both hands and preserve sample time and ABI");
            runtime.Fault = "";
            var transport = new NativeInputFixtures.RecordingTransport();
            var routing = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
            using (var host = NativeInputRuntimeHost.TryStart(SessionRoute.OpenVr, routing, source, transport, null, null,
                       poses: new NativeInputSixDofPoseProvider(true, adapter)))
            {
                check(source.ResolveRoles() && !source.ResolveRoles() && host.Tick(.01f, true, 0) &&
                    host.LastSixDofSnapshot.TimestampNs == transport.LastPair.TimestampNs &&
                    host.LastSixDofSnapshot.LeftHand.Position.X == -1 && host.LastSixDofSnapshot.RightHand.Position.X == 1,
                    "The first host tick after remapping uses this frame's controller and pose sample");
                runtime.Fault = "left_index_during_right";
                runtime.StateCalls = 0;
                check(host.Tick(.01f, true, 0) && !host.LastSixDofSnapshot.LeftHand.IsTracked &&
                    host.LastSixDofSnapshot.RightHand.IsTracked && transport.LastPair.Left.Connected == 0,
                    "Role loss cannot leave stale aim on a released hand");
            }
            runtime.Fault = "";
            var pair = OpenVrLegacyPairReader.ReadSafely(system);
            var output = new OpenVrPulseOutput(system, () => now);
            const ETrackedControllerRole left = ETrackedControllerRole.LeftHand, right = ETrackedControllerRole.RightHand;
            PulseResult Send(ETrackedControllerRole hand, int width) => output.Pulse(pair, hand, width, () => true);
            check(Send(left, 1) == PulseResult.Requested && Send(right, 3999) == PulseResult.Requested &&
                trace == "1/0/1 2/0/3999 ", "OpenVR pulse selects exact hand, axis and width");
            now = OpenVrPulseOutput.Interval - 1;
            check(Send(left, 20) == PulseResult.CoolingDown, "5 ms per-controller cooldown");
            ++now;
            check(Send(left, 20) == PulseResult.Requested, "cooldown boundary");
            now *= 2;
            check(Send(right, 0) == PulseResult.InvalidPulse && Send(left, 4000) == PulseResult.InvalidPulse &&
                Send(ETrackedControllerRole.Invalid, 50) == PulseResult.InvalidPulse, "invalid pulses refused");
            input = false;
            check(Send(right, 11) == PulseResult.InputUnavailable, "runtime input unavailable");
            input = true;
            int reads = 0;
            check(output.Pulse(pair, right, 11, () => ++reads == 1) == PulseResult.Inactive,
                "owner lost during runtime read");
            runtime.Fault = "disconnected";
            check(Send(left, 11) == PulseResult.PairChanged, "opposite hand disconnected");
            runtime.Fault = "";
            pair.Left.Identity = "replaced";
            check(Send(right, 11) == PulseResult.PairChanged && trace == "1/0/1 2/0/3999 1/0/20 ",
                "wrong serial and all refused commands leave output unchanged");
            trace = "";
            FeedbackChecks(check, system, output, ref now, ref trace);
        }
        finally { GC.KeepAlive(table); Marshal.FreeHGlobal(pointer); }
    }

    static void FeedbackChecks(Action<bool,string> check, CVRSystem system, OpenVrPulseOutput output,
        ref long now, ref string trace)
    {
        Hub.Reset();
        var owner = Backend();
        owner.Add(true);
        try
        {
            var pad = Pad.current;
            var context = new GamepadFeedbackContext {
                Enabled = true, Focused = true, DeviceId = owner.FeedbackDeviceId, Session = 1, Source = 1
            };
            ulong admittedSource = context.Source;
            var route = new OpenVrLegacyFeedback(output, OpenVrLegacyPairReader.ReadSafely(system),
                () => context.Source == admittedSource && owner.FeedbackDeviceId == context.DeviceId);
            using var observer = owner.ObserveFeedback(context, route);
            Hub.Send(pad, .5f, 1);
            const string expected = "1/0/2000 2/0/3999 ";
            check(trace == expected && observer.OutputStatus == "pulse_requested",
                "Owned RMBL low and high motors reach distinct OpenVR hands with exact widths");
            check(route.Stop(FeedbackHand.Left) && !route.Pulse(FeedbackHand.Left, 1, 80, 100)
                && route.Left == PulseResult.CoolingDown && route.Right == PulseResult.Requested,
                "stop does not reset cooldown or the other hand");
            now += OpenVrPulseOutput.Interval;
            check(!route.Pulse(FeedbackHand.Right, 1, 80, 100) && !route.Pulse(FeedbackHand.Left, 1, 80, 50)
                && !route.Pulse(FeedbackHand.Left, float.NaN, 80, 100) && route.Left == PulseResult.InvalidPulse,
                "unsupported legacy conversions refused");
            // The source changes before the next observer tick. Both writes must be gated.
            ++context.Source;
            Hub.Send(pad, 1, .25f);
            check(observer.OutputStatus == "unavailable" && route.Left == PulseResult.Inactive
                && route.Right == PulseResult.Inactive && trace == expected, "Stale source cannot pulse either hand");
            observer.Tick(context);
            context.Source = admittedSource;
            observer.Tick(context);
            now += OpenVrPulseOutput.Interval;
            Hub.Send(pad, 1, 1);
            check(!observer.Active && observer.Accepted == 2 && trace == expected,
                "Restoring context without a fresh selection cannot resume dispatch");
        }
        finally { owner.Remove(); }
    }

    sealed class ConstantSerialDescription
    {
        public string serial => "spoofed-identity";
    }

    sealed class NullableDescriptionDevice
    {
        public ConstantSerialDescription description { get; set; }
    }

    static void NullDescriptionSerialCheck(Action<bool,string> check)
    {
        var descProp = typeof(NullableDescriptionDevice).GetProperty("description");
        var serialProp = typeof(ConstantSerialDescription).GetProperty("serial");
        var readSerial = PublicOwnedGamepad.BindDescriptionSerial(descProp, serialProp);
        var validDevice = new NullableDescriptionDevice { description = new ConstantSerialDescription() };
        check(readSerial(validDevice) == "spoofed-identity",
            "BindDescriptionSerial reads serial from non-null reference-type description");
        var nullDevice = new NullableDescriptionDevice { description = null };
        bool threwNullRef = false;
        try { _ = readSerial(nullDevice); }
        catch (NullReferenceException) { threwNullRef = true; }
        check(threwNullRef,
            "BindDescriptionSerial enforces null-receiver check via callvirt when reference-type description is null");
    }

    public static void Run(Action<bool,string> check)
    {
        PanelCaptureChecks(check);
        NullDescriptionSerialCheck(check);
        TriggerInteractChecks(check);
        PulseChecks(check);
        ShortcutGameplayTrace(check);
        RightTriggerShortcutTrace(check);
        Hub.Reset();
        OpenVrDualGamepadDiagnostic SessionPad() => new OpenVrDualGamepadDiagnostic(()=>Backend(),5,.2,"prefer-owned",true,true);
        var retry=SessionPad();Hub.ThrowBeforeAdd=true;
        Admit(retry,Pair());
        check(!retry.Complete && retry.Status=="waiting_neutral" && Hub.LayoutRemoves==1 &&
            Hub.LayoutObservers==0 && Hub.Adds==1,"Clean pre-device failure permits fresh admission");
        Hub.ThrowBeforeAdd=false;
        for(int i=3;i<=8;i++)retry.Tick(true,true,1,Pair(),i*.1);
        check(Hub.Adds==1,"Retry requires a pause and three new neutral samples");
        retry.Tick(true,true,1,Pair(),.9);
        check(retry.Status=="active" && Hub.Adds==2 && retry.CleanupStatus.Contains("firstAddCleanup="),
            "Single retry creates a new pad and preserves first failure");
        retry.Cancel("test_end",1);
        check(Hub.LayoutRemoves==2 && Hub.Removes==1 && Hub.LayoutObservers==0,"Retried pad removed exactly once");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=SessionPad();Admit(retry,Pair());
        for(int i=7;i<=20;i++)retry.Tick(true,true,1,Pair(),i*.1);
        check(retry.Complete && Hub.Adds==2 && Hub.LayoutRemoves==2,"Repeated failure ends after one retry");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=SessionPad();Admit(retry,Pair());
        retry.Tick(true,false,1,Pair(),.4);
        check(retry.Complete && Hub.Adds==1,"Focus loss cancels pending retry");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=SessionPad();Admit(retry,Pair());
        retry.Tick(true,true,2,Pair(),.4);
        check(retry.Complete && Hub.Adds==1,"Runtime generation change cancels pending retry");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=SessionPad();Admit(retry,Pair());
        var otherHands=Pair();otherHands.Right.Identity="replacement";
        retry.Tick(true,true,1,otherHands,.4);
        check(retry.Complete && Hub.Adds==1,"Changed hand identity prevents retry");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=SessionPad();Admit(retry,Pair());
        var newPhysical=new Pad {added=true,enabled=true,layout="physical"};
        Hub.Devices.Add(newPhysical);newPhysical.MakeCurrent();Hub.ThrowBeforeAdd=false;
        for(int i=7;i<=10;i++) retry.Tick(true,true,1,Pair(),i*.1);
        check(retry.Complete && Hub.Adds==1 && Pad.current==newPhysical && Hub.Removes==0,
            "Retry never replaces a newly current device even when initial policy preferred owned");
        Hub.Reset();Hub.AddThenThrow=true;retry=SessionPad();Admit(retry,Pair());
        check(retry.Complete && Hub.Adds==1 && Hub.Removes==1,"An observed device never permits automatic retry");
        Hub.Reset();Hub.ThrowBeforeAdd=true;retry=Policy();Admit(retry,Pair());
        check(retry.Complete && Hub.Adds==1,"Timed diagnostics keep single-attempt behavior");
        Hub.Reset();
        int gestures=0, selected=-1, delta=0;
        var chord=new OpenVrDualGamepadDiagnostic(()=>Backend(),5,.2,"refuse",true,true);
        int centers=0;
        chord.Shortcuts=new CameraShortcuts((slot,dx,dy)=>{++gestures;selected=slot;delta=dy;},()=>++centers);
        var shortcutPair=Pair();Admit(chord,shortcutPair);
        shortcutPair.Right.Pressed=2|128|(1UL<<33);shortcutPair.Right.X=1;
        chord.Tick(true,true,1,shortcutPair,.3);chord.Tick(true,true,1,shortcutPair,.4);
        check(gestures==1 && selected==2 && chord.Queues==0,"Held camera chord consumes stick, A and trigger once");
        shortcutPair.Right.Pressed=0;chord.Tick(true,true,1,shortcutPair,.5);
        check(chord.Queues==0,"Modifier-first release does not leak held look");
        shortcutPair=Pair();chord.Tick(true,true,1,shortcutPair,.6);
        shortcutPair.Left.Y=1;shortcutPair.Right.Pressed=2;chord.Tick(true,true,1,shortcutPair,.7);
        check(gestures==2 && delta==10 && chord.Queues==0,"Rearmed adjustment consumes movement");
        shortcutPair=Pair();chord.Tick(true,true,1,shortcutPair,.8);
        shortcutPair.Left.Y=1;chord.Tick(true,true,1,shortcutPair,.9);
        check(chord.Queues==1,"Normal movement resumes after neutral");
        Hub.NormalUpdate();shortcutPair.Right.Pressed=2;chord.Tick(true,true,1,shortcutPair,1);
        check(chord.Queues==2 && Hub.Pending[0].Item2.leftStick.y==0,"New chord clears existing movement");
        Hub.NormalUpdate();
        shortcutPair=Pair();chord.Tick(true,true,1,shortcutPair,1.1);
        shortcutPair.Right.Pressed=2|128;
        for(int i=12;i<=18;i++)chord.Tick(true,true,1,shortcutPair,i*.1);
        check(centers==0 && chord.Queues==2,"Short hold suppresses interact without recentering");
        for(int i=23;i<=29;i++)chord.Tick(true,true,1,shortcutPair,i*.1);
        check(centers==0,"Sample gap restarts recenter hold");
        for(int i=30;i<=43;i++)chord.Tick(true,true,1,shortcutPair,i*.1);
        shortcutPair.Right.Pressed=128;chord.Tick(true,true,1,shortcutPair,4.4);
        check(centers==1 && chord.Queues==2,"Long hold recenters once and consumes A through modifier release");
        chord.Cancel("test_end",4.5);
        check(Read(new Runtime(),true).Available && !Read(new Runtime {Fault="wrong_trigger"},true).Available &&
            Read(new Runtime {Fault="wrong_trigger"}).Available,"Only trigger confirm requires declared right axis1 trigger metadata");
        Hub.Reset();
        check(Read(new Runtime(),true,true).Available && !Read(new Runtime {Fault="missing_left_trigger"},true,true).Available &&
            !Read(new Runtime {Fault="wrong_trigger"},true,true).Available && Read(new Runtime {Fault="missing_left_trigger"},true).Available,
            "Only paired triggers require both trigger declarations");
        check(Math.Abs(Read(new Runtime(),true,true).Right.Trigger-.43)<.001,"Read right trigger pressure from axis1");
        var rightMenu=new OpenVrDualGamepadDiagnostic(()=>new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,
            OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true,true,true,true,true),5,.2,"refuse",true,true,true,true,true);
        int slots=0;
        rightMenu.Shortcuts=new CameraShortcuts((slot,dx,dy)=>++slots,()=>++slots);
        var modified=Pair();modified.Right.Pressed=2;
        Admit(rightMenu,modified);
        check(Hub.Adds==0,"Held menu blocks right confirm admission");
        for(int i=3;i<6;i++)rightMenu.Tick(true,true,1,Pair(),i*.1);
        double stamp=.6;
        void Feed(ulong pressed,double pull,double x=0,ulong left=0)
        {
            var sample=Pair();sample.Right.Pressed=pressed;sample.Right.Trigger=pull;
            sample.Right.X=x;sample.Left.Pressed=left;
            rightMenu.Tick(true,true,1,sample,stamp);stamp+=.05;Hub.NormalUpdate();
        }
        const ulong menuPull=2UL|(1UL<<33);
        Feed(2,0);Feed(menuPull,.45);
        check(!Pad.current.buttonSouth.isPressed && Pad.current.rightTrigger.Value==0,"Modified partial pull is reserved");
        Feed(menuPull,.85);Feed(menuPull,.7);
        check(Pad.current.buttonSouth.isPressed && Pad.current.rightTrigger.Value==0,"Right confirm has pressure hysteresis");
        Feed(menuPull,.5);Feed(menuPull,1);Feed(menuPull,1,1);
        check(!Pad.current.buttonSouth.isPressed && slots==0,"Release requires neutral before another action");
        Feed(0,0);Feed(menuPull,1);
        check(Pad.current.buttonSouth.isPressed,"Simultaneous menu and trigger confirms");
        Feed(1UL<<33,1);Feed(0,.4);
        check(!Pad.current.buttonSouth.isPressed && Pad.current.rightTrigger.Value==0,"Menu-first release cannot leak pressure");
        Feed(0,0);Feed(0,.8);
        check(Math.Abs(Pad.current.rightTrigger.Value-.8)<.001,"Ordinary trigger stays analog");
        Feed(menuPull,1);
        check(!Pad.current.buttonSouth.isPressed,"An existing pull cannot become confirm");
        Feed(0,0);Feed(2,0,1);Feed(menuPull,1);
        check(slots==1 && !Pad.current.buttonSouth.isPressed,"Slot selection cannot become confirm");
        Feed(0,0);Feed(0,0,0,128);
        check(!Pad.current.buttonSouth.isPressed,"Alternate profile does not require or use left A");
        const ulong leftClick=1UL<<33;
        void Hold(int samples) {for(int i=0;i<samples;i++)Feed(2,0,0,leftClick);}
        Feed(0,0);Feed(2,0);Hold(15);
        check(!Pad.current.startButton.isPressed && !Pad.current.buttonEast.isPressed,"Short modified cancel stays suppressed");
        Hold(8);int pauseQueues=rightMenu.Queues;Hold(6);
        check(Pad.current.startButton.isPressed && !Pad.current.buttonSouth.isPressed && !Pad.current.buttonEast.isPressed &&
            rightMenu.Queues==pauseQueues,"Long modified left click holds Start once");
        Feed(0,0,0,leftClick);Feed(2,0,1);Hold(22);
        check(!Pad.current.startButton.isPressed && !Pad.current.buttonEast.isPressed && slots==1,"Pause release suppresses cancel, camera and repeat until neutral");
        Feed(0,0);Hold(12);stamp+=.3;Hold(24);
        check(!Pad.current.startButton.isPressed,"A sample gap cancels the hold until neutral");
        Feed(0,0);Feed(0,0,0,leftClick);Hold(25);
        check(!Pad.current.startButton.isPressed,"Back cannot become Pause midway");
        Feed(0,0);Feed(menuPull,1);rightMenu.Pause("session_disabled",stamp);Hub.NormalUpdate();
        rightMenu.Tick(false,true,1,Pair(),stamp+.1);
        check(rightMenu.ReleaseObserved,"Disabling while confirming releases South");
        rightMenu=rightMenu.ResumeOnce(stamp+.2);
        for(int i=3;i<=5;i++)rightMenu.Tick(true,true,2,Pair(),stamp+i*.1);
        modified.Right.Trigger=1;rightMenu.Tick(true,true,2,modified,stamp+.6);Hub.NormalUpdate();
        check(Pad.current.buttonSouth.isPressed,"Fresh admission preserves right confirm mapping");
        rightMenu.Tick(true,true,2,Pair(),stamp+.7);Hub.NormalUpdate();
        modified.Right.Trigger=0;modified.Left.Pressed=leftClick;
        for(int i=8;i<=20;i++) {rightMenu.Tick(true,true,2,modified,stamp+i*.1);Hub.NormalUpdate();}
        check(Pad.current.startButton.isPressed,"Pause survives neutral re-admission");
        rightMenu.Pause("session_disabled",stamp+2.1);
        rightMenu.Tick(false,true,2,Pair(),stamp+2.15);
        check(!rightMenu.ReleaseObserved && Pad.current.startButton.isPressed,"Start readback blocks early removal");
        Hub.NormalUpdate();rightMenu.Tick(false,true,2,Pair(),stamp+2.2);
        check(rightMenu.ReleaseObserved && Hub.Removes==2,"Disable releases Start before removing the pad");
        Hub.Reset();
        var analog=new OpenVrDualGamepadDiagnostic(()=>new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,
            OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true,true,true,true),5,.2,"refuse",true,true,true,true);
        var pressure=Pair();
        pressure.Right.Trigger=.35f;
        Admit(analog,pressure);
        check(Hub.Adds==0,"Partial pull blocks admission");
        for(int i=3;i<6;i++)analog.Tick(true,true,1,Pair(),i*.1);
        analog.Tick(true,true,1,pressure,.6);Hub.NormalUpdate();
        check(Math.Abs(Pad.current.rightTrigger.Value-.35)<.001 && !Pad.current.buttonSouth.isPressed,"Partial pressure without confirm");
        pressure.Right.Trigger=1;pressure.Right.Pressed=1UL<<33;
        analog.Tick(true,true,1,pressure,.7);Hub.NormalUpdate();
        check(Pad.current.rightTrigger.Value==1 && !Pad.current.buttonSouth.isPressed,"Full pull does not confirm");
        pressure=Pair();pressure.Left.Pressed=128;
        analog.Tick(true,true,1,pressure,.8);Hub.NormalUpdate();
        check(Pad.current.buttonSouth.isPressed && Pad.current.rightTrigger.Value==0,"Left A confirms independently");
        pressure=Pair();pressure.Right.Trigger=.4f;
        analog.Tick(true,true,1,pressure,.9);Hub.NormalUpdate();
        analog.Pause("session_disabled",1);
        analog.Tick(false,true,1,pressure,1.01);
        check(!analog.ReleaseObserved && Hub.Removes==0,"Await pressure release readback");
        Hub.NormalUpdate();analog.Tick(false,true,1,pressure,1.1);
        check(analog.ReleaseObserved && Hub.Removes==1,"Remove after pressure released");
        analog=analog.ResumeOnce(1.2);
        for(int i=13;i<16;i++)analog.Tick(true,true,2,Pair(),i*.1);
        analog.Tick(true,true,2,pressure,1.6);Hub.NormalUpdate();
        check(Math.Abs(Pad.current.rightTrigger.Value-.4)<.001,"Resume preserves analog mapping");
        pressure.Right.Trigger=float.NaN;
        analog.Tick(true,true,2,pressure,1.7);
        check(analog.Reason.StartsWith("pair_unavailable"),"Nonfinite trigger stops sampling");
        Hub.Reset();
        var paired=new OpenVrDualGamepadDiagnostic(()=>new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,
            OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true,true,true),5,.2,"refuse",true,true,true);
        var triggers=Pair();
        triggers.Left.Pressed=1UL<<33;
        Admit(paired,triggers);
        check(Hub.Adds==0,"Held cancel prevents device admission");
        for(int i=3;i<6;i++)paired.Tick(true,true,1,Pair(),i*.1);
        paired.Tick(true,true,1,triggers,.6);Hub.NormalUpdate();
        check(Pad.current.buttonEast.isPressed && !Pad.current.buttonSouth.isPressed && !Pad.current.buttonWest.isPressed,
            "Left trigger alone sends cancel");
        paired.Pause("session_disabled",.7);
        paired.Tick(false,true,1,triggers,.71);
        check(!paired.ReleaseObserved && Hub.Removes==0,"East must release before removal");
        Hub.NormalUpdate();paired.Tick(false,true,1,triggers,.8);
        check(paired.ReleaseObserved && Hub.Removes==1,"Neutral cancel release removes device");
        paired=paired.ResumeOnce(.9);
        for(int i=10;i<13;i++)paired.Tick(true,true,2,Pair(),i*.1);
        paired.Tick(true,true,2,triggers,1.3);Hub.NormalUpdate();
        check(Pad.current.buttonEast.isPressed,"Resume preserves cancel mapping");
        triggers.Left.Pressed=0;triggers.Right.Pressed=1UL<<33;
        paired.Tick(true,true,2,triggers,1.4);Hub.NormalUpdate();
        check(!Pad.current.buttonEast.isPressed && Pad.current.buttonSouth.isPressed,"Confirm releases cancel");
        paired.Cancel("test_end",1.5);Hub.Reset();
        var confirm=new OpenVrDualGamepadDiagnostic(()=>new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,
            OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true,false,true),5,.2,"refuse",true);
        var hands=Pair();
        hands.Right.Pressed=1UL<<33;
        Admit(confirm,hands);
        check(Hub.Adds==0,"Held trigger prevents device admission");
        hands.Right.Pressed=0;
        for(int i=3;i<6;i++)confirm.Tick(true,true,1,hands,i*.1);
        hands.Right.Pressed=1UL<<33;
        confirm.Tick(true,true,1,hands,.6);Hub.NormalUpdate();
        check(Pad.current.buttonSouth.isPressed && !Pad.current.buttonWest.isPressed,"Trigger click confirms without interacting");
        hands.Right.Pressed=128;
        confirm.Tick(true,true,1,hands,.7);Hub.NormalUpdate();
        check(!Pad.current.buttonSouth.isPressed && Pad.current.buttonWest.isPressed,"A interacts independently after confirm");
        hands.Right.Pressed|=1UL<<33;
        confirm.Tick(true,true,1,hands,.8);Hub.NormalUpdate();
        check(Pad.current.buttonSouth.isPressed && Pad.current.buttonWest.isPressed,"One state event carries both held buttons");
        confirm.Tick(false,true,1,hands,.9);Hub.NormalUpdate();confirm.Tick(false,true,1,hands,1);
        check(confirm.ReleaseObserved && confirm.RemoveAttempts==1,"Disable releases both buttons before removal");
        var r=new Runtime();var sample=Read(r);
        check(sample.Available && sample.Left.Index==1 && sample.Right.Index==2 && sample.Left.Role==ETrackedControllerRole.LeftHand && sample.Right.Role==ETrackedControllerRole.RightHand && r.StateCalls==2 && r.LeftSerialCalls==3 && r.RightSerialCalls==3 && !r.PropertyBeforeJoint,"Pair reader uses two distinct role-checked joint samples, declared joystick metadata and bounded serial checks around the entire pair");
        check(Math.Abs(sample.Left.X-.3)<1e-6 && Math.Abs(sample.Right.Y-.6)<1e-6,"Pair reader preserves independent physical left and right axis values");
        foreach(string fault in new[]{"duplicate_index","wrong_role","state_false","disconnected","pose_invalid","nonfinite_pose","bad_axis","metadata_unknown","metadata_trigger","oversized_serial","duplicate_serial","left_index_during_right","left_class_during_right","left_serial_during_right","left_metadata_during_right","missing_state"})
        {r=new Runtime {Fault=fault};sample=Read(r);check(!sample.Available,"Pair reader refuses incomplete, ambiguous or changing whole-pair context: "+fault);}
        check(!OpenVrLegacyPairReader.ReadSafely(null).Available && !OuterGamepadCompatibilityProfile.ReadDualSafely(null,OuterGamepadCompatibilityProfile.WakeName).Available,"Unavailable runtime and single-hand profile cannot publish a dual pair");
        check(OuterGamepadCompatibilityProfile.SupportsDual(OuterGamepadCompatibilityProfile.DualName) && !OuterGamepadCompatibilityProfile.Supports(OuterGamepadCompatibilityProfile.DualName) && !OuterGamepadCompatibilityProfile.SupportsDual(OuterGamepadCompatibilityProfile.ObservedAxis0Name),"Dual profile is explicit and cannot accidentally enter the existing single-hand policy");
        Hub.Reset();var b=Backend();b.Add(false);b.QueueDual(true,.25,-.5,.75,-.9);
        var queued=Hub.Pending[0].Item2;
        check(queued.buttons==1u<<11 && queued.leftStick.x==.25f && queued.leftStick.y==-.5f && queued.rightStick.x==.75f && queued.rightStick.y==-.9f,"Public typed queue maps enum West independently of OpenVR A and writes both verified stick fields");
        check(b.ReadDual().Neutral,"Queued state is not acknowledged until the normal public engine update");Hub.NormalUpdate();var state=b.ReadDual();
        check(state.Pad.ButtonDown && state.Pad.X==.25 && Math.Abs(state.LookY+.9)<1e-6 && !state.Neutral,"Public right-stick getter observes the original engine state without forcing an input update");
        b.QueueDual(false,0,0,0,0);Hub.NormalUpdate();check(b.ReadDual().Neutral,"Neutral release includes both sticks and the selected button");b.Remove();
        check(Hub.Devices.Count==1 && Hub.Layouts.Count==0 && Hub.DeviceObservers==0 && Hub.LayoutObservers==0,"Dual device cleanup retains keyboard and removes only the owned device/layout observers");
        Hub.Reset();b=Backend(false);bool rejected=false;try {b.ReadDual();}catch(InvalidOperationException) {rejected=true;}check(rejected && Hub.Adds==0 && Hub.Registers==0,"Single-hand backend cannot silently resolve or use the new dual state");b.Add(false);b.Queue(true,.3,.4);check(Hub.Pending[0].Item2.rightStick.x==0 && Hub.Pending[0].Item2.rightStick.y==0,"Existing single-hand queued state remains unchanged");b.Remove();
        foreach(string fault in new[]{"disabled","unfocused","held_left","held_right","diagonal","nondefault_deadzone","missing_left","duplicate","wrong_axis"})
        {
            Hub.Reset();var p=Pair();var d=Policy(fault=="nondefault_deadzone"?.1:.2);
            if(fault=="held_left") p.Left.Pressed=128;if(fault=="held_right") p.Right.Pressed=128;if(fault=="diagonal") {p.Right.X=.19;p.Right.Y=.19;}if(fault=="nondefault_deadzone") p.Left.X=.11;if(fault=="missing_left") p.Left.Available=false;if(fault=="duplicate") p.Left.Identity=p.Right.Identity;if(fault=="wrong_axis") p.Right.Axis0Type=3;
            for(int i=0;i<4;++i) d.Tick(fault!="disabled",fault!="unfocused",1,p,i*.1);
            check(d.AddAttempts==0 && Hub.Registers==0,"No owned registration before stable neutral admissible pair: "+fault);
        }
        Hub.Reset();var pair=Pair();var policy=Policy();policy.Tick(true,true,1,pair,0);policy.Tick(true,true,1,pair,.1);pair.Left.Identity="replacement";policy.Tick(true,true,1,pair,.2);check(policy.NeutralReads==1 && Hub.Adds==0,"Changing either identity resets the three-read pair admission");policy.Tick(true,true,2,pair,.3);check(policy.NeutralReads==1 && Hub.Adds==0,"Generation change resets pre-admission stability");policy.Cancel("test_end",.4);
        Hub.Reset();pair=Pair();policy=Policy();Admit(policy,pair);check(policy.Status=="active" && Hub.Adds==1,"Exactly three stable neutral pair reads create one owned pad");pair.Left.X=.6;pair.Right.Y=-.6;pair.Right.Pressed=128;policy.Tick(true,true,1,pair,.3);queued=Hub.Pending[0].Item2;
        check(Math.Abs(queued.leftStick.x-.5)<1e-6 && Math.Abs(queued.rightStick.y+.5)<1e-6 && queued.buttons==1u<<11 && policy.Queues==1,"Each hand receives the configured radial deadzone while right A routes through ordinary West");Hub.NormalUpdate();policy.Tick(true,true,1,pair,.4);check(policy.Queues==1 && policy.AppliedSamples==1,"Unchanged held dual state does not generate repeated events and normal engine acknowledgement covers both sticks");
        pair.Right.Pressed=0;pair.Left.Pressed=128;policy.Tick(true,true,1,pair,.5);check(Hub.Pending[0].Item2.buttons==0,"Left A never becomes the selected right-hand action");Hub.NormalUpdate();pair.Left.Identity="foreign";policy.Tick(true,true,1,pair,.6);check(!policy.Complete && policy.ReleaseAttempts==1,"Admitted hand replacement ends the window and queues complete neutral release");Hub.NormalUpdate();policy.Tick(true,true,1,pair,.7);check(policy.Complete && policy.ReleaseObserved && Hub.Devices.Count==1,"Release is observed on both sticks before owned removal");
        foreach(string fault in new[]{"missing_right","role","index","metadata","generation","packet","focus","disabled","expiry","clock"})
        {
            Hub.Reset();pair=Pair();policy=Policy();Admit(policy,pair);pair.Right.X=.7;policy.Tick(true,true,1,pair,.3);Hub.NormalUpdate();
            if(fault=="missing_right") pair.Right.Available=false;if(fault=="role") pair.Left.Role=ETrackedControllerRole.RightHand;if(fault=="index") pair.Left.Index=4;if(fault=="metadata") pair.Left.Axis0Type=0;if(fault=="packet") pair.Right.Packet=16;
            policy.Tick(fault!="disabled",fault!="focus",fault=="generation"?2UL:1UL,pair,fault=="expiry"?5.3:fault=="clock"?.1:.4);Hub.NormalUpdate();policy.Tick(true,true,1,pair,5.4);
            check(policy.Complete && Hub.Adds==1 && Hub.Devices.Count==1 && Hub.Pending.Count==0,"Post-admission fault cannot hand over and releases/removes the owned dual controls: "+fault);
        }
        Hub.Reset();pair=Pair();policy=Policy();Admit(policy,pair);pair.Right.X=.8;policy.Tick(true,true,1,pair,.3);Hub.NormalUpdate();var other=new Pad {added=true,enabled=true,layout="physical"};Hub.Devices.Add(other);other.MakeCurrent();policy.Tick(true,true,1,pair,.4);Hub.NormalUpdate();check(policy.Complete && Object.ReferenceEquals(Pad.current,other) && Hub.Devices.Contains(other),"External current-device takeover preserves the other device despite queued neutral release");
        Hub.Reset();var prior=new Pad {added=true,enabled=true,layout="physical"};Hub.Devices.Add(prior);prior.MakeCurrent();pair=Pair();policy=Policy();Admit(policy,pair);check(policy.Complete && policy.Queues==0 && Object.ReferenceEquals(Pad.current,prior) && Hub.Devices.Count==2,"Explicit refuse policy preserves an existing ordinary gamepad without borrowing it");
        policy=new OpenVrDualGamepadDiagnostic(()=>Backend(),5,.2,"prefer-owned");Admit(policy,pair);check(policy.Status=="active" && !Object.ReferenceEquals(Pad.current,prior),"Explicit prefer-owned selection temporarily selects a separate honest device");policy.Cancel("end",.3);check(Object.ReferenceEquals(Pad.current,prior) && Hub.Devices.Count==2,"Owned cleanup restores the still-present admitted previous current device");
        Hub.Reset();pair=Pair();policy=Policy();Admit(policy,pair);pair.Right.X=.8;policy.Tick(true,true,1,pair,.3);Hub.NormalUpdate();Hub.RemoveAlwaysThrow=true;policy.Cancel("failure",.4);check(policy.Complete && policy.Status=="cleanup_unconfirmed" && policy.RemoveAttempts==2,"Removal failures are bounded and remain honestly unconfirmed");Hub.RemoveAlwaysThrow=false;Hub.Reset();
        foreach(string fault in new[]{"add_after_effect","queue_after_effect","layout_replaced","removed","right_still_held"})
        {
            Hub.Reset();pair=Pair();policy=Policy();if(fault=="add_after_effect") Hub.AddThenThrow=true;Admit(policy,pair);
            if(fault!="add_after_effect") {pair.Right.X=.6;if(fault=="queue_after_effect") Hub.QueueThenThrow=true;policy.Tick(true,true,1,pair,.3);Hub.QueueThenThrow=false;Hub.NormalUpdate();}
            if(fault=="layout_replaced") Hub.Replace(Pad.current.layout);
            if(fault=="removed") Hub.RemoveDevice(Pad.current);
            if(fault=="right_still_held") {policy.Tick(true,true,1,pair,5.3);policy.Tick(true,true,1,pair,5.4);check(!policy.Complete && !policy.ReleaseObserved,"Right stick must become neutral before release can be acknowledged");}
            policy.Cancel("end",5.5);Hub.NormalUpdate();check(policy.Complete && Hub.Devices.Count==1 && Hub.DeviceObservers==0,"Bounded dual cleanup handles ownership/error paths: "+fault);
            if(fault=="layout_replaced") check(Hub.Layouts.Count==1,"Foreign layout replacement is preserved during dual cleanup");
        }
        foreach(double invalid in new[]{double.NaN,4,301}) {bool threw=false;try {new OpenVrDualGamepadDiagnostic(()=>Backend(),invalid,.2,"refuse");}catch(ArgumentException) {threw=true;}check(threw,"Dual duration bound rejects invalid value before factory");}
    }
}
