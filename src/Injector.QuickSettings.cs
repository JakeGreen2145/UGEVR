using System;
using System.Globalization;
using System.Threading;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    const ulong QuickStickClick = 1UL << (int)EVRButtonId.k_EButton_Axis0;
    const ulong QuickMenuButton = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
    bool genericQuickSettings, genericPanelOpen, quickChordArmed, quickControllerHeld, exitFromQuickSettings;
    ControlledPanelNavigation quickKeyboard, quickController;
    OverlayPanelPlacement quickHudPlacement;

    void ReadQuickSettingsInput()
    {
        if (exitFromQuickSettings)
        {
            exitFromQuickSettings = false;
            SetEnabled(false);
        }
        if (ReadOpenVrAgentChat()) return;
        if (!genericQuickSettings || !PanelEligible())
        {
            quickChordArmed = false;
            quickKeyboard = ControlledPanelNavigation.None;
            return;
        }
        var pair = HasActiveInput || gameplayGamepad
            ? default(LegacyPairSample) : OpenVrLegacyPairReader.ReadSafely(system, requireTrigger: true);
        bool toggle = KeyPressed(KeyCode.F10, "f10");
        quickController = ControlledPanelNavigation.None;
        quickControllerHeld = false;
        if (pair.Available)
        {
            bool left = (pair.Left.Pressed & QuickStickClick) != 0;
            bool right = (pair.Right.Pressed & QuickMenuButton) != 0;
            toggle |= ReadQuickController(left, right, pair.Right.X, pair.Right.Y, pair.Right.Trigger);
        }
        else quickChordArmed = false;

        if (toggle)
        {
            quickKeyboard = ControlledPanelNavigation.None;
            if (genericPanelOpen) ResetPanel();
            else if (panelMenu == null && RecenterPanelStereo.Supported &&
                OpenPanel(ReadQuickSettingsPointer, session.AppliedPanelPlacement, 1, 1, Thread.CurrentThread))
            {
                genericPanelOpen = menuPanelOpen = panelNavigation = true;
                quickNavigationArmed = false;
            }
            return;
        }
        if (!genericPanelOpen) return;
        ReadQuickKeyboard();
    }

    bool ReadQuickController(bool left, bool right, double x, double y, double trigger)
    {
        bool toggle = false;
        if (!left && !right) quickChordArmed = true;
        if (left && right && quickChordArmed)
        {
            quickChordArmed = false;
            toggle = true;
        }
        quickControllerHeld = left || right || trigger > .2 ||
            Math.Abs(x) > .3 || Math.Abs(y) > .3;
        if (!left && !right)
        {
            if (trigger >= .65) quickController = ControlledPanelNavigation.Submit;
            else if (Math.Abs(x) >= .7 && Math.Abs(y) <= .3)
                quickController = x > 0 ? ControlledPanelNavigation.Right : ControlledPanelNavigation.Left;
            else if (Math.Abs(y) >= .7 && Math.Abs(x) <= .3)
                quickController = y > 0 ? ControlledPanelNavigation.Up : ControlledPanelNavigation.Down;
        }
        return toggle;
    }

    void ReadQuickKeyboard()
    {
        if (KeyPressed(KeyCode.UpArrow, "up")) quickKeyboard = ControlledPanelNavigation.Up;
        else if (KeyPressed(KeyCode.DownArrow, "down")) quickKeyboard = ControlledPanelNavigation.Down;
        else if (KeyPressed(KeyCode.LeftArrow, "left")) quickKeyboard = ControlledPanelNavigation.Left;
        else if (KeyPressed(KeyCode.RightArrow, "right")) quickKeyboard = ControlledPanelNavigation.Right;
        else if (KeyPressed(KeyCode.Return, "return")) quickKeyboard = ControlledPanelNavigation.Submit;
        else if (KeyPressed(KeyCode.Escape, "escape")) quickKeyboard = ControlledPanelNavigation.Back;
    }

    ControlledPanelPointer ReadQuickSettingsPointer(ulong currentGeneration, ulong frame, RigidPose head)
    {
        var keyboard = quickKeyboard;
        quickKeyboard = ControlledPanelNavigation.None;
        return new ControlledPanelPointer
        {
            Generation = currentGeneration, Frame = frame, Source = 1, OriginEpoch = 1, Exclusive = true,
            Navigation = keyboard != ControlledPanelNavigation.None ? keyboard : quickController,
            NavigationHeld = keyboard != ControlledPanelNavigation.None || quickControllerHeld
        };
    }

    enum QuickSetting { Recenter, WorldScale, Tilt, Turning, HudDistance, HudWidth, HudPlacement, Profiles, AgentChat, Exit }
    bool quickNavigationArmed;
    NativeInputLocomotionComfortController QuickComfort =>
        HasActiveInput ? nativeInputHost.ComfortController : null;

    Action saveQuickTracking = null;
    Action<RigidPose> recenterQuickTracking = null;

    void RefreshQuickSettings()
    {
        var comfort = QuickComfort;
        panel.QuickSettingsRows = new[]
        {
            "RECENTER VIEW",
            "WORLD UNITS/M  " + unitsPerMeter.ToString("G4", CultureInfo.InvariantCulture),
            "GAME TILT  " + (retainGameTilt ? "KEEP" : "LEVEL"),
            "TURNING  " + (comfort == null ? "GAME CONTROLLED" : comfort.TurnMode.ToString().ToUpperInvariant()),
            "HUD DISTANCE  " + overlaySettings.OverlayPlaneMeters.ToString("0.00", CultureInfo.InvariantCulture) + " M",
            "HUD WIDTH  " + overlaySettings.OverlayWidthMeters.ToString("0.00", CultureInfo.InvariantCulture) + " M",
            "HUD PLACEMENT  " + ((quickHudPlacement ?? overlayPlacement)?.Fixed == true ? "FIXED" : "HEAD FOLLOW"),
            saveQuickTracking != null ? "SAVE TRACKING SETTINGS" :
                session.QuickProfiles == null ? "PROFILES  UNAVAILABLE" : "REVIEW / APPLY / SAVE PROFILE",
            "AGENT STUDIO CHAT",
            "EXIT VR"
        };
    }

    void ApplyQuickSettings(ControlledPanelPointer pointer, RigidPose head)
    {
        if (!pointer.NavigationHeld) quickNavigationArmed = true;
        var input = pointer.Navigation;
        if (!quickNavigationArmed || input == ControlledPanelNavigation.None) return;
        quickNavigationArmed = false;
        if (input == ControlledPanelNavigation.Back) { ResetPanel(); return; }
        if (input == ControlledPanelNavigation.Up || input == ControlledPanelNavigation.Down)
        {
            panel.QuickSettingsFocus = Math.Max(0, Math.Min((int)QuickSetting.Exit,
                panel.QuickSettingsFocus + (input == ControlledPanelNavigation.Up ? -1 : 1)));
            return;
        }
        bool submit = input == ControlledPanelNavigation.Submit;
        bool more = input != ControlledPanelNavigation.Left;
        float? units = null;
        bool? tilt = null;
        switch ((QuickSetting)panel.QuickSettingsFocus)
        {
            case QuickSetting.Recenter:
                if (submit && recenterQuickTracking != null) recenterQuickTracking(head);
                else if (submit) { RequestShortcutRecenter(); ApplyPoseShortcut(head, true); }
                break;
            case QuickSetting.WorldScale:
                units = (float)Math.Max(float.Epsilon, Math.Min(float.MaxValue,
                    more ? unitsPerMeter * 1.1 : unitsPerMeter / 1.1));
                break;
            case QuickSetting.Tilt:
                tilt = !retainGameTilt;
                break;
            case QuickSetting.Turning:
                var comfort = QuickComfort;
                if (comfort != null)
                    comfort.TurnMode = (NativeInputTurnMode)(((int)comfort.TurnMode + (more ? 1 : 2)) % 3);
                break;
            case QuickSetting.HudDistance:
                overlaySettings.OverlayPlaneMeters = Math.Max(.25, Math.Min(5, overlaySettings.OverlayPlaneMeters + (more ? .1 : -.1)));
                break;
            case QuickSetting.HudWidth:
                overlaySettings.OverlayWidthMeters = Math.Max(.25, Math.Min(5, overlaySettings.OverlayWidthMeters + (more ? .1 : -.1)));
                break;
            case QuickSetting.HudPlacement:
                bool fixedHud = (quickHudPlacement ?? overlayPlacement)?.Fixed == true;
                quickHudPlacement = new OverlayPanelPlacement(fixedHud ? OverlayPanelFollow.HeadFollow : OverlayPanelFollow.Fixed);
                break;
            case QuickSetting.Profiles:
                if (submit && saveQuickTracking != null) saveQuickTracking();
                else if (submit && session.QuickProfiles != null)
                {
                    panel.OpenQuickSettingsProfile(panelTime, poseCommands);
                    session.QuickProfiles.Send("review");
                    return;
                }
                break;
            case QuickSetting.AgentChat:
                if (submit && EnsureAgentChat())
                {
                    agentChat.SetOpen(true);
                    ActivateAgentChat(head);
                    return;
                }
                break;
            case QuickSetting.Exit:
                if (submit)
                {
                    ResetPanel();
                    exitFromQuickSettings = true;
                    return;
                }
                break;
        }
        if (units.HasValue || tilt.HasValue)
        {
            if (saveQuickTracking != null)
            {
                if (units.HasValue) unitsPerMeter = units.Value;
                if (tilt.HasValue) retainGameTilt = tilt.Value;
            }
            else
            {
                session.ApplyQuickTracking(units, tilt, ref unitsPerMeter, ref retainGameTilt);
                Publish(true);
            }
        }
        RefreshQuickSettings();
    }
}
