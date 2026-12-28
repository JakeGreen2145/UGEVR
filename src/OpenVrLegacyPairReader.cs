using System;
using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace Ugevr
{
    // A stick after radial filtering, with the grip and aim from the same sample.
    internal struct ControllerStick
    {
        internal double X,Y;
        internal readonly ulong Pressed;
        internal readonly HmdVector3_t Forward;

        internal ControllerStick(double x,double y,double radius,ulong pressed,HmdVector3_t forward)
        {
            ControllerInput.Map(x,y,radius,out X,out Y);
            Pressed=pressed;
            Forward=forward;
        }
    }

    // Shared by owned gamepads and Rewired, including OpenXR action samples.
    internal static class ControllerInput
    {
        internal static void Route(ref ControllerStick move,ref ControllerStick look,bool reserved,
            MotionSticks motion,MovementConversion movement,ulong generation,double now)
        {
            // Motion must release its captured center even when a menu owns this sample.
            if(motion!=null)
                motion.Apply(now,reserved,move.Pressed,move.Forward,look.Pressed,look.Forward,
                    ref move.X,ref move.Y,ref look.X,ref look.Y);
            if(reserved) move.X=move.Y=look.X=look.Y=0;
            else if(movement!=null) movement.Apply(generation,now,ref move.X,ref move.Y);
        }

        // Equal packets and forward progress through uint wrap are both valid.
        internal static bool Regressed(uint previous,uint current)
        {
            return unchecked(current-previous)>0x7fffffffu;
        }

        internal static bool Centered(double x,double y,double radius)
        {
            return Math.Sqrt(x*x+y*y)<=radius;
        }

        internal static void Map(double x,double y,double radius,out double horizontal,out double vertical)
        {
            double length=Math.Sqrt(x*x+y*y);
            double scale=length<=radius ? 0 : Math.Min(1,(length-radius)/(1-radius))/length;
            horizontal=x*scale;
            vertical=y*scale;
        }
    }

    public struct LegacyHandSample
    {
        public bool Available;
        public uint Index,Packet;
        public ulong Pressed;
        public ETrackedControllerRole Role;
        public string Identity;
        public int Axis0Type;
        public double X,Y,Trigger;
        internal HmdVector3_t Forward;
        internal ControllerStick Stick(double radius) {return new ControllerStick(X,Y,radius,Pressed,Forward);}

        internal bool ValidStick(ETrackedControllerRole role)
        {
            return Available && Index<OpenVR.k_unMaxTrackedDeviceCount && Role==role &&
                !String.IsNullOrEmpty(Identity) && Identity.Length<=256 &&
                Axis0Type==(int)EVRControllerAxisType.k_eControllerAxis_Joystick && Math.Abs(X)<=1 && Math.Abs(Y)<=1;
        }
        internal bool Matches(LegacyHandSample other)
        {return Index==other.Index && Identity==other.Identity && Role==other.Role && Axis0Type==other.Axis0Type;}
    }
    public struct LegacyPairSample
    {
        public bool Available;
        public LegacyHandSample Left,Right;
        public string UnavailableReason;

        internal bool ValidSticks()
        {
            return Available && Left.ValidStick(ETrackedControllerRole.LeftHand) && Right.ValidStick(ETrackedControllerRole.RightHand)
                && Left.Index!=Right.Index && Left.Identity!=Right.Identity;
        }
        internal bool RegressedFrom(LegacyPairSample previous)
        {return ControllerInput.Regressed(previous.Left.Packet,Left.Packet) || ControllerInput.Regressed(previous.Right.Packet,Right.Packet);}

        internal bool Neutral(double moveRadius,double lookRadius)
        {
            return Left.Pressed==0 && Right.Pressed==0 &&
                ControllerInput.Centered(Left.X,Left.Y,moveRadius) && ControllerInput.Centered(Right.X,Right.Y,lookRadius);
        }

        internal bool Matches(LegacyPairSample other)
        {return Left.Matches(other.Left) && Right.Matches(other.Right);}
    }
    internal static class OpenVrController
    {
        static readonly uint ControllerStateSize=(uint)Marshal.SizeOf(typeof(VRControllerState_t));
        [ThreadStatic] static StringBuilder textBuffer;
        static bool Finite(float v) {return !Single.IsNaN(v) && !Single.IsInfinity(v);}
        static bool FiniteMatrix(HmdMatrix34_t m)
        {
            return Finite(m.m0) && Finite(m.m1) && Finite(m.m2) && Finite(m.m3) &&
                   Finite(m.m4) && Finite(m.m5) && Finite(m.m6) && Finite(m.m7) &&
                   Finite(m.m8) && Finite(m.m9) && Finite(m.m10) && Finite(m.m11);
        }
        internal static bool IsController(CVRSystem system,uint index,ETrackedControllerRole role)
        {
            return index<OpenVR.k_unMaxTrackedDeviceCount && system.GetTrackedDeviceClass(index)==ETrackedDeviceClass.Controller
                && system.GetControllerRoleForTrackedDeviceIndex(index)==role;
        }

        internal static bool RoleContext(CVRSystem system,ETrackedControllerRole role,uint index)
        {
            return index<OpenVR.k_unMaxTrackedDeviceCount && system.GetTrackedDeviceIndexForControllerRole(role)==index
                && IsController(system,index,role);
        }

        internal static bool Text(CVRSystem system,uint index,ETrackedDeviceProperty property,out string value,string expected=null)
        {
            value=null;
            var text=textBuffer??(textBuffer=new StringBuilder(257));
            text.Length=0;
            var error=ETrackedPropertyError.TrackedProp_Success;
            uint needed=system.GetStringTrackedDeviceProperty(index,property,text,257,ref error);
            if(error!=ETrackedPropertyError.TrackedProp_Success || needed==0 || needed>257 || text.Length==0 || text.Length>256) return false;
            // Rechecking identity should not allocate a second copy of the same serial.
            if(expected!=null)
            {
                if(text.Length!=expected.Length) return false;
                for(int i=0;i<text.Length;i++) if(text[i]!=expected[i]) return false;
            }
            value=expected??text.ToString();
            return true;
        }
        internal static bool Metadata(CVRSystem system,uint index,bool declared,bool readAll=false)
        {
            int[] expected=declared?DeclaredExpected:ObservedExpected;bool valid=true;
            for(int i=0;i<5;++i)
            {
                var error=ETrackedPropertyError.TrackedProp_Success;
                int value=system.GetInt32TrackedDeviceProperty(index,(ETrackedDeviceProperty)((int)ETrackedDeviceProperty.Prop_Axis0Type_Int32+i),ref error);
                if(error==ETrackedPropertyError.TrackedProp_Success && value==expected[i]) continue;
                if(!readAll) return false;
                valid=false;
            }
            return valid;
        }
        static readonly int[] ObservedExpected={2,3,3,0,0};
        static readonly int[] DeclaredExpected={2,3,0,0,0};

        internal static bool StickValid(VRControllerState_t state)
        {
            return Math.Abs(state.rAxis0.x)<=1 && Math.Abs(state.rAxis0.y)<=1;
        }

        internal static string ReadJoint(CVRSystem system,uint index,out VRControllerState_t state,out TrackedDevicePose_t pose)
        {
            state=new VRControllerState_t();
            pose=new TrackedDevicePose_t();
            if(!system.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,index,ref state,ControllerStateSize,ref pose))
                return "controller_state_read_failed";
            if(!pose.bDeviceIsConnected) return "controller_disconnected";
            if(!pose.bPoseIsValid) return "controller_pose_invalid";
            return FiniteMatrix(pose.mDeviceToAbsoluteTracking) ? null : "controller_pose_nonfinite";
        }
    }

    // No SDK initialization. Successful publication requires both completed hand reads
    // and a final pair context check; these sequential queries are not an atomic snapshot.
    public static class OpenVrLegacyPairReader
    {
        // Use the very same joint read as the buttons. OpenVR forward is -Z,
        // reflected into the injector's +Z tracking basis. Zero means unavailable.
        internal static HmdVector3_t TrackedForward(TrackedDevicePose_t pose)
        {
            if(pose.eTrackingResult!=ETrackingResult.Running_OK) return default(HmdVector3_t);
            var m=pose.mDeviceToAbsoluteTracking;
            return new HmdVector3_t {v0=-m.m2,v1=-m.m6,v2=m.m10};
        }
        internal static LegacyPairSample ReadTriggerInteractSafely(CVRSystem system)
        {
            var pair=ReadSafely(system,true);
            if(!pair.Available) return pair;
            try
            {
                var error=ETrackedPropertyError.TrackedProp_Success;
                ulong supported=system.GetUint64TrackedDeviceProperty(pair.Right.Index,ETrackedDeviceProperty.Prop_SupportedButtons_Uint64,ref error);
                const ulong triggerClick=1UL<<(int)EVRButtonId.k_EButton_Axis1;
                if(error!=ETrackedPropertyError.TrackedProp_Success || (supported & triggerClick)==0)
                    return new LegacyPairSample {UnavailableReason="right_trigger_click_unavailable"};
                int kind=system.GetInt32TrackedDeviceProperty(pair.Right.Index,ETrackedDeviceProperty.Prop_Axis1Type_Int32,ref error);
                if(error!=ETrackedPropertyError.TrackedProp_Success || kind!=(int)EVRControllerAxisType.k_eControllerAxis_Trigger ||
                    !Context(system,pair.Right) || !Context(system,pair.Left))
                    return new LegacyPairSample {UnavailableReason="right_trigger_click_context_changed"};
                return pair;
            }
            catch(Exception error) {return new LegacyPairSample {UnavailableReason="reader_exception:"+error.GetType().FullName};}
        }
        public static LegacyPairSample ReadSafely(CVRSystem system,bool requireTrigger=false,bool requireLeftTrigger=false)
        {
            try {
                var pair=Read(system);
                if(requireLeftTrigger && pair.Available)
                {
                    var error=ETrackedPropertyError.TrackedProp_Success;
                    int kind=system.GetInt32TrackedDeviceProperty(pair.Left.Index,ETrackedDeviceProperty.Prop_Axis1Type_Int32,ref error);
                    if(!requireTrigger || error!=ETrackedPropertyError.TrackedProp_Success || kind!=(int)EVRControllerAxisType.k_eControllerAxis_Trigger)
                        return new LegacyPairSample {UnavailableReason="left_axis1_trigger_context_unavailable"};
                }
                if(requireTrigger && pair.Available)
                {
                    var error=ETrackedPropertyError.TrackedProp_Success;
                    int kind=system.GetInt32TrackedDeviceProperty(pair.Right.Index,ETrackedDeviceProperty.Prop_Axis1Type_Int32,ref error);
                    if(error!=ETrackedPropertyError.TrackedProp_Success || kind!=(int)EVRControllerAxisType.k_eControllerAxis_Trigger ||
                        !Context(system,pair.Right) || !Context(system,pair.Left))
                        return new LegacyPairSample {UnavailableReason="right_axis1_trigger_context_unavailable"};
                }
                return pair;
            }
            catch(Exception error) {return new LegacyPairSample {UnavailableReason="reader_exception:"+error.GetType().FullName};}
        }
        public static LegacyPairSample Read(CVRSystem system)
        {
            var pair=new LegacyPairSample {UnavailableReason="runtime_unavailable"};if(system==null) return pair;
            uint left=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand),right=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            if(left==right || !OpenVrController.RoleContext(system,ETrackedControllerRole.LeftHand,left) || !OpenVrController.RoleContext(system,ETrackedControllerRole.RightHand,right)) {pair.UnavailableReason="initial_pair_context_unavailable";return pair;}
            string reason;
            if(!Hand(system,ETrackedControllerRole.LeftHand,left,out pair.Left,out reason)) {pair.UnavailableReason="left:"+reason;return pair;}
            if(!Hand(system,ETrackedControllerRole.RightHand,right,out pair.Right,out reason)) {pair.UnavailableReason="right:"+reason;return pair;}
            if(pair.Left.Index==pair.Right.Index || pair.Left.Identity==pair.Right.Identity) {pair.UnavailableReason="pair_identity_ambiguous";return pair;}
            if(!Context(system,pair.Left) || !Context(system,pair.Right) || !OpenVrController.RoleContext(system,pair.Left.Role,left) || !OpenVrController.RoleContext(system,pair.Right.Role,right)) {pair.UnavailableReason="pair_context_changed";return pair;}
            pair.Available=true;pair.UnavailableReason="";return pair;
        }
        static bool Hand(CVRSystem system,ETrackedControllerRole role,uint index,out LegacyHandSample sample,out string reason)
        {
            sample=new LegacyHandSample();reason="role_unavailable";
            if(!OpenVrController.RoleContext(system,role,index)) return false;
            VRControllerState_t state;TrackedDevicePose_t pose;
            var failure=OpenVrController.ReadJoint(system,index,out state,out pose);
            if(failure!=null)
            {
                reason=failure=="controller_pose_nonfinite"?"pose_nonfinite":"joint_state_pose_unavailable";
                return false;
            }
            var error=ETrackedPropertyError.TrackedProp_Success;
            int kind=system.GetInt32TrackedDeviceProperty(index,ETrackedDeviceProperty.Prop_Axis0Type_Int32,ref error);reason="axis0_metadata_unavailable";
            if(error!=ETrackedPropertyError.TrackedProp_Success) return false;
            if(kind!=(int)EVRControllerAxisType.k_eControllerAxis_Joystick) {reason="axis0_not_joystick";return false;}
            string serial;reason="serial_unavailable";if(!Serial(system,index,out serial)) return false;
            sample=new LegacyHandSample {Index=index,Role=role,Identity=serial,Axis0Type=kind};reason="context_changed";
            if(!Context(system,sample)) return false;
            if(!OpenVrController.StickValid(state)) {reason="axis0_invalid";return false;}
            sample.Forward=TrackedForward(pose);
            sample.Available=true;sample.Packet=state.unPacketNum;sample.Pressed=state.ulButtonPressed;sample.X=state.rAxis0.x;sample.Y=state.rAxis0.y;sample.Trigger=state.rAxis1.x;return true;
        }
        static bool Context(CVRSystem system,LegacyHandSample sample)
        {
            if(!OpenVrController.RoleContext(system,sample.Role,sample.Index)) return false;
            var error=ETrackedPropertyError.TrackedProp_Success;
            if(system.GetInt32TrackedDeviceProperty(sample.Index,ETrackedDeviceProperty.Prop_Axis0Type_Int32,ref error)!=sample.Axis0Type || error!=ETrackedPropertyError.TrackedProp_Success) return false;
            string serial;return OpenVrController.Text(system,sample.Index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial,sample.Identity);
        }
        static bool Serial(CVRSystem system,uint index,out string serial)
        {return OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial);}
    }
}
