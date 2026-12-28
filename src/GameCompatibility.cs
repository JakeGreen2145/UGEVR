using System;

namespace Ugevr
{
    // Resolved only after an explicit, validated launch preset. The controller
    // shares GamePreset but does not depend on Unity or the input adapters.
    internal sealed class GameCompatibility
    {
        public readonly GamePreset Preset;
        public bool UsesRewired { get { return Preset.Firewatch; } }
        public readonly string InputProfile, InputConflict;
        public readonly string LoadingCamera, ConfirmCamera, BodySelector, FullViewCanvas, RootSelector;

        public GameCompatibility(GamePreset preset)
        {
            Preset = preset;
            if (UsesRewired)
            {
                InputProfile = preset.Name == GamePreset.MenuFirewatch ? PublicOwnedRewiredInput.ObservedMenuPairProfile :
                    preset.Name == GamePreset.PauseFirewatch ? PublicOwnedRewiredInput.ObservedPausePairProfile :
                    preset.ObservedHands ? PublicOwnedRewiredInput.ObservedConfirmPairProfile :
                    PublicOwnedRewiredInput.ConfirmPairProfile;
                InputConflict = "refuse";
                LoadingCamera = "LoadingCamera";
                ConfirmCamera = "Main Camera";
                BodySelector = "ActualCamera/henry/body/henryArmLeftRing1/HenryWeddingRing 1";
                RootSelector = "ActualCamera/PlayerCamera";
                FullViewCanvas = "";
            }
            else
            {
                InputProfile = preset.RightConfirm ? OuterGamepadCompatibilityProfile.RightConfirmName :
                    OuterGamepadCompatibilityProfile.AnalogName;
                InputConflict = "prefer-owned";
                LoadingCamera = ConfirmCamera = BodySelector = RootSelector = "";
                FullViewCanvas = "LoadManagerFadeCanvas";
            }
        }

        public static void RequireCloudGuardSupport(GamePreset preset)
        {
            if (preset == null || preset.Firewatch)
                throw new InvalidOperationException("Cloud guard requires an Outer Wilds session preset.");
        }
    }
}
