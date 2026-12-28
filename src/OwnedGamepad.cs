using System;

namespace Ugevr
{
    public enum OwnedGamepadButton {South,West}

    public struct OwnedPadState
    {
        public bool Added,Enabled,Current,ButtonDown;
        public double X,Y;
        public bool Neutral {get {return !ButtonDown && Math.Abs(X)<0.001 && Math.Abs(Y)<0.001;}}
    }
    public interface IOwnedGamepad
    {
        string UnavailableReason {get;}
        bool HasOwnedDevice {get;}
        bool NeedsCleanup {get;}
        void Add(bool preferOwned);
        OwnedPadState Read();
        void Queue(bool down,double x,double y);
        // Removes only the captured reference. Current restoration is conditional.
        void Remove();
        string CleanupStatus {get;}
    }

    public struct OwnedDualPadState
    {
        public OwnedPadState Pad;
        public double LookX,LookY,RightTrigger;
        public bool SouthDown,EastDown,StartDown;
        public bool Neutral {get {return !StartDown && RightTrigger==0 && !EastDown && !SouthDown && Pad.Neutral && Math.Abs(LookX)<.001 && Math.Abs(LookY)<.001;}}

        internal bool Matches(OwnedDualPadState other,double tolerance)
        {
            return Pad.ButtonDown==other.Pad.ButtonDown && SouthDown==other.SouthDown &&
                EastDown==other.EastDown && StartDown==other.StartDown &&
                Same(Pad.X,other.Pad.X,tolerance) && Same(Pad.Y,other.Pad.Y,tolerance) &&
                Same(LookX,other.LookX,tolerance) && Same(LookY,other.LookY,tolerance) &&
                Same(RightTrigger,other.RightTrigger,tolerance);
        }
        static bool Same(double a,double b,double tolerance) {return a==b || Math.Abs(a-b)<tolerance;}
    }
    public interface IOwnedDualGamepad : IOwnedGamepad
    {
        bool CleanupConfirmed {get;}
        OwnedDualPadState ReadDual();
        void QueueDual(bool down,double moveX,double moveY,double lookX,double lookY,bool south=false,bool east=false,double rightTrigger=0,bool pause=false);
    }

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
}
