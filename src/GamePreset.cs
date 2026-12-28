using System;

namespace Ugevr
{
    // Explicit, session-only baselines. Never infer input consent from a file name.
    internal sealed class GamePreset
    {
        public const string EnvironmentKey = "UGEVR_GAME_PRESET";
        public const string QuickSettingsEnvironmentKey = "UGEVR_QUICK_SETTINGS";
        public const string FirewatchQuickSettingsEnvironmentKey = "UGEVR_FIREWATCH_QUICK_SETTINGS";

        public const string OuterQuickSettingsEnvironmentKey = "UGEVR_OUTER_WILDS_QUICK_SETTINGS";
        public const string AnalogOuter = "outer-wilds-v1";

        public static bool AllowsOuterQuickSettings(GamePreset preset, bool quickProfileAvailable)
        {
            return preset != null && quickProfileAvailable &&
                (preset.Name == AnalogOuter || preset.Name == RightConfirmOuter);
        }

        public static bool AllowsFirewatchQuickSettings(GamePreset preset, bool quickProfileAvailable)
        {
            return preset != null && preset.Firewatch && quickProfileAvailable;
        }
        public readonly string Name, SteamId, Executable, Sha256, Render, Scale, Units;
        public const string MenuFirewatch = "firewatch-observed-menu-v1";
        public const string PauseFirewatch = "firewatch-observed-pause-v1";
        public const string ObservedFirewatch = "firewatch-observed-v1";
        public const string RightConfirmOuter = "outer-wilds-right-confirm-v1";
        public bool RightConfirm { get { return Name == RightConfirmOuter; } }
        public bool ObservedHands { get { return Name == ObservedFirewatch || Name == PauseFirewatch || Name == MenuFirewatch; } }
        public bool Firewatch { get { return SteamId == "383870"; } }

        private GamePreset(string name, string steamId, string executable, string hash,
                           string render, string scale, string units)
        {
            Name = name;
            SteamId = steamId;
            Executable = executable;
            Sha256 = hash;
            Render = render;
            Scale = scale;
            Units = units;
        }

        public static GamePreset Parse(string name)
        {
            switch (name)
            {
                case MenuFirewatch:
                case PauseFirewatch:
                case ObservedFirewatch:
                case "firewatch-v1":
                    return new GamePreset(name, "383870", "Firewatch.exe",
                        "170aa58530cefbd07f24b1a10c95bb8cc1dde8cb36642627d1e4d976fa92d7c0",
                        RenderPreset.CopyEyeFov, "1.25", "1.25");
                case RightConfirmOuter:
                case AnalogOuter:
                    return new GamePreset(name, "753640", "OuterWilds.exe",
                        "622d709d1cc428f28526904219e4a9764850f012e9f859c4356f16f5ef9b0265",
                        RenderPreset.Flush, "0.75", "0.875");
                default:
                    throw new ArgumentException("Expected --game-preset firewatch-v1, firewatch-observed-v1, firewatch-observed-pause-v1, firewatch-observed-menu-v1, outer-wilds-v1 or outer-wilds-right-confirm-v1.");
            }
        }

        public void CheckTarget(string steamId, string executable, string hash)
        {
            if (steamId != SteamId || !String.Equals(Executable, executable, StringComparison.OrdinalIgnoreCase)
                || hash != Sha256)
                throw new ArgumentException("Game preset requires the tested " + Executable + " and --steam-app-id " + SteamId + ".");
        }
    }
}
