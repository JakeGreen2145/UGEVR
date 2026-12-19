using System;
using System.Collections.Generic;
using System.Reflection;
using Ugevr;
using Valve.VR;
using Hub=UnityEngine.InputSystem.InputSystem;
using Pad=UnityEngine.InputSystem.Gamepad;

static partial class DualGamepadChecks
{
    static void ShortcutGameplayTrace(Action<bool,string> check)
    {
        Hub.Reset();
        var commands = new List<string>();
        var gameplay = new List<string>();
        string currentStep = "admission";
        var route = new OpenVrDualGamepadDiagnostic(() => new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),
            false, OuterGamepadCompatibilityProfile.LayoutPrefix, OwnedGamepadButton.West, true, true, true, true),
            5, .2, "refuse", triggerConfirm: true, sessionInput: true, triggerCancel: true, analog: true);
        route.Shortcuts = new CameraShortcuts((slot,x,y) => commands.Add($"{currentStep}={slot}/{x}/{y}"),
            () => commands.Add(currentStep + "=recenter"));
        Admit(route, Pair());
        var owned = Pad.current;
        check(owned != null,"shortcut fixture has an owned pad");
        double now = .3125;
        const ulong menu = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
        const ulong button = 1UL << (int)EVRButtonId.k_EButton_A;
        const ulong triggerClick = 1UL << (int)EVRButtonId.k_EButton_Axis1;

        void Feed(string step, LegacyPairSample input)
        {
            currentStep = step;
            route.Tick(true, true, 1, input, now);
            now += .0625;
            Hub.NormalUpdate();
            check(Pad.current == owned,"shortcut fixture keeps its selected pad through " + step);
            // The gameplay observer samples public controls after the input
            // update. It does not inspect queues or shortcut callback state.
            string active = ObservedPadControls(owned);
            if (active.Length != 0) gameplay.Add(step + "=" + active);
        }

        var rt = Pair();
        rt.Right.Pressed = triggerClick;
        rt.Right.Trigger = .75f;
        Feed("trigger-alone", rt);
        check(Math.Abs(owned.rightTrigger.Value - .75) < .001, "RT remains proportional gameplay input");
        Feed("release-trigger", Pair());

        foreach (var axis in new (string Tag,int Lx,int Ly,int Rx,int Ry)[] {
            ("slot-up",0,0,0,1), ("slot-right",0,0,1,0),
            ("slot-down",0,0,0,-1), ("slot-left",0,0,-1,0),
            ("move-up",0,1,0,0), ("move-right",1,0,0,0),
            ("move-down",0,-1,0,0), ("move-left",-1,0,0,0)
        })
        {
            var modifier = Pair();
            modifier.Right.Pressed = menu;
            Feed(axis.Tag + "-modifier", modifier);
            var held = modifier;
            held.Left.X = axis.Lx; held.Left.Y = axis.Ly;
            held.Right.X = axis.Rx; held.Right.Y = axis.Ry;
            held.Left.Pressed = button | triggerClick;
            held.Right.Pressed |= button | triggerClick;
            held.Right.Trigger = .75f;
            Feed(axis.Tag + "-down", held);
            Feed(axis.Tag + "-held", held);
            held.Right.Pressed &= ~menu;
            Feed(axis.Tag + "-modifier-first-release", held);
            held.Right.Pressed |= menu;
            Feed(axis.Tag + "-repress-before-neutral", held);
            Feed(axis.Tag + "-neutral", Pair());
        }
        var recenter = Pair();
        recenter.Right.Pressed = menu | button;
        for (int i = 0; i <= 15; ++i) Feed("recenter-hold-" + i, recenter);
        recenter.Right.Pressed = button;
        Feed("recenter-release-tail", recenter);
        Feed("recenter-neutral", Pair());

        var normal = Pair();
        normal.Left.Y = 1; normal.Right.X = 1;
        normal.Left.Pressed = button | triggerClick;
        normal.Right.Pressed = button;
        normal.Right.Trigger = .5f;
        Feed("gameplay-after-neutral", normal);
        check(owned.leftStick.Value.y == 1 && owned.rightStick.Value.x == 1 &&
            Math.Abs(owned.rightTrigger.Value - .5) < .001,"ordinary full stick and half trigger reach the gameplay observer");
        Feed("final-neutral", Pair());
        check(string.Join(" ", commands) == "slot-up-down=1/0/0 slot-right-down=2/0/0 slot-down-down=3/0/0 slot-left-down=0/0/0 " +
            "move-up-down=-1/0/10 move-right-down=-1/10/0 move-down-down=-1/0/-10 move-left-down=-1/-10/0 recenter-hold-12=recenter",
            "shortcut command trace matches four presets, four nudges and one held recenter");
        check(string.Join(" ", gameplay) == "trigger-alone=T gameplay-after-neutral=MLWSET",
            "public gameplay trace observes only deliberate controls outside shortcut gestures");
        route.Cancel("trace_complete", now);
        Hub.NormalUpdate();
        route.Tick(false, true, 1, Pair(), now + .0625);
        check(route.Complete && Hub.Removes == 1,"shortcut trace releases owned pad");
        Hub.Reset();
    }

    static string ObservedPadControls(Pad owned)
    {
        var move = owned.leftStick.Value;
        var look = owned.rightStick.Value;
        return (move.x != 0 || move.y != 0 ? "M" : "") + (look.x != 0 || look.y != 0 ? "L" : "") +
            (owned.buttonWest.isPressed ? "W" : "") + (owned.buttonSouth.isPressed ? "S" : "") +
            (owned.buttonEast.isPressed ? "E" : "") + (owned.startButton.isPressed ? "P" : "") +
            (owned.rightTrigger.Value != 0 ? "T" : "");
    }
}
