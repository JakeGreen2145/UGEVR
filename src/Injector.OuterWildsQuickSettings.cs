using System;
using Ugevr;
using Valve.VR;

public partial class Injector
{
    const ulong OuterPanelStick = 1UL << (int)EVRButtonId.k_EButton_Axis0;
    const ulong OuterPanelTrigger = 1UL << (int)EVRButtonId.k_EButton_Axis1;
    ControlledPanelMenu outerPanelBinding;
    PairedPanelReservation outerPanelGate;
    ulong outerPanelSequence, outerPanelGeneration;
    double outerPanelTime;
    bool outerPanelChord;
    ControlledPanelPointer outerPanelPointer;

    // Called by the exclusive analog pad after both identities, packets and current device pass.
    bool ReserveOuterPanelInput(LegacyPairSample pair, bool neutral, double now)
    {
        if (outerPanelBinding != null && outerPanelGeneration != generation) ReleaseOuterPanelInput();
        if (HasCompetingPanelInput())
        {
            ReleaseOuterPanelInput();
            return outerPanelGate.Sample(false, false, false, neutral);
        }
        if (outerPanelBinding == null && neutral && PanelEligible())
        {
            outerPanelBinding = BindControlledPanelMenu(ReadOuterPanelPointer, ControlledPanelMenuButtons.StickClick,
                settings: true, navigation: true, liveProfiles: true);
            outerPanelGeneration = generation;
        }
        if (outerPanelBinding == null) return outerPanelGate.Sample(false, false, false, neutral);

        bool stick = (pair.Right.Pressed & OuterPanelStick) != 0;
        bool wasOpen = menuPanelOpen;
        outerPanelTime = now;
        outerPanelPointer = new ControlledPanelPointer
        {
            Generation = generation, Source = pair.Right.Index + 1L, OriginEpoch = 1, Exclusive = true,
            Navigation = OuterNavigation(pair, neutral), NavigationHeld = !neutral
        };
        outerPanelBinding.Sample(++outerPanelSequence,
            stick ? ControlledPanelMenuButtons.StickClick : ControlledPanelMenuButtons.None,
            true, ShortcutContextEligible(), true);
        return outerPanelGate.Sample(wasOpen, menuPanelOpen, stick, neutral);
    }

    ControlledPanelNavigation OuterNavigation(LegacyPairSample pair, bool neutral)
    {
        if (neutral) outerPanelChord = false;
        if (neutral || outerPanelChord) return ControlledPanelNavigation.None;

        var left = pair.Left;
        var right = pair.Right;
        bool centered = right.X * right.X + right.Y * right.Y <= .04;
        bool pulling = right.Trigger > .02 || (right.Pressed & OuterPanelTrigger) != 0;
        // Releasing part of a chord cannot turn the remaining trigger into Save or Apply.
        if (left.X * left.X + left.Y * left.Y > .04 || (right.Pressed & ~OuterPanelTrigger) != 0 ||
            (left.Pressed != 0 && (left.Pressed != OuterPanelTrigger || pulling)) ||
            (!centered && (pulling || left.Pressed != 0)))
        {
            outerPanelChord = true;
            return ControlledPanelNavigation.None;
        }
        if (left.Pressed == OuterPanelTrigger) return ControlledPanelNavigation.Back;
        if (right.Trigger >= .65) return ControlledPanelNavigation.Submit;
        if (Math.Abs(right.X) >= .7 && Math.Abs(right.Y) <= .3)
            return right.X > 0 ? ControlledPanelNavigation.Right : ControlledPanelNavigation.Left;
        if (Math.Abs(right.Y) >= .7 && Math.Abs(right.X) <= .3)
            return right.Y > 0 ? ControlledPanelNavigation.Up : ControlledPanelNavigation.Down;
        return ControlledPanelNavigation.None;
    }

    ControlledPanelPointer ReadOuterPanelPointer(ulong currentGeneration, ulong frame, RigidPose head)
    {
        double age = InputClock() - outerPanelTime;
        if (outerPanelBinding == null || outerPanelGeneration != currentGeneration ||
            HasCompetingPanelInput() || !(age >= 0 && age <= .10)) return new ControlledPanelPointer();
        outerPanelPointer.Frame = frame;
        return outerPanelPointer;
    }

    void ReleaseOuterPanelInput()
    {
        var binding = outerPanelBinding;
        outerPanelBinding = null;
        outerPanelPointer = new ControlledPanelPointer();
        binding?.Dispose();
    }
}
