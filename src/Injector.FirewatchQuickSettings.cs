using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    const ulong FirewatchPanelStick = 1UL << (int)EVRButtonId.k_EButton_Axis0;
    Func<RewiredPairSample, bool, bool> firewatchPanelReservation;
    ControlledPanelMenu firewatchPanelBinding;
    RewiredPairSample firewatchPanelSample;
    ulong firewatchPanelSequence, firewatchPanelGeneration;
    RewiredPanelReservation firewatchPanelGate;
    bool firewatchPanelTriggerDown;

    // Called only on the active, identity-checked Rewired owner immediately before publishing its values.
    bool ReserveFirewatchPanelInput(RewiredPairSample sample, bool neutral)
    {
        if (firewatchPanelBinding != null && firewatchPanelGeneration != generation)
            ReleaseFirewatchPanelInput();
        if (nativeInputHost != null && nativeInputHost.Active)
        {
            ReleaseFirewatchPanelInput();
            return firewatchPanelGate.Sample(false, false, false, neutral);
        }

        bool tracked = RecenterPanel.Valid(sample.Right.Aim);
        if (firewatchPanelBinding == null && tracked && neutral && PanelEligible())
        {
            firewatchPanelBinding = BindControlledPanelMenu(ReadFirewatchPanelPointer, ControlledPanelMenuButtons.StickClick);
            firewatchPanelGeneration = generation;
        }
        if (firewatchPanelBinding == null)
            return firewatchPanelGate.Sample(false, false, false, neutral);

        firewatchPanelSample = sample;
        firewatchPanelTriggerDown = sample.Right.Trigger >= (firewatchPanelTriggerDown ? .35 : .65);
        bool stick = (sample.Right.Pressed & FirewatchPanelStick) != 0;
        bool wasOpen = menuPanelOpen;
        firewatchPanelBinding.Sample(++firewatchPanelSequence,
            stick ? ControlledPanelMenuButtons.StickClick : ControlledPanelMenuButtons.None,
            true, Application.isFocused, tracked);

        return firewatchPanelGate.Sample(wasOpen, menuPanelOpen, stick, neutral);
    }

    ControlledPanelPointer ReadFirewatchPanelPointer(ulong currentGeneration, ulong frame, RigidPose head)
    {
        double age = InputClock() - firewatchPanelSample.CompletedAt;
        if (firewatchPanelBinding == null || firewatchPanelGeneration != currentGeneration || age < 0 || age > .10)
            return new ControlledPanelPointer();
        return new ControlledPanelPointer
        {
            Generation = currentGeneration, Frame = frame, Source = firewatchPanelSample.Right.Index + 1L, OriginEpoch = 1,
            Aim = firewatchPanelSample.Right.Aim, Wrist = firewatchPanelSample.Left.Aim,
            Exclusive = true, Down = firewatchPanelTriggerDown
        };
    }

    void ReleaseFirewatchPanelInput()
    {
        var binding = firewatchPanelBinding;
        firewatchPanelBinding = null;
        firewatchPanelSample = new RewiredPairSample();
        firewatchPanelTriggerDown = false;
        if (binding != null) binding.Dispose();
    }
}
