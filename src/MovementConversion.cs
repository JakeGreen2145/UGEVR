using System;

namespace Ugevr
{
    internal enum MovementReference { Game, Head, LeftHand, RightHand }
    internal enum StickContext { Unknown, Gameplay, Menu }

    // A trusted game adaptation must resolve the recipient of this owned feed
    // and sample all headings in one common yaw basis for this input tick.
    internal struct MovementSample
    {
        internal object Recipient { get; set; }
        internal bool IsLocal { get; set; }
        internal StickContext Context { get; set; }
        internal ulong Generation { get; set; }
        internal double Tick { get; set; }
        internal double? Body { get; set; }
        internal double? Head { get; set; }
        internal double? LeftHand { get; set; }
        internal double? RightHand { get; set; }
    }

    internal sealed class MovementConversion
    {
        readonly object localPlayer;
        readonly MovementReference reference;
        readonly Func<MovementSample> read;

        internal MovementConversion(object localPlayer,MovementReference reference,Func<MovementSample> read)
        {
            if(localPlayer==null || read==null) throw new ArgumentException("A local player and current movement source are required.");
            this.localPlayer=localPlayer;
            this.reference=reference;
            this.read=read;
        }

        static bool Heading(double? degrees)
        {
            return degrees.HasValue && Math.Abs(degrees.Value)<=360;
        }

        internal void Apply(ulong generation,double now,ref double x,ref double y)
        {
            if(reference==MovementReference.Game || (x==0 && y==0)) return;
            double right=x,forward=y;
            x=y=0; // Release held movement on loss of authority or tracking.
            MovementSample sample;
            try {sample=read();}
            catch(Exception) {return;}
            if(!sample.IsLocal || !Object.ReferenceEquals(sample.Recipient,localPlayer) ||
                sample.Generation!=generation || sample.Tick!=now) return;
            if(sample.Context==StickContext.Menu)
            {
                x=right;
                y=forward;
                return;
            }
            if(sample.Context!=StickContext.Gameplay || !Heading(sample.Body)) return;
            double? heading;
            switch(reference)
            {
                case MovementReference.Head: heading=sample.Head; break;
                case MovementReference.LeftHand: heading=sample.LeftHand; break;
                case MovementReference.RightHand: heading=sample.RightHand; break;
                default: return;
            }
            if(!Heading(heading)) return;
            // Positive yaw turns forward toward the right. Clamp roundoff at full deflection.
            double angle=(heading.Value-sample.Body.Value)*(Math.PI/180);
            double c=Math.Cos(angle),s=Math.Sin(angle);
            x=Math.Max(-1,Math.Min(1,right*c+forward*s));
            y=Math.Max(-1,Math.Min(1,forward*c-right*s));
        }
    }
}
