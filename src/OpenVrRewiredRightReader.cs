using System;
using Valve.VR;

namespace Ugevr
{
    public static class OpenVrRewiredRightReader
    {
        public const string ObservedTriggerModel="Oculus Quest2 (Right Controller)";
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
            bool serialAvailable=OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial);
            bool modelAvailable=OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_ModelNumber_String,out model);
            sample.UnavailableReason="initial_right_context_changed";if(!ObservedContext(system,index)) return sample;
            VRControllerState_t state;TrackedDevicePose_t pose;sample.UnavailableReason="joint_pose_state_unavailable";
            if(OpenVrController.ReadJoint(system,index,out state,out pose)!=null) return sample;
            // A valid role-scoped joint poll can expose application-view properties for the
            // next read. It never repairs this read's unsuccessful initial identity bracket.
            sample.UnavailableReason="initial_identity_unavailable";if(!serialAvailable || !modelAvailable) return sample;
            sample.UnavailableReason="observed_model_mismatch";if(model!=ObservedTriggerModel) return sample;
            sample.UnavailableReason="observed_axis_signature_unavailable";if(!OpenVrController.Metadata(system,index,false)) return sample;
            sample.UnavailableReason="post_right_context_changed";if(!ObservedContext(system,index)) return sample;
            sample.UnavailableReason="observed_axis_signature_changed";if(!OpenVrController.Metadata(system,index,false)) return sample;
            string postSerial,postModel;sample.UnavailableReason="post_identity_unavailable";
            if(!OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out postSerial) || !OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_ModelNumber_String,out postModel)) return sample;
            sample.UnavailableReason="observed_identity_changed";if(postSerial!=serial || postModel!=model) return sample;
            sample.UnavailableReason="post_right_context_changed";if(!ObservedContext(system,index)) return sample;
            return Decode(sample,index,serial,state,1);
        }
        static bool ObservedContext(CVRSystem system,uint index)
        {return OpenVrController.RoleContext(system,ETrackedControllerRole.RightHand,index);}
        public static RewiredRightSample Read(CVRSystem system)
        {
            var sample=new RewiredRightSample {UnavailableReason="runtime_unavailable"};if(system==null) return sample;
            uint index=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            sample.UnavailableReason="right_role_unavailable";
            if(!OpenVrController.IsController(system,index,ETrackedControllerRole.RightHand)) return sample;
            // Query joint state before properties that some application contexts expose only after a poll.
            // No sample is published until all metadata, identity and post-poll role guards pass.
            VRControllerState_t state;TrackedDevicePose_t pose;sample.UnavailableReason="joint_pose_state_unavailable";
            if(OpenVrController.ReadJoint(system,index,out state,out pose)!=null) return sample;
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
            string serial;sample.UnavailableReason="identity_unavailable";
            if(!OpenVrController.Text(system,index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial)) return sample;
            if(system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand)!=index || system.GetControllerRoleForTrackedDeviceIndex(index)!=ETrackedControllerRole.RightHand) return sample;
            return Decode(sample,index,serial,state,trigger);
        }
        static RewiredRightSample Decode(RewiredRightSample sample,uint index,string serial,VRControllerState_t state,int trigger)
        {
            double value=trigger==1?state.rAxis1.x:trigger==2?state.rAxis2.x:trigger==3?state.rAxis3.x:state.rAxis4.x;
            sample.UnavailableReason="analog_state_invalid";
            if(!(value>=0 && value<=1) || !OpenVrController.StickValid(state)) return sample;
            sample.Available=true;sample.UnavailableReason="";sample.Index=index;sample.Identity=serial;sample.Packet=state.unPacketNum;sample.TriggerAxis=trigger;sample.X=state.rAxis0.x;sample.Y=state.rAxis0.y;sample.Trigger=value;return sample;
        }
    }
}
