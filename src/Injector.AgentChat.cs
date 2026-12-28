using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    AgentChatOverlay agentChat;
    bool agentChatActive;
    Func<string> readChatText;

    bool EnsureAgentChat()
    {
        if (agentChat != null) return true;
        if (string.IsNullOrEmpty(resolved.Directory)) return false;
        agentChat = new AgentChatOverlay(resolved.Directory);
        // Legacy input is optional in Unity players using only the new input system.
        var input = Type.GetType("UnityEngine.Input, UnityEngine.InputLegacyModule", false) ??
            Type.GetType("UnityEngine.Input, UnityEngine.InputModule", false) ??
            Type.GetType("UnityEngine.Input, UnityEngine", false);
        var getter = input?.GetProperty("inputString")?.GetGetMethod();
        if (getter != null) readChatText = Delegate.CreateDelegate(typeof(Func<string>), getter, false) as Func<string>;
        return true;
    }

    void ActivateAgentChat(RigidPose head)
    {
        agentChatActive = true;
        agentChat.Disarm();
        quickKeyboard = quickController = ControlledPanelNavigation.None;
        quickChordArmed = quickNavigationArmed = false;
        panelDistanceMeters = AgentChatOverlay.Distance;
        panelPlacement = ControlledPanelPlacement.HeadFollow;
        if (RecenterPanel.TryPlace(head, panelDistanceMeters, out var anchor)) panel.Move(anchor);
    }

    void CloseAgentChat()
    {
        if (!agentChatActive) return;
        agentChatActive = false;
        if (agentChat.Open || agentChat.Mic) agentChat.SetOpen(false);
    }

    bool ReadAgentChatKeyboard()
    {
        if (!EnsureAgentChat()) return false;
        agentChat.Poll(InputClock());
        // These Unity KeyCode values also work against older reference assemblies.
        if (KeyPressed((KeyCode)292, "f11")) agentChat.SetOpen(!agentChat.Open);
        if (agentChatActive && agentChat.Open)
        {
            if (KeyPressed(KeyCode.Escape, "escape")) agentChat.SetOpen(false);
            else
            {
                if (KeyPressed(KeyCode.UpArrow, "up")) agentChat.Scroll(1);
                if (KeyPressed(KeyCode.DownArrow, "down")) agentChat.Scroll(-1);
                string text = null;
                try { if (readChatText != null) text = readChatText(); }
                catch (Exception) { readChatText = null; }
                agentChat.Type(text);
                if (KeyPressed((KeyCode)8, "backspace") && (text == null || text.IndexOf('\b') < 0))
                    agentChat.Press("BKSP");
                if (KeyPressed(KeyCode.Return, "return") &&
                    (text == null || (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0))) agentChat.Press("SEND");
            }
        }
        if (agentChatActive && !agentChat.Open) { ResetPanel(); return true; }
        return agentChat.Open;
    }

    bool ReadOpenVrAgentChat()
    {
        if (!ShortcutEligible() || !ReadAgentChatKeyboard()) return false;
        if (!agentChat.Open || agentChatActive) return true;
        if (!PanelEligible() || !RecenterPanelStereo.Supported) return false;
        if (genericPanelOpen) ResetPanel();
        if (OpenPanel(ReadQuickSettingsPointer, ControlledPanelPlacement.HeadFollow,
            AgentChatOverlay.Distance, 1, Thread.CurrentThread))
        {
            genericPanelOpen = menuPanelOpen = panelNavigation = agentChatActive = true;
            agentChat.Disarm();
            quickChordArmed = quickNavigationArmed = false;
            quickKeyboard = quickController = ControlledPanelNavigation.None;
        }
        return true;
    }

    void SampleOpenVrAgentChat(RigidPose anchor)
    {
        const ETrackedControllerRole role = ETrackedControllerRole.RightHand;
        uint index = system.GetTrackedDeviceIndexForControllerRole(role);
        if (!OpenVrController.IsController(system, index, role) ||
            OpenVrController.ReadJoint(system, index, out var state, out var pose) != null ||
            pose.eTrackingResult != ETrackingResult.Running_OK || !OpenVrController.RoleContext(system, role, index))
        {
            agentChat.Disarm();
            return;
        }
        double trigger = (state.ulButtonPressed & (1UL << (int)EVRButtonId.k_EButton_Axis1)) != 0 ? 1 : state.rAxis1.x;
        agentChat.Controller(anchor, StereoOptics.Pose(pose.mDeviceToAbsoluteTracking), state.rAxis0.x, state.rAxis0.y, trigger);
        if (!agentChat.Open) ResetPanel();
    }
}
