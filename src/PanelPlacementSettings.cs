using System;

namespace Ugevr
{
    public enum ControlledPanelPlacement { Fixed, HeadFollow, Wrist }

    public static class PanelPlacementSettings
    {
        // Wrist is an explicit host choice because that open requires a pose source.
        public static ControlledPanelPlacement ParseDefault(string value)
        {
            switch (value)
            {
                case "fixed": return ControlledPanelPlacement.Fixed;
                case "head-follow": return ControlledPanelPlacement.HeadFollow;
                default: throw new FormatException("Panel placement must be fixed or head-follow.");
            }
        }

        public static string FormatDefault(ControlledPanelPlacement placement)
        {
            switch (placement)
            {
                case ControlledPanelPlacement.Fixed: return "fixed";
                case ControlledPanelPlacement.HeadFollow: return "head-follow";
                default: throw new ArgumentOutOfRangeException("placement");
            }
        }
    }
}
