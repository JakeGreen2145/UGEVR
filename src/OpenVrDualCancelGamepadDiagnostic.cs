using System;

namespace Ugevr
{
    public struct OwnedDualCancelPadState
    {
        public OwnedDualPadState Dual;
        public bool EastDown;
        public bool Neutral {get {return !EastDown && Dual.Neutral;}}
    }
    public interface IOwnedDualCancelGamepad : IOwnedDualGamepad
    {
        OwnedDualCancelPadState ReadCancel();
        void QueueCancel(bool west,bool east,double moveX,double moveY,double lookX,double lookY);
    }
    public sealed class OpenVrDualCancelGamepadDiagnostic : OwnedGamepadSession
    {
        readonly Func<IOwnedDualCancelGamepad> factory;
        LegacyPairSample source;
        public const int RequiredNeutralReads=3;

        public OpenVrDualCancelGamepadDiagnostic(Func<IOwnedDualCancelGamepad> factory,double seconds,double deadzone,string conflictPolicy)
            : base(factory,seconds,deadzone,conflictPolicy)
        {
            if(deadzone>.8) throw new ArgumentOutOfRangeException("deadzone");
            this.factory=factory;
        }

        internal override IOwnedGamepad CreatePad() {return factory();}
        internal override OwnedDualPadState ReadState()
        {
            var state=((IOwnedDualCancelGamepad)pad).ReadCancel();
            state.Dual.EastDown |= state.EastDown;
            return state.Dual;
        }
        internal override void WriteState(OwnedDualPadState state)
        {
            ((IOwnedDualCancelGamepad)pad).QueueCancel(state.Pad.ButtonDown,state.EastDown,
                state.Pad.X,state.Pad.Y,state.LookX,state.LookY);
        }

        public void Tick(bool enabled,bool focused,ulong runtimeGeneration,LegacyCancelPairSample input,double now)
        {
            if(!BeginTick(now,resetOnInvalid:true) || !CanSample(enabled,focused,runtimeGeneration,now)) return;
            var pair=input.Pair;
            // The cancel route pins both models and axis signatures on every read.
            if(!pair.ValidSticks() || input.LeftModel!=OuterDualCancelSource.LeftModel ||
                input.RightModel!=OuterDualCancelSource.RightModel || input.LeftSignature!=OuterDualCancelSource.Signature ||
                input.RightSignature!=OuterDualCancelSource.Signature)
            {
                if(started) End("cancel_pair_unavailable:"+(pair.UnavailableReason ?? "validation_failed"),now,false);
                else {Reason=pair.UnavailableReason ?? "cancel_pair_invalid";ResetAdmission();}
                return;
            }
            if(!started)
            {
                if(!AdmitPair(pair,runtimeGeneration,pair.Neutral(deadzone,deadzone),requirePacketOrder:true)) return;
                source=pair;
                try {Open(runtimeGeneration,now);}
                catch {End("public_device_creation_failed",now,true);}
                return;
            }
            if(!source.Matches(pair)) {End("hand_identity_or_context_changed",now,false);return;}
            if(pair.RegressedFrom(source)) {End("hand_packet_regressed",now,false);return;}
            source=pair;
            try
            {
                if(!Observe(now)) return;
                var state=OwnedDualPadState.FromSticks(pair.Left.Stick(deadzone),pair.Right.Stick(deadzone));
                state.Pad.ButtonDown=(pair.Right.Pressed&OuterDualCancelSource.WestPressedMask)!=0;
                state.EastDown=(pair.Right.Pressed&OuterDualCancelSource.EastPressedMask)!=0;
                Send(state);
            }
            catch {End("public_queue_or_read_failed",now,true);}
        }

        public override void Pause(string reason,double now)
        {
            if(Started) End(reason,now,false);
            else base.Pause(reason,now);
        }
    }
}
