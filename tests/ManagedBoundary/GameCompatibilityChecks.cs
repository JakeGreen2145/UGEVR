using System;
using Ugevr;

static class GameCompatibilityChecks
{
    public static void Run(Action<bool,string> check)
    {
        foreach (var (name, profile) in new[] {
            ("firewatch-v1", PublicOwnedRewiredInput.ConfirmPairProfile),
            (GamePreset.ObservedFirewatch, PublicOwnedRewiredInput.ObservedConfirmPairProfile),
            (GamePreset.PauseFirewatch, PublicOwnedRewiredInput.ObservedPausePairProfile),
            (GamePreset.MenuFirewatch, PublicOwnedRewiredInput.ObservedMenuPairProfile),
            ("outer-wilds-v1", OuterGamepadCompatibilityProfile.AnalogName),
            (GamePreset.RightConfirmOuter, OuterGamepadCompatibilityProfile.RightConfirmName)
        })
        {
            var preset = GamePreset.Parse(name);
            var policy = new GameCompatibility(preset);
            bool fire = name.StartsWith("firewatch-", StringComparison.Ordinal);
            check(GamePreset.AllowsOuterQuickSettings(preset, true) == !fire &&
                  !GamePreset.AllowsOuterQuickSettings(preset, false) &&
                  GamePreset.AllowsFirewatchQuickSettings(preset, true) == fire &&
                  !GamePreset.AllowsFirewatchQuickSettings(preset, false), name + " Quick Settings route");
            check(policy.Preset == preset && policy.UsesRewired == fire && policy.InputProfile == profile &&
                  policy.InputConflict == (fire ? "refuse" : "prefer-owned"), name + " input");
            check(policy.LoadingCamera == (fire ? "LoadingCamera" : "") &&
                  policy.ConfirmCamera == (fire ? "Main Camera" : "") &&
                  policy.RootSelector == (fire ? "ActualCamera/PlayerCamera" : "") &&
                  policy.BodySelector == (fire ? "ActualCamera/henry/body/henryArmLeftRing1/HenryWeddingRing 1" : "") &&
                  policy.FullViewCanvas == (fire ? "" : "LoadManagerFadeCanvas"), name + " scene");
            check(GuardSupported(preset) == !fire, name + " cloud guard");
        }
        check(!GamePreset.AllowsOuterQuickSettings(null, true) && !GamePreset.AllowsFirewatchQuickSettings(null, true), "A stored profile alone does not enable Firewatch Quick Settings");
        check(!GuardSupported(null), "No cloud guard without explicit preset");
    }

    static bool GuardSupported(GamePreset preset)
    {
        try { GameCompatibility.RequireCloudGuardSupport(preset); return true; }
        catch (InvalidOperationException) { return false; }
    }
}
