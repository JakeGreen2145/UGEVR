using System;
using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace Ugevr
{
    public static class OpenVrRewiredRightReader
    {
        public const string ObservedTriggerModel="Oculus Quest2 (Right Controller)";
        static readonly uint ControllerStateSize=(uint)Marshal.SizeOf(typeof(VRControllerState_t));
        static readonly int[] ObservedExpected={2,3,3,0,0};
        [ThreadStatic] static StringBuilder textBuffer;
        static bool Finite(float v) {return !Single.IsNaN(v) && !Single.IsInfinity(v);}
        static bool FiniteMatrix(HmdMatrix34_t m)
        {
            return Finite(m.m0) && Finite(m.m1) && Finite(m.m2) && Finite(m.m3) &&
                   Finite(m.m4) && Finite(m.m5) && Finite(m.m6) && Finite(m.m7) &&
                   Finite(m.m8) && Finite(m.m9) && Finite(m.m10) && Finite(m.m11);
        }
        public static RewiredRightSample Read(CVRSystem system,string profile)
        {
            if(profile==PublicOwnedRewiredInput.Profile) return Read(system);
            if(profile==PublicOwnedRewiredInput.ObservedTriggerProfile) return ReadObservedTrigger(system);
            return new RewiredRightSample {UnavailableReason="rewired_profile_unavailable"};
        }
        // This explicit application-view profile selects the independently observed finger
        // trigger channel. The two Trigger declarations are not resolved by enum metadata alone.
        static RewiredRightSample ReadObservedTrigger(CVRSystem system)
        {
            var sample=new RewiredRightSample {UnavailableReason="runtime_unavailable"};if(system==null) return sample;
            uint index=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            sample.UnavailableReason="initial_right_context_unavailable";if(!ObservedContext(system,index)) return sample;
            string serial,model;
            bool serialAvailable=ObservedText(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial);
            bool modelAvailable=ObservedText(system,index,ETrackedDeviceProperty.Prop_ModelNumber_String,out model);
            sample.UnavailableReason="initial_right_context_changed";if(!ObservedContext(system,index)) return sample;
            var state=new VRControllerState_t();var pose=new TrackedDevicePose_t();sample.UnavailableReason="joint_pose_state_unavailable";
            if(!system.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,index,ref state,ControllerStateSize,ref pose) || !pose.bDeviceIsConnected || !pose.bPoseIsValid) return sample;
            if(!FiniteMatrix(pose.mDeviceToAbsoluteTracking)) return sample;
            // A valid role-scoped joint poll can expose application-view properties for the
            // next read. It never repairs this read's unsuccessful initial identity bracket.
            sample.UnavailableReason="initial_identity_unavailable";if(!serialAvailable || !modelAvailable) return sample;
            sample.UnavailableReason="observed_model_mismatch";if(model!=ObservedTriggerModel) return sample;
            sample.UnavailableReason="observed_axis_signature_unavailable";if(!ObservedSignature(system,index)) return sample;
            sample.UnavailableReason="post_right_context_changed";if(!ObservedContext(system,index)) return sample;
            sample.UnavailableReason="observed_axis_signature_changed";if(!ObservedSignature(system,index)) return sample;
            string postSerial,postModel;sample.UnavailableReason="post_identity_unavailable";
            if(!ObservedText(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out postSerial) || !ObservedText(system,index,ETrackedDeviceProperty.Prop_ModelNumber_String,out postModel)) return sample;
            sample.UnavailableReason="observed_identity_changed";if(postSerial!=serial || postModel!=model) return sample;
            sample.UnavailableReason="post_right_context_changed";if(!ObservedContext(system,index)) return sample;
            sample.UnavailableReason="analog_state_invalid";
            if(!ObservedAnalog(state.rAxis0.x,-1) || !ObservedAnalog(state.rAxis0.y,-1) || !ObservedAnalog(state.rAxis1.x,0)) return sample;
            sample.Available=true;sample.UnavailableReason="";sample.Index=index;sample.Identity=serial;sample.Packet=state.unPacketNum;sample.TriggerAxis=1;sample.X=state.rAxis0.x;sample.Y=state.rAxis0.y;sample.Trigger=state.rAxis1.x;return sample;
        }
        static bool ObservedContext(CVRSystem system,uint index)
        {return index<OpenVR.k_unMaxTrackedDeviceCount && system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand)==index && system.GetTrackedDeviceClass(index)==ETrackedDeviceClass.Controller && system.GetControllerRoleForTrackedDeviceIndex(index)==ETrackedControllerRole.RightHand;}
        static bool ObservedSignature(CVRSystem system,uint index)
        {
            for(int axis=0;axis<5;++axis)
            {
                var error=ETrackedPropertyError.TrackedProp_Success;
                int kind=system.GetInt32TrackedDeviceProperty(index,(ETrackedDeviceProperty)((int)ETrackedDeviceProperty.Prop_Axis0Type_Int32+axis),ref error);
                if(error!=ETrackedPropertyError.TrackedProp_Success || kind!=ObservedExpected[axis]) return false;
            }
            return true;
        }
        static bool ObservedText(CVRSystem system,uint index,ETrackedDeviceProperty property,out string result)
        {
            result=null;var text=textBuffer??(textBuffer=new StringBuilder(257));text.Length=0;var error=ETrackedPropertyError.TrackedProp_Success;
            uint needed=system.GetStringTrackedDeviceProperty(index,property,text,257,ref error);
            if(error!=ETrackedPropertyError.TrackedProp_Success || needed==0 || needed>257 || text.Length==0 || text.Length>256) return false;
            result=text.ToString();return true;
        }
        static bool ObservedAnalog(float value,int minimum) {return !Single.IsNaN(value) && !Single.IsInfinity(value) && value>=minimum && value<=1;}
        public static RewiredRightSample Read(CVRSystem system)
        {
            var sample=new RewiredRightSample {UnavailableReason="runtime_unavailable"};if(system==null) return sample;
            uint index=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            sample.UnavailableReason="right_role_unavailable";
            if(index>=OpenVR.k_unMaxTrackedDeviceCount || system.GetTrackedDeviceClass(index)!=ETrackedDeviceClass.Controller || system.GetControllerRoleForTrackedDeviceIndex(index)!=ETrackedControllerRole.RightHand) return sample;
            // Query joint state before properties that some application contexts expose only after a poll.
            // No sample is published until all metadata, identity and post-poll role guards pass.
            var state=new VRControllerState_t();var pose=new TrackedDevicePose_t();sample.UnavailableReason="joint_pose_state_unavailable";
            if(!system.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,index,ref state,ControllerStateSize,ref pose) || !pose.bDeviceIsConnected || !pose.bPoseIsValid) return sample;
            if(!FiniteMatrix(pose.mDeviceToAbsoluteTracking)) return sample;
            int trigger=-1;
            for(int axis=0;axis<5;++axis)
            {
                ETrackedPropertyError error=ETrackedPropertyError.TrackedProp_Success;
                int kind=system.GetInt32TrackedDeviceProperty(index,(ETrackedDeviceProperty)((int)ETrackedDeviceProperty.Prop_Axis0Type_Int32+axis),ref error);
                sample.UnavailableReason="axis_metadata_unavailable";if(error!=ETrackedPropertyError.TrackedProp_Success) return sample;
                if(kind<(int)EVRControllerAxisType.k_eControllerAxis_None || kind>(int)EVRControllerAxisType.k_eControllerAxis_Trigger) {sample.UnavailableReason="axis_metadata_unsupported";return sample;}
                if(axis==0 && kind!=(int)EVRControllerAxisType.k_eControllerAxis_Joystick) {sample.UnavailableReason="axis0_not_joystick";return sample;}
                if(kind==(int)EVRControllerAxisType.k_eControllerAxis_Trigger) {if(trigger!=-1) {sample.UnavailableReason="trigger_axis_ambiguous";return sample;}trigger=axis;}
            }
            sample.UnavailableReason="trigger_axis_unavailable";if(trigger<1) return sample;
            var serial=textBuffer??(textBuffer=new StringBuilder(257));serial.Length=0;ETrackedPropertyError serialError=ETrackedPropertyError.TrackedProp_Success;
            uint needed=system.GetStringTrackedDeviceProperty(index,ETrackedDeviceProperty.Prop_SerialNumber_String,serial,257,ref serialError);
            sample.UnavailableReason="identity_unavailable";if(serialError!=ETrackedPropertyError.TrackedProp_Success || needed==0 || needed>257 || serial.Length==0 || serial.Length>256) return sample;
            if(system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand)!=index || system.GetControllerRoleForTrackedDeviceIndex(index)!=ETrackedControllerRole.RightHand) return sample;
            double value=trigger==1?state.rAxis1.x:trigger==2?state.rAxis2.x:trigger==3?state.rAxis3.x:state.rAxis4.x;
            sample.UnavailableReason="analog_state_invalid";
            if(Double.IsNaN(value) || Double.IsInfinity(value) || value<0 || value>1 || Single.IsNaN(state.rAxis0.x) || Single.IsInfinity(state.rAxis0.x) || Single.IsNaN(state.rAxis0.y) || Single.IsInfinity(state.rAxis0.y) || Math.Abs(state.rAxis0.x)>1 || Math.Abs(state.rAxis0.y)>1) return sample;
            sample.Available=true;sample.UnavailableReason="";sample.Index=index;sample.Identity=serial.ToString();sample.Packet=state.unPacketNum;sample.TriggerAxis=trigger;sample.X=state.rAxis0.x;sample.Y=state.rAxis0.y;sample.Trigger=value;return sample;
        }
    }
}
