using System;
using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace Ugevr
{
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
    }
    public struct LegacyPairSample
    {
        public bool Available;
        public LegacyHandSample Left,Right;
        public string UnavailableReason;
    }
    // No SDK initialization. Successful publication requires both completed hand reads
    // and a final pair context check; these sequential queries are not an atomic snapshot.
    public static class OpenVrLegacyPairReader
    {
        static readonly uint ControllerStateSize=(uint)Marshal.SizeOf(typeof(VRControllerState_t));
        [ThreadStatic] static StringBuilder serialBuffer;
        static bool Finite(float v) {return !Single.IsNaN(v) && !Single.IsInfinity(v);}
        // Use the very same joint read as the buttons. OpenVR forward is -Z,
        // reflected into the injector's +Z tracking basis. Zero means unavailable.
        internal static HmdVector3_t TrackedForward(TrackedDevicePose_t pose)
        {
            if(pose.eTrackingResult!=ETrackingResult.Running_OK) return default(HmdVector3_t);
            var m=pose.mDeviceToAbsoluteTracking;
            return new HmdVector3_t {v0=-m.m2,v1=-m.m6,v2=m.m10};
        }
        static bool FiniteMatrix(HmdMatrix34_t m)
        {
            return Finite(m.m0) && Finite(m.m1) && Finite(m.m2) && Finite(m.m3) &&
                   Finite(m.m4) && Finite(m.m5) && Finite(m.m6) && Finite(m.m7) &&
                   Finite(m.m8) && Finite(m.m9) && Finite(m.m10) && Finite(m.m11);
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
            if(left==right || !RoleContext(system,ETrackedControllerRole.LeftHand,left) || !RoleContext(system,ETrackedControllerRole.RightHand,right)) {pair.UnavailableReason="initial_pair_context_unavailable";return pair;}
            string reason;
            if(!Hand(system,ETrackedControllerRole.LeftHand,left,out pair.Left,out reason)) {pair.UnavailableReason="left:"+reason;return pair;}
            if(!Hand(system,ETrackedControllerRole.RightHand,right,out pair.Right,out reason)) {pair.UnavailableReason="right:"+reason;return pair;}
            if(pair.Left.Index==pair.Right.Index || pair.Left.Identity==pair.Right.Identity) {pair.UnavailableReason="pair_identity_ambiguous";return pair;}
            if(!Context(system,pair.Left) || !Context(system,pair.Right) || !RoleContext(system,pair.Left.Role,left) || !RoleContext(system,pair.Right.Role,right)) {pair.UnavailableReason="pair_context_changed";return pair;}
            pair.Available=true;pair.UnavailableReason="";return pair;
        }
        static bool Hand(CVRSystem system,ETrackedControllerRole role,uint index,out LegacyHandSample sample,out string reason)
        {
            sample=new LegacyHandSample();reason="role_unavailable";
            if(!RoleContext(system,role,index)) return false;
            var state=new VRControllerState_t();var pose=new TrackedDevicePose_t();reason="joint_state_pose_unavailable";
            if(!system.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,index,ref state,ControllerStateSize,ref pose) || !pose.bDeviceIsConnected || !pose.bPoseIsValid) return false;
            if(!FiniteMatrix(pose.mDeviceToAbsoluteTracking)) {reason="pose_nonfinite";return false;}
            var error=ETrackedPropertyError.TrackedProp_Success;
            int kind=system.GetInt32TrackedDeviceProperty(index,ETrackedDeviceProperty.Prop_Axis0Type_Int32,ref error);reason="axis0_metadata_unavailable";
            if(error!=ETrackedPropertyError.TrackedProp_Success) return false;
            if(kind!=(int)EVRControllerAxisType.k_eControllerAxis_Joystick) {reason="axis0_not_joystick";return false;}
            string serial;reason="serial_unavailable";if(!Serial(system,index,out serial)) return false;
            sample=new LegacyHandSample {Index=index,Role=role,Identity=serial,Axis0Type=kind};reason="context_changed";
            if(!Context(system,sample)) return false;
            if(!FiniteAxis(state.rAxis0.x) || !FiniteAxis(state.rAxis0.y)) {reason="axis0_invalid";return false;}
            sample.Forward=TrackedForward(pose);
            sample.Available=true;sample.Packet=state.unPacketNum;sample.Pressed=state.ulButtonPressed;sample.X=state.rAxis0.x;sample.Y=state.rAxis0.y;sample.Trigger=state.rAxis1.x;return true;
        }
        static bool Context(CVRSystem system,LegacyHandSample sample)
        {
            if(!RoleContext(system,sample.Role,sample.Index)) return false;
            var error=ETrackedPropertyError.TrackedProp_Success;
            if(system.GetInt32TrackedDeviceProperty(sample.Index,ETrackedDeviceProperty.Prop_Axis0Type_Int32,ref error)!=sample.Axis0Type || error!=ETrackedPropertyError.TrackedProp_Success) return false;
            string serial;return Serial(system,sample.Index,out serial) && serial==sample.Identity;
        }
        static bool RoleContext(CVRSystem system,ETrackedControllerRole role,uint index)
        {return index<OpenVR.k_unMaxTrackedDeviceCount && system.GetTrackedDeviceIndexForControllerRole(role)==index && system.GetTrackedDeviceClass(index)==ETrackedDeviceClass.Controller && system.GetControllerRoleForTrackedDeviceIndex(index)==role;}
        static bool Serial(CVRSystem system,uint index,out string serial)
        {
            serial=null;var text=serialBuffer??(serialBuffer=new StringBuilder(257));text.Length=0;var error=ETrackedPropertyError.TrackedProp_Success;
            uint needed=system.GetStringTrackedDeviceProperty(index,ETrackedDeviceProperty.Prop_SerialNumber_String,text,257,ref error);
            if(error!=ETrackedPropertyError.TrackedProp_Success || needed==0 || needed>257 || text.Length==0 || text.Length>256) return false;
            serial=text.ToString();return true;
        }
        static bool FiniteAxis(float value) {return !Single.IsNaN(value) && !Single.IsInfinity(value) && Math.Abs(value)<=1;}
    }
}
