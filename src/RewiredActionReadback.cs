using System;
using System.Globalization;

namespace Ugevr
{
    public interface IRewiredActionReadback {RewiredActionReadback CaptureReadback();}
    // Fixed public API observations only. Null is unavailable, not a zero input value.
    public sealed class RewiredActionReadback
    {
        public bool? MapEnabled,ControllerEnabled,LastActiveMatchesOwned;
        public double? OwnedAxis0,OwnedAxis1,OwnedAxis2,PlayerAction31,PlayerAction32,PlayerAction36;
        public double? OwnedAxis3,OwnedAxis4,PlayerAction29,PlayerAction30,OwnedAxis5,PlayerAction23,OwnedAxis6,PlayerAction33;
        public double? OwnedAxis7,PlayerAction17,OwnedAxis8,PlayerAction18;
        public int ChannelCount=3;
        public uint FailedFields,NonfiniteFields;
        static string Scalar(bool? value) {return value.HasValue?value.Value.ToString().ToLowerInvariant():"unavailable";}
        static string Scalar(double? value) {return value.HasValue?value.Value.ToString("R",CultureInfo.InvariantCulture):"unavailable";}
        public string ToLog()
        {return "readbackStatus="+(FailedFields==0?"sampled":"partial_or_unavailable")+" readbackFailedFields="+FailedFields+" readbackNonfiniteFields="+NonfiniteFields+" ownedMapEnabled="+Scalar(MapEnabled)+" ownedControllerEnabled="+Scalar(ControllerEnabled)+" ownedRawAxis0="+Scalar(OwnedAxis0)+" ownedRawAxis1="+Scalar(OwnedAxis1)+" ownedRawAxis2="+Scalar(OwnedAxis2)+" systemRawLookX="+Scalar(PlayerAction31)+" systemRawLookY="+Scalar(PlayerAction32)+" systemRawContextUse="+Scalar(PlayerAction36)+" lastActiveMatchesOwned="+Scalar(LastActiveMatchesOwned)+(ChannelCount>=5?" channelCount="+ChannelCount+" ownedRawAxis3="+Scalar(OwnedAxis3)+" ownedRawAxis4="+Scalar(OwnedAxis4)+" systemRawMoveX="+Scalar(PlayerAction29)+" systemRawMoveY="+Scalar(PlayerAction30):"")+(ChannelCount>=6?" ownedRawAxis5="+Scalar(OwnedAxis5)+" systemRawConfirm="+Scalar(PlayerAction23):"")+(ChannelCount>=7?" ownedRawAxis6="+Scalar(OwnedAxis6)+" systemRawPause="+Scalar(PlayerAction33):"")+(ChannelCount==9?" ownedRawAxis7="+Scalar(OwnedAxis7)+" systemRawUiX="+Scalar(PlayerAction17)+" ownedRawAxis8="+Scalar(OwnedAxis8)+" systemRawUiY="+Scalar(PlayerAction18):"");}
    }
}
