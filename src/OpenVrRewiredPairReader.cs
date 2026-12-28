using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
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
        static readonly uint ControllerStateSize=(uint)Marshal.SizeOf(typeof(VRControllerState_t));
        static readonly int[] ObservedExpected={2,3,3,0,0};
        static readonly int[] DeclaredExpected={2,3,0,0,0};
        [ThreadStatic] static StringBuilder textBuffer;
        static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        static bool Finite(float value) {return !Single.IsNaN(value) && !Single.IsInfinity(value);}
        static bool FiniteMatrix(HmdMatrix34_t m)
        {
            return Finite(m.m0) && Finite(m.m1) && Finite(m.m2) && Finite(m.m3) &&
                   Finite(m.m4) && Finite(m.m5) && Finite(m.m6) && Finite(m.m7) &&
                   Finite(m.m8) && Finite(m.m9) && Finite(m.m10) && Finite(m.m11);
        }
        static bool Context(CVRSystem system,ETrackedControllerRole role,uint index)
        {return index<OpenVR.k_unMaxTrackedDeviceCount && system.GetTrackedDeviceIndexForControllerRole(role)==index && system.GetTrackedDeviceClass(index)==ETrackedDeviceClass.Controller && system.GetControllerRoleForTrackedDeviceIndex(index)==role;}
        static bool Text(CVRSystem system,uint index,ETrackedDeviceProperty property,out string value)
        {
            value=null;var text=textBuffer??(textBuffer=new StringBuilder(257));text.Length=0;var error=ETrackedPropertyError.TrackedProp_Success;
            uint needed=system.GetStringTrackedDeviceProperty(index,property,text,257,ref error);
            if(error!=ETrackedPropertyError.TrackedProp_Success || needed==0 || needed>257 || text.Length==0 || text.Length>256) return false;
            value=text.ToString();return true;
        }
        static bool Metadata(CVRSystem system,uint index,bool declared)
        {
            int[] expected=declared?DeclaredExpected:ObservedExpected;bool valid=true;
            for(int i=0;i<5;++i)
            {
                var error=ETrackedPropertyError.TrackedProp_Success;
                int value=system.GetInt32TrackedDeviceProperty(index,(ETrackedDeviceProperty)((int)ETrackedDeviceProperty.Prop_Axis0Type_Int32+i),ref error);
                if(error!=ETrackedPropertyError.TrackedProp_Success || value!=expected[i]) valid=false;
            }
            return valid;
        }
        static bool Properties(CVRSystem system,ref RewiredHandSample hand,string profile)
        {
            string serial,model;bool a=Text(system,hand.Index,ETrackedDeviceProperty.Prop_SerialNumber_String,out serial);
            bool b=Text(system,hand.Index,ETrackedDeviceProperty.Prop_ModelNumber_String,out model);
            bool declared=PublicOwnedRewiredInput.IsDeclaredPair(profile);
            bool metadata=Metadata(system,hand.Index,declared);
            hand.Identity=serial;hand.Model=model;hand.Signature=metadata?(declared?DeclaredSignature:Signature):null;
            return a && b && MatchesProfile(profile,hand);
        }
        static bool Joint(CVRSystem system,ref RewiredHandSample hand,bool includeAim)
        {
            var state=new VRControllerState_t();var pose=new TrackedDevicePose_t();
            if(!system.GetControllerStateWithPose(ETrackingUniverseOrigin.TrackingUniverseStanding,hand.Index,ref state,ControllerStateSize,ref pose) || !pose.bDeviceIsConnected || !pose.bPoseIsValid) return false;
            if(!FiniteMatrix(pose.mDeviceToAbsoluteTracking)) return false;
            if(!Finite(state.rAxis0.x) || !Finite(state.rAxis0.y) || Math.Abs(state.rAxis0.x)>1 || Math.Abs(state.rAxis0.y)>1) return false;
            if(hand.Role==ETrackedControllerRole.RightHand && (!Finite(state.rAxis1.x) || state.rAxis1.x<0 || state.rAxis1.x>1)) return false;
            if(includeAim && pose.eTrackingResult==ETrackingResult.Running_OK) hand.Aim=StereoOptics.Pose(pose.mDeviceToAbsoluteTracking);
            hand.Forward=OpenVrLegacyPairReader.TrackedForward(pose);
            hand.Packet=state.unPacketNum;hand.Pressed=state.ulButtonPressed;hand.X=state.rAxis0.x;hand.Y=state.rAxis0.y;hand.Trigger=hand.Role==ETrackedControllerRole.RightHand?state.rAxis1.x:0;return true;
        }
        static bool Repeat(CVRSystem system,RewiredHandSample expected,string profile)
        {
            if(!Context(system,expected.Role,expected.Index)) return false;
            var fresh=expected;return Properties(system,ref fresh,profile) && fresh.Identity==expected.Identity && fresh.Model==expected.Model && fresh.Signature==expected.Signature && Context(system,expected.Role,expected.Index);
        }
        public static RewiredPairSample Read(CVRSystem system,Func<double> clock,string profile=PublicOwnedRewiredInput.FiveChannelProfile,bool includeAim=false)
        {
            var pair=new RewiredPairSample {UnavailableReason="runtime_unavailable"};if(system==null || clock==null) return pair;
            double started=clock();pair.UnavailableReason="query_clock_invalid";if(!Finite(started)) return pair;
            uint left=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand),right=system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            pair.UnavailableReason="initial_pair_context_unavailable";
            if(left==right || !Context(system,ETrackedControllerRole.LeftHand,left) || !Context(system,ETrackedControllerRole.RightHand,right)) return pair;
            var l=new RewiredHandSample {Index=left,Role=ETrackedControllerRole.LeftHand};var r=new RewiredHandSample {Index=right,Role=ETrackedControllerRole.RightHand};
            bool leftProperties=Properties(system,ref l,profile),rightProperties=Properties(system,ref r,profile);
            if(!Context(system,l.Role,l.Index) || !Context(system,r.Role,r.Index)) return pair;
            // Valid roles may poll once to prime emulated application properties. The
            // failed initial bracket still refuses this read, even after successful polls.
            pair.UnavailableReason="joint_pair_unavailable";if(!Joint(system,ref l,includeAim) || !Joint(system,ref r,includeAim)) return pair;
            pair.UnavailableReason="initial_pair_properties_unavailable";if(!leftProperties || !rightProperties) return pair;
            pair.UnavailableReason="pair_identity_ambiguous";if(l.Identity==r.Identity) return pair;
            pair.UnavailableReason="post_pair_properties_changed";if(!Repeat(system,l,profile) || !Repeat(system,r,profile)) return pair;
            // A left identity can change while the right properties are read. Repeat
            // both public property sets and finish with both role/class contexts.
            pair.UnavailableReason="final_pair_properties_changed";if(!Repeat(system,l,profile) || !Repeat(system,r,profile) || !Context(system,l.Role,l.Index) || !Context(system,r.Role,r.Index)) return pair;
            double completed=clock();pair.UnavailableReason="query_clock_invalid";
            if(!Finite(completed) || completed<started || completed-started>MaximumQuerySeconds) return pair;
            pair.Available=true;pair.UnavailableReason="";pair.Profile=profile;pair.Left=l;pair.Right=r;pair.StartedAt=started;pair.CompletedAt=completed;return pair;
        }
    }
}
