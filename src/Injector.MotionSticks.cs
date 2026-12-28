using Ugevr;

public partial class Injector
{
    void BindMotionSticks(GamePreset game, GameplayRoute route)
    {
        if (this.motion.Controls && (route == GameplayRoute.Gamepad || route == GameplayRoute.Rewired))
        {
            var mapped = new MotionSticks(TransformOwnedAxes);
            if (route == GameplayRoute.Gamepad && gamepadBinding?.Dual != null)
                gamepadBinding.Dual.Motion = mapped;
            if (route == GameplayRoute.Rewired && rewiredFiveDiagnostic != null)
                rewiredFiveDiagnostic.Motion = mapped;
            return;
        }
        bool move = Config.Bind("Input", "MotionGripMove", false,
            "On a paired OpenVR game preset, hold left grip and tilt down to move forward. Turn the hand to strafe.").Value;
        bool look = Config.Bind("Input", "MotionGripLook", false,
            "On a paired OpenVR game preset, hold right grip and point away from the starting direction to drive look.").Value;
        float deadzone = Config.Bind("Input", "MotionDeadzoneDegrees", 4f,
            "Neutral radius around the direction at grip press, 1 to 15 degrees.").Value;
        float fullScale = Config.Bind("Input", "MotionFullScaleDegrees", 30f,
            "Tilt to reach maximum stick output, 10 to 60 degrees and greater than MotionDeadzoneDegrees.").Value;
        bool invert = Config.Bind("Input", "MotionInvertLookY", false,
            "Reverse vertical motion look without changing the physical stick.").Value;
        if (!move && !look) return;

        var motion = MotionSticks.Create(game, route, move, look, deadzone, fullScale, invert,
            () => panelReader != null, ReadNativeInputRouting().Enabled);
        if (motion == null)
        {
            Logger.LogWarning("Motion grip controls require disabled native fallback routing, a matching paired game preset and valid angle settings.");
            return;
        }
        if (route == GameplayRoute.Gamepad) gamepadBinding.Dual.Motion = motion;
        else rewiredFiveDiagnostic.Motion = motion;
        Logger.LogInfo("GAMEPLAY_INPUT gripMove=" + move + " gripLook=" + look + " preset=" + game.Name);
    }
}
