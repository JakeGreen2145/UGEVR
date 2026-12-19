using System;
using System.Reflection;
using Valve.VR;

namespace Ugevr
{
    public enum OwnedGamepadButton {South,West}
    public static class OuterGamepadCompatibilityProfile
    {
        public const string Name="outer-1.4.1-right-a-south-axis0-leftstick-v1";
        public const string WakeName="outer-1.4.1-right-a-west-axis0-leftstick-v1";
        public const string TrackpadName="outer-1.4.1-right-a-west-trackpad0-leftstick-v1";
        public const string ButtonOnlyWakeName="outer-1.4.1-deckardmp-right-a-west-button-only-v1";
        public const string ObservedAxis0Name="outer-1.4.1-deckardmp-right-a-west-observed-axis0-leftstick-v1";
        public const string DualName="outer-1.4.1-dual-hand-a-west-sticks-v1";
        public const string TriggerInteractName="outer-1.4.1-dual-hand-right-trigger-west-sticks-v1";
        public const string RightConfirmName="outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1";
        public const string AnalogName="outer-1.4.1-dual-hand-left-a-south-right-trigger-analog-v1";
        public const string DualTriggersName="outer-1.4.1-dual-hand-a-west-triggers-south-east-sticks-v1";
        public const string DualConfirmName="outer-1.4.1-dual-hand-a-west-trigger-south-sticks-v1";
        public const string DualCancelName="outer-1.4.1-dual-hand-a-west-b-east-sticks-v1";
        public static bool SupportsDualCancel(string profile) {return profile==DualCancelName;}
        public static LegacyCancelPairSample ReadDualCancelSafely(CVRSystem system,string profile)
        {return SupportsDualCancel(profile)?OuterDualCancelSource.ReadSafely(system):new LegacyCancelPairSample {Pair=new LegacyPairSample {UnavailableReason="game_profile_unavailable"}};}
        public static IOwnedDualCancelGamepad CreateDualCancel(string profile)
        {
            if(!SupportsDualCancel(profile))return (IOwnedDualCancelGamepad)PublicOwnedGamepad.Unavailable("game_profile_unavailable");
            foreach(Assembly a in AppDomain.CurrentDomain.GetAssemblies())if(a.GetName().Name=="Assembly-CSharp")
            {
                if(a.ManifestModule.ModuleVersionId!=ExpectedGameModule)return (IOwnedDualCancelGamepad)PublicOwnedGamepad.Unavailable("game_compatibility_identity_mismatch");
                return PublicOwnedGamepad.CreateDualCancel(LayoutPrefix);
            }
            return (IOwnedDualCancelGamepad)PublicOwnedGamepad.Unavailable("game_compatibility_not_loaded");
        }
        public const string ButtonOnlySerial="frame_testbench_right";
        public const string ButtonOnlyModel="Deckard MP";
        public static LegacyRightSample ReadSafely(CVRSystem system,string profile)
        {
            try {return Read(system,profile);}
            catch(Exception error) {return new LegacyRightSample {UnavailableReason="reader_exception:"+error.GetType().FullName};}
        }
        public static LegacyRightSample Read(CVRSystem system,string profile)
        {
            if(profile==ObservedAxis0Name) return OpenVrLegacyRightReader.ReadObservedTransportAxis0(system,ButtonOnlySerial,ButtonOnlyModel);
            if(profile==ButtonOnlyWakeName) return OpenVrLegacyRightReader.ReadButtonOnly(system,ButtonOnlySerial,ButtonOnlyModel);
            if(profile==TrackpadName) return OpenVrLegacyRightReader.ReadTrackpad(system);
            if(profile==Name || profile==WakeName) return OpenVrLegacyRightReader.Read(system);
            return new LegacyRightSample {UnavailableReason="game_profile_unavailable"};
        }
        public static bool Supports(string profile) {return profile==Name || profile==WakeName || profile==TrackpadName || profile==ButtonOnlyWakeName || profile==ObservedAxis0Name;}
        internal static bool UsesAnalog(string profile) {return profile==AnalogName || profile==RightConfirmName;}
        internal static bool UsesCancel(string profile) {return profile==DualTriggersName || UsesAnalog(profile);}
        internal static bool UsesConfirm(string profile) {return profile==DualConfirmName || UsesCancel(profile);}
        internal static bool UsesTriggerInteract(string profile) {return profile==TriggerInteractName;}
        internal static bool SupportsGameplayDual(string profile) {return profile==DualName || UsesConfirm(profile);}
        public static bool SupportsDual(string profile) {return SupportsGameplayDual(profile) || UsesTriggerInteract(profile);}
        public static LegacyPairSample ReadDualSafely(CVRSystem system,string profile)
        {
            if(UsesTriggerInteract(profile)) return OpenVrLegacyPairReader.ReadTriggerInteractSafely(system);
            return SupportsDual(profile)?OpenVrLegacyPairReader.ReadSafely(system,UsesConfirm(profile),UsesCancel(profile)):new LegacyPairSample {UnavailableReason="game_profile_unavailable"};
        }
        public static IOwnedDualGamepad CreateDual(string profile)
        {
            if(!SupportsDual(profile)) return (IOwnedDualGamepad)PublicOwnedGamepad.Unavailable("game_profile_unavailable");
            foreach(Assembly a in AppDomain.CurrentDomain.GetAssemblies()) if(a.GetName().Name=="Assembly-CSharp")
            {
                if(a.ManifestModule.ModuleVersionId!=ExpectedGameModule) return (IOwnedDualGamepad)PublicOwnedGamepad.Unavailable("game_compatibility_identity_mismatch");
                return PublicOwnedGamepad.CreateDual(LayoutPrefix,OwnedGamepadButton.West,UsesConfirm(profile),UsesCancel(profile),UsesAnalog(profile),profile==RightConfirmName);
            }
            return (IOwnedDualGamepad)PublicOwnedGamepad.Unavailable("game_compatibility_not_loaded");
        }
        public static OwnedGamepadButton ButtonFor(string profile)
        {
            if(profile==Name) return OwnedGamepadButton.South;
            if(Supports(profile)) return OwnedGamepadButton.West;
            throw new ArgumentException("Select an explicit supported gamepad profile.");
        }
        public const string LayoutPrefix="XInputControllerWindowsUGEVR_";
        static readonly Guid ExpectedGameModule=new Guid("995fa289-c662-4f44-9176-33f00ebf2052");
        public static IOwnedGamepad Create(string profile)
        {
            if(!Supports(profile)) return PublicOwnedGamepad.Unavailable("game_profile_unavailable");
            foreach(Assembly a in AppDomain.CurrentDomain.GetAssemblies()) if(a.GetName().Name=="Assembly-CSharp")
            {
                if(a.ManifestModule.ModuleVersionId!=ExpectedGameModule) return PublicOwnedGamepad.Unavailable("game_compatibility_identity_mismatch");
                return PublicOwnedGamepad.Create(LayoutPrefix,ButtonFor(profile));
            }
            return PublicOwnedGamepad.Unavailable("game_compatibility_not_loaded");
        }
    }
}
