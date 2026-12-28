using System;
using System.Diagnostics;
using Valve.VR;

namespace Ugevr
{
    public struct RewiredHandSample
    {
        public uint Index,Packet;
        public ETrackedControllerRole Role;
        public string Identity,Model,Signature;
        public ulong Pressed;
        public RigidPose Aim;
        internal HmdVector3_t Forward;
        internal ControllerStick Stick(double radius) {return new ControllerStick(X,Y,radius,Pressed,Forward);}
        public double X,Y,Trigger;
    }
    public struct RewiredPairSample
    {
        public bool Available;
        public string Profile,UnavailableReason;
        public RewiredHandSample Left,Right;
        public double StartedAt,CompletedAt;
    }
    // Independently queried in the game's SDK context. Sequential reads are not atomic.
    public static class OpenVrRewiredPairReader
    {
        public const string LeftModel="Oculus Quest2 (Left Controller)",RightModel="Oculus Quest2 (Right Controller)",Signature="2,3,3,0,0";
        public const string DeclaredSignature="2,3,0,0,0";
        public static bool MatchesProfile(string profile,RewiredHandSample hand)
        {
            if(String.IsNullOrEmpty(hand.Model) || hand.Model.Length>256)return false;
            if(PublicOwnedRewiredInput.IsDeclaredPair(profile))return hand.Signature==DeclaredSignature;
            return PublicOwnedRewiredInput.IsObservedPair(profile) && hand.Signature==Signature &&
                hand.Model==(hand.Role==ETrackedControllerRole.LeftHand?LeftModel:RightModel);
        }
        public const double MaximumQuerySeconds=.25;
        public static RewiredPairSample ReadSafely(CVRSystem system)
        {return ReadSafely(system,delegate {return Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;});}
        public static RewiredPairSample ReadSafely(CVRSystem system,Func<double> clock,string profile=PublicOwnedRewiredInput.FiveChannelProfile,bool includeAim=false)
        {
            try {return Read(system,clock,profile,includeAim);}
            catch(Exception error) {return new RewiredPairSample {UnavailableReason="paired_reader_exception:"+error.GetType().FullName};}
        }
        static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        static bool Properties(CVRSystem system,ref RewiredHandSample hand,string profile)
        {
            string serial,model;bool a=OpenVrController.Text(system,hand.Index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial);
            bool b=OpenVrController.Text(system,hand.Index,ETrackedDeviceProperty.Prop_ModelNumber_String,out model);
            bool declared=PublicOwnedRewiredInput.IsDeclaredPair(profile);
            bool metadata=OpenVrController.Metadata(system,hand.Index,declared,readAll:true);
            hand.Identity=serial;hand.Model=model;hand.Signature=metadata?(declared?DeclaredSignature:Signature):null;
            return a && b && MatchesProfile(profile,hand);
        }
        static bool Joint(CVRSystem system,ref RewiredHandSample hand,bool includeAim)
        {
            VRControllerState_t state;TrackedDevicePose_t pose;
            if(OpenVrController.ReadJoint(system,hand.Index,out state,out pose)!=null || !OpenVrController.StickValid(state)) return false;
            if(hand.Role==ETrackedControllerRole.RightHand && !(state.rAxis1.x>=0 && state.rAxis1.x<=1)) return false;
            if(includeAim && pose.eTrackingResult==ETrackingResult.Running_OK) hand.Aim=StereoOptics.Pose(pose.mDeviceToAbsoluteTracking);
            hand.Forward=OpenVrLegacyPairReader.TrackedForward(pose);
            hand.Packet=state.unPacketNum;hand.Pressed=state.ulButtonPressed;hand.X=state.rAxis0.x;hand.Y=state.rAxis0.y;hand.Trigger=hand.Role==ETrackedControllerRole.RightHand?state.rAxis1.x:0;return true;
        }
        static bool Repeat(CVRSystem system,RewiredHandSample expected,string profile)
        {
            if(!OpenVrController.RoleContext(system,expected.Role,expected.Index)) return false;
            var fresh=expected;return Properties(system,ref fresh,profile) && fresh.Identity==expected.Identity && fresh.Model==expected.Model && fresh.Signature==expected.Signature && OpenVrController.RoleContext(system,expected.Role,expected.Index);
        }
        public static RewiredPairSample Read(CVRSystem system,Func<double> clock,string profile=PublicOwnedRewiredInput.FiveChannelProfile,bool includeAim=false)
        {
            var pair=new RewiredPairSample {UnavailableReason="runtime_unavailable"};if(system==null || clock==null) return pair;
            double started=clock();pair.UnavailableReason="query_clock_invalid";if(!Finite(started)) return pair;
            uint left=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand),right=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            pair.UnavailableReason="initial_pair_context_unavailable";
            if(left==right || !OpenVrController.RoleContext(system,ETrackedControllerRole.LeftHand,left) || !OpenVrController.RoleContext(system,ETrackedControllerRole.RightHand,right)) return pair;
            var l=new RewiredHandSample {Index=left,Role=ETrackedControllerRole.LeftHand};var r=new RewiredHandSample {Index=right,Role=ETrackedControllerRole.RightHand};
            bool leftProperties=Properties(system,ref l,profile),rightProperties=Properties(system,ref r,profile);
            if(!OpenVrController.RoleContext(system,l.Role,l.Index) || !OpenVrController.RoleContext(system,r.Role,r.Index)) return pair;
            // Valid roles may poll once to prime emulated application properties. The
            // failed initial bracket still refuses this read, even after successful polls.
            pair.UnavailableReason="joint_pair_unavailable";if(!Joint(system,ref l,includeAim) || !Joint(system,ref r,includeAim)) return pair;
            pair.UnavailableReason="initial_pair_properties_unavailable";if(!leftProperties || !rightProperties) return pair;
            pair.UnavailableReason="pair_identity_ambiguous";if(l.Identity==r.Identity) return pair;
            pair.UnavailableReason="post_pair_properties_changed";if(!Repeat(system,l,profile) || !Repeat(system,r,profile)) return pair;
            // A left identity can change while the right properties are read. Repeat
            // both public property sets and finish with both role/class contexts.
            pair.UnavailableReason="final_pair_properties_changed";if(!Repeat(system,l,profile) || !Repeat(system,r,profile) || !OpenVrController.RoleContext(system,l.Role,l.Index) || !OpenVrController.RoleContext(system,r.Role,r.Index)) return pair;
            double completed=clock();pair.UnavailableReason="query_clock_invalid";
            if(!Finite(completed) || completed<started || completed-started>MaximumQuerySeconds) return pair;
            pair.Available=true;pair.UnavailableReason="";pair.Profile=profile;pair.Left=l;pair.Right=r;pair.StartedAt=started;pair.CompletedAt=completed;return pair;
        }
    }
}
