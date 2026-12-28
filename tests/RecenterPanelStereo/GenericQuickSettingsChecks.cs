using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    readonly record struct ChatSession(string Directory);
    ChatSession resolved => new(directory);
    readonly bool gameplayGamepad = false;
    readonly NativeInputHostFixture nativeInputHost = new();
    readonly HudFixture overlaySettings = new();
    readonly OverlayPanelPlacement overlayPlacement = null;
    double unitsPerMeter = 1;
    bool retainGameTilt, exited;
    KeyCode? pressed;
    bool KeyPressed(KeyCode code, string name) => pressed == code;
    void SetEnabled(bool enabled) => exited = !enabled;
    void RequestShortcutRecenter() => poseCommands.RequestShortcut(now, false, true);

    void CheckGenericQuickSettings()
    {
        var camera = new Camera();
        Camera.allCameras = new[] { camera };
        pendingCamera = cameras.Select(camera);
        var head = new RigidPose(new Position(0, 0, 0), Orientation.Identity);
        var optics = new StereoOptics(system);
        void Step(KeyCode? key = null)
        {
            pressed = key;
            ++frameId;
            now += .01;
            ReadQuickSettingsInput();
            SamplePanel(head, ETrackingResult.Running_OK);
            if (panelSample.HasValue) CommitPanelSample(pendingCamera, head);
            DrawPanel(optics, head);
        }
        void Press(KeyCode key) { Step(key); Step(); }

        Step(KeyCode.F10);
        Check(!panel.Visible, "generic Quick Settings is opt-in");
        genericQuickSettings = true;
        Press(KeyCode.F10);
        Check(panel.Visible && panel.QuickSettingsRows.Length == 10 && panel.QuickSettingsRows[8] == "AGENT STUDIO CHAT",
            "F10 opens generic stereo Quick Settings without a game adapter");
        Press(KeyCode.Return);
        Check(origin.Initialized, "generic recenter uses the tracked pose");
        Press(KeyCode.DownArrow);
        Press(KeyCode.RightArrow);
        Check((float)unitsPerMeter == 1.1f, "generic world scale changes live");
        Press(KeyCode.DownArrow);
        Press(KeyCode.Return);
        Check(retainGameTilt, "generic comfort toggle changes live");
        for (int i = 0; i < 4; ++i) Press(KeyCode.DownArrow);
        Press(KeyCode.Return);
        Check(quickHudPlacement.Fixed, "generic HUD placement can switch to fixed");
        Press(KeyCode.DownArrow);
        Press(KeyCode.DownArrow);
        Press(KeyCode.DownArrow);
        Press(KeyCode.Return);
        Check(exited && !panel.Visible, "exit VR closes the panel and disables VR");

        Step();
        OpenVrLegacyPairReader.Pair = new LegacyPairSample
        {
            Available = true, Left = new LegacyHandSample { Pressed = QuickStickClick },
            Right = new LegacyHandSample { Pressed = QuickMenuButton }
        };
        Step();
        Check(!panel.Visible, "held chord requires a previously released pair");
        OpenVrLegacyPairReader.Pair = new LegacyPairSample { Available = true };
        Step();
        OpenVrLegacyPairReader.Pair = new LegacyPairSample
        {
            Available = true, Left = new LegacyHandSample { Pressed = QuickStickClick },
            Right = new LegacyHandSample { Pressed = QuickMenuButton }
        };
        Step();
        Step();
        Check(panel.Visible, "controller chord toggles once per press");
        OpenVrLegacyPairReader.Pair = default;
        ResetPanel();

        genericQuickSettings = false;
        GL.vertices.Clear();
        Press((KeyCode)292);
        var chatTexture = Material.last.Panel;
        Check(agentChatActive && panel.Visible && chatTexture.visible.Length == 1200 * 900 &&
            GL.vertices.Count == 16 && GL.vertices[0].target == eyes[0] && GL.vertices[4].target == eyes[1],
            "F11 draws Agent Studio to both eyes without enabling Quick Settings");
        int uploads = chatTexture.uploads;
        Step();
        Check(chatTexture.uploads == uploads, "stable chat reuses uploaded texture");
        readChatText = () => "physical keyboard";
        Step();
        readChatText = null;
        Check(agentChat.Draft == "physical keyboard" && chatTexture.uploads == uploads + 1, "inputString updates composer");
        Press(KeyCode.Escape);
        Check(!agentChatActive && !panel.Visible && chatTexture.destroyed && panelReader == null,
            "escape releases chat texture and input");
        genericQuickSettings = true;
        Press(KeyCode.F10);
        panel.QuickSettingsFocus = (int)QuickSetting.AgentChat;
        Press(KeyCode.Return);
        Check(agentChatActive && agentChat.Open && panel.Visible, "Quick Settings transitions to chat");
        Press((KeyCode)292);
        Check(!agentChatActive && !panel.Visible && !agentChat.Open, "F11 closes chat");
        for (int code = 32; code <= 126; ++code)
            Check(RecenterPanelTexture.Letters.Contains((char)code), "printable ASCII glyph " + code);
        Check(RecenterPanelTexture.Glyphs.Length == RecenterPanelTexture.Letters.Length * 7, "complete bitmap table");

        // The standalone OpenXR path has no OpenVR session/profile client.
        bool saved = false, recentered = false;
        saveQuickTracking = () => saved = true;
        recenterQuickTracking = pose => recentered = RecenterPanel.Valid(pose);
        void Navigate(QuickSetting row, ControlledPanelNavigation input)
        {
            panel.QuickSettingsFocus = (int)row;
            quickNavigationArmed = true;
            ApplyQuickSettings(new ControlledPanelPointer { Navigation = input, NavigationHeld = true }, head);
        }
        var before = unitsPerMeter;
        var tilt = retainGameTilt;
        Navigate(QuickSetting.WorldScale, ControlledPanelNavigation.Right);
        Navigate(QuickSetting.Tilt, ControlledPanelNavigation.Submit);
        Check(unitsPerMeter > before && tilt != retainGameTilt && !saved, "standalone tracking applies before save");
        Navigate(QuickSetting.Profiles, ControlledPanelNavigation.Submit);
        Navigate(QuickSetting.Recenter, ControlledPanelNavigation.Submit);
        Check(saved && recentered, "standalone save and recenter use the active tracking owner");
        saveQuickTracking = null;
        recenterQuickTracking = null;
    }
}

namespace UnityEngine
{
    enum KeyCode { F10, UpArrow, DownArrow, LeftArrow, RightArrow, Return, Escape }
}

namespace Ugevr
{
    sealed class NativeInputHostFixture
    {
        internal NativeInputLocomotionComfortController ComfortController => null;
    }

    sealed class HudFixture
    {
        internal double OverlayPlaneMeters = 2, OverlayWidthMeters = 1.8;
    }

    enum OverlayPanelFollow { HeadFollow, Fixed }
    sealed class OverlayPanelPlacement
    {
        internal OverlayPanelPlacement(OverlayPanelFollow follow) => Fixed = follow == OverlayPanelFollow.Fixed;
        internal bool Fixed { get; }
    }

    static class OpenVrLegacyPairReader
    {
        internal static LegacyPairSample Pair;
        internal static LegacyPairSample ReadSafely(CVRSystem system, bool requireTrigger) => Pair;
    }
}
