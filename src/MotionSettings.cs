using System;
using System.Globalization;

namespace Ugevr
{
    // Validated settings shared by the profile reader and the net35 injector.
    internal sealed class MotionSettings
    {
        internal const string Prefix = "UGEVR_MOTION_";
        internal static readonly string[] Keys = {
            "Aim", "AimTarget", "Movement", "MoveSpeed", "Turn", "SnapDegrees",
            "SmoothDegreesPerSecond", "Haptics", "Roomscale", "BlockingLayers",
            "AutoHeldAttachment", "VisibleSurfaceSnapping", "HandBumpInteraction", "HandBumpHaptics", "HandBumpAction"
        };

        internal readonly string Aim, AimTarget, Movement, Turn, HapticsMode;
        internal readonly float MoveSpeed, SnapDegrees, SmoothDegreesPerSecond;
        internal readonly bool Haptics, Roomscale, AutomaticTurn;
        internal readonly bool AutoHeldAttachment, VisibleSurfaceSnapping, HandBumpInteraction, HandBumpHaptics;
        internal readonly string HandBumpAction;
        internal readonly int BlockingLayers;
        internal bool Controls { get { return Aim != "off" || Movement != "off" || Turn != "off" || Haptics; } }
        internal bool Enabled { get { return Controls || Roomscale; } }
        internal bool Left { get { return Aim == "left" || Aim == "two-left"; } }
        internal bool TwoHanded { get { return Aim == "two-left" || Aim == "two-right"; } }

        internal MotionSettings(Func<string, string, string> read)
        {
            Aim = Validate("Aim", read("Aim", "auto"));
            AimTarget = Validate("AimTarget", read("AimTarget", "adapter"));
            Movement = Validate("Movement", read("Movement", "auto"));
            MoveSpeed = Number("MoveSpeed", read("MoveSpeed", "0"));
            Turn = Validate("Turn", read("Turn", "auto"));
            AutomaticTurn = Turn == "auto";
            SnapDegrees = Number("SnapDegrees", read("SnapDegrees", "30"));
            SmoothDegreesPerSecond = Number("SmoothDegreesPerSecond", read("SmoothDegreesPerSecond", "120"));
            HapticsMode = Validate("Haptics", read("Haptics", "auto"));
            Haptics = HapticsMode == "true";
            AutoHeldAttachment = Validate("AutoHeldAttachment", read("AutoHeldAttachment", "true")) == "true";
            VisibleSurfaceSnapping = Validate("VisibleSurfaceSnapping", read("VisibleSurfaceSnapping", "true")) == "true";
            HandBumpInteraction = Validate("HandBumpInteraction", read("HandBumpInteraction", "true")) == "true";
            HandBumpHaptics = Validate("HandBumpHaptics", read("HandBumpHaptics", "true")) == "true";
            HandBumpAction = Validate("HandBumpAction", read("HandBumpAction", "off"));
            Roomscale = Validate("Roomscale", read("Roomscale", "false")) == "true";
            BlockingLayers = int.Parse(Validate("BlockingLayers", read("BlockingLayers", "0")), CultureInfo.InvariantCulture);
        }

        internal MotionSettings(MotionSettings current, string movement, string turn, float snap, float smooth)
        {
            Aim = current.Aim;
            AimTarget = current.AimTarget;
            Movement = movement;
            MoveSpeed = current.MoveSpeed;
            Turn = turn;
            AutomaticTurn = current.AutomaticTurn;
            SnapDegrees = snap;
            SmoothDegreesPerSecond = smooth;
            HapticsMode = current.HapticsMode;
            Haptics = current.Haptics;
            AutoHeldAttachment = current.AutoHeldAttachment;
            VisibleSurfaceSnapping = current.VisibleSurfaceSnapping;
            HandBumpInteraction = current.HandBumpInteraction;
            HandBumpHaptics = current.HandBumpHaptics;
            HandBumpAction = current.HandBumpAction;
            Roomscale = current.Roomscale;
            BlockingLayers = current.BlockingLayers;
        }

        // Build both variants once. Auto movement leaves the game's stick route
        // intact and never opts into CharacterController.Move.
        internal MotionSettings(MotionSettings current, bool tracked)
            : this(current, current.Movement == "auto" ? "off" : current.Movement,
                current.Turn == "auto" ? (tracked ? "snap" : "off") : current.Turn,
                current.SnapDegrees, current.SmoothDegreesPerSecond)
        {
            if (Aim == "auto") Aim = tracked ? "right" : "off";
            if (HapticsMode == "auto") Haptics = tracked;
        }

        static float Number(string key, string value)
        {
            return float.Parse(Validate(key, value), CultureInfo.InvariantCulture);
        }

        internal static string Validate(string key, string value)
        {
            if (value == "auto" && (key == "Aim" || key == "Movement" || key == "Turn" || key == "Haptics"))
                return value;
            switch (key)
            {
                case "Aim":
                    if (value == "off" || value == "left" || value == "right" ||
                        value == "two-left" || value == "two-right") return value;
                    break;
                case "AimTarget":
                    // A direct path below the selected camera. Never search a scene by name.
                    if (value.Length == 0 || value.Length > 160 || value.Trim() != value) break;
                    foreach (char c in value)
                        if (!char.IsLetterOrDigit(c) && " _-/().".IndexOf(c) < 0) throw Invalid(key);
                    foreach (string part in value.Split('/'))
                        if (part.Length == 0 || part == "." || part == "..") throw Invalid(key);
                    return value;
                case "Movement":
                    if (value == "off" || value == "body" || value == "head" ||
                        value == "left" || value == "right") return value;
                    break;
                case "Turn":
                    if (value == "off" || value == "smooth" || value == "snap") return value;
                    break;
                case "HandBumpAction":
                    if (value == "off" || value == "trigger" || value == "grip" || value == "bump") return value;
                    break;
                case "AutoHeldAttachment":
                case "VisibleSurfaceSnapping":
                case "HandBumpInteraction":
                case "HandBumpHaptics":
                case "Haptics":
                case "Roomscale":
                    bool flag;
                    if (bool.TryParse(value, out flag)) return flag ? "true" : "false";
                    break;
                case "BlockingLayers":
                    int mask;
                    if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out mask))
                        return mask.ToString(CultureInfo.InvariantCulture);
                    break;
                case "MoveSpeed":
                case "SnapDegrees":
                case "SmoothDegreesPerSecond":
                    float min = key == "MoveSpeed" ? 0 : key == "SnapDegrees" ? 5 : 15;
                    float max = key == "MoveSpeed" ? 6 : key == "SnapDegrees" ? 90 : 360;
                    float number;
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                        && number >= min && number <= max) return number.ToString("R", CultureInfo.InvariantCulture);
                    break;
            }
            throw Invalid(key);
        }

        static FormatException Invalid(string key) { return new FormatException("Invalid Motion." + key); }
    }
}
