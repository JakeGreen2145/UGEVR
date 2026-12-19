using System;
using System.Collections.Generic;
using System.Reflection;
using Ugevr;
using Valve.VR;
using Hub=UnityEngine.InputSystem.InputSystem;
using Pad=UnityEngine.InputSystem.Gamepad;

static partial class DualGamepadChecks
{
    static void RightTriggerShortcutTrace(Action<bool,string> check)
    {
        Hub.Reset();
        var commands = new List<string>();
        var gameplay = new List<string>();
        string step = "admission";
        var shortcuts = new CameraShortcuts((slot,x,y) => commands.Add($"{step}={slot}/{x}/{y}"),
            () => commands.Add(step + "=recenter"), rightTrigger: true);
        IOwnedDualGamepad Factory() => new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),false,
            OuterGamepadCompatibilityProfile.LayoutPrefix,OwnedGamepadButton.West,true,true,true,true);
        OpenVrDualGamepadDiagnostic Create(bool rightConfirm) =>
            new OpenVrDualGamepadDiagnostic(Factory,5,.2,"refuse",true,true,true,true,rightConfirm);
        foreach (var incompatible in new[] { Policy(), Create(true) })
        {
            bool refused = false;
            try { incompatible.Shortcuts = shortcuts; }
            catch (ArgumentException) { refused = true; }
            check(refused && incompatible.Shortcuts==null,"RT shortcut profile incompatibilities refuse");
        }
        var route = Create(false);
        route.RepeatResume = true;
        route.Shortcuts = shortcuts;
        Admit(route,Pair());
        var original = Pad.current;
        check(original!=null,"RT fixture has an owned pad");
        double now = .3125;
        ulong generation = 1;
        const ulong menu = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
        const ulong a = 1UL << (int)EVRButtonId.k_EButton_A;
        const ulong rt = 1UL << (int)EVRButtonId.k_EButton_Axis1;
        void Feed(string label,double pressure=0,double lx=0,double ry=0,ulong pressed=0)
        {
            var input=Pair();
            input.Right.Trigger=pressure;
            input.Right.Pressed=pressed;
            input.Left.X=lx;
            input.Right.Y=ry;
            step=label;
            route.Tick(true,true,generation,input,now);
            now += .0625;
            Hub.NormalUpdate();
            if (Pad.current==null) return;
            string observed=ObservedPadControls(Pad.current);
            if (observed.Length!=0) gameplay.Add(label+"="+observed);
        }

        Feed("applicationmenu-pass",ry:1,pressed:menu);
        Feed("preexisting-move",lx:1);
        Feed("blocked-pull",1,ry:1,pressed:rt|a);
        Feed("blocked-release-tail",lx:1);
        Feed("blocked-repress",1,ry:1,pressed:rt);
        Feed("neutral");
        Feed("partial-before-stick",.45);
        Feed("stick-at-activation",.8,ry:1,pressed:rt);
        Feed("blocked-after-stick-clears",1);
        Feed("blocked-stick-repress",1,lx:1);
        Feed("neutral");
        Feed("partial-before-button",.45);
        Feed("button-at-activation",.8,pressed:a|rt);
        for (int i=0;i<=13;i++) Feed("blocked-button-hold-"+i,1,pressed:a|rt);
        Feed("neutral");
        Feed("partial",.45);
        Feed("active",.8);
        Feed("preset",.7,ry:1,pressed:rt|a);
        Feed("held",.7,lx:1);
        Feed("hysteresis-release",.59,lx:1);
        Feed("repress-before-neutral",1,lx:1,pressed:rt);
        Feed("stick-not-centered",lx:.21);
        Feed("repress-still-blocked",1);
        Feed("neutral");
        Feed("active",.85);
        Feed("nudge",.85,lx:-1);
        Feed("neutral");
        Feed("active",1);
        for (int i=0;i<=15;i++) Feed("hold-"+i,1,pressed:rt|a);
        Feed("recenter-release-tail",pressed:a);
        Feed("neutral");
        Feed("active-before-loss",1);
        route.TrackingLost(generation,now);
        Hub.NormalUpdate();
        route.Pause("session_disabled",now+.0625);
        now += .125;
        Feed("old-context-held",1,pressed:rt);
        check(route.Complete && route.ReleaseObserved && !original.added && Hub.Removes==1,
            "lost context drains the exact original owned gamepad");
        route=route.ResumeOnce(now);
        check(route!=null && route.Shortcuts.UsesRightTrigger,"explicit restart preserves the RT policy");
        ++generation;
        for (int i=0;i<4;i++) Feed("replacement-held",1,ry:1,pressed:rt);
        check(Pad.current==null && Hub.Adds==1,"held RT blocks readmission");
        Feed("release-one"); Feed("release-two");
        check(Pad.current==null,"two neutral samples do not admit");
        Feed("release-three");
        check(Pad.current!=null && Pad.current!=original && Hub.Adds==2,"valid neutral re-admits a fresh pad");
        Feed("active-after-loss",1);
        Feed("preset-after-loss",1,ry:-1);
        Feed("neutral");
        Feed("ordinary-after-neutral",lx:1,pressed:a);
        Feed("final-neutral");
        check(string.Join(" ",commands)=="preset=1/0/0 nudge=-1/-10/0 hold-12=recenter preset-after-loss=3/0/0",
            "RT page trace preserves mapping, timing and clean recovery");
        check(string.Join(" ",gameplay)=="applicationmenu-pass=L preexisting-move=M ordinary-after-neutral=MW",
            "independent gameplay observes no RT pressure or page controls, including loss and rearm");
        route.Cancel("trace_complete",now);
        Hub.NormalUpdate();
        route.Tick(false,true,generation,Pair(),now+.0625);
        check(route.Complete && Hub.Removes==2,"RT trace removes the replacement pad");
        Hub.Reset();
    }
}
