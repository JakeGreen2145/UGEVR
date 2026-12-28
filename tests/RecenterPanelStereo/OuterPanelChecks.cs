using System;
using System.IO;
using System.Threading;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    void CheckOuterPanel()
    {
        var camera = new Camera();
        Camera.allCameras = new[] { camera };
        pendingCamera = cameras.Select(camera);
        var head = new RigidPose(new Position(0, 0, 0), Orientation.Yaw(0));
        var optics = new StereoOptics(system);
        ProductionPanelThread = Thread.CurrentThread;
        ReleaseProductionPanelInput = ReleaseOuterPanelInput;
        Check(!OpenControlledPanel(ReadOuterPanelPointer), "production consent leaves the public extension disabled");
        bool Step(double x = 0, double y = 0, double trigger = 0, bool click = false, bool back = false, double delay = 0)
        {
            ++frameId;
            now += .01;
            var pair = new LegacyPairSample {
                Left = new LegacyHandSample { Index = 1, Pressed = back ? OuterPanelTrigger : 0 },
                Right = new LegacyHandSample { Index = 2, Trigger = trigger, X = x, Y = y, Pressed = click ? OuterPanelStick : 0 }
            };
            bool capture = ReserveOuterPanelInput(pair, x == 0 && y == 0 && trigger == 0 && !click && !back, now);
            now += delay;
            SamplePanel(head, ETrackingResult.Running_OK);
            if (panelSample.HasValue) CommitPanelSample(cameras.Select(camera), head);
            DrawPanel(optics, head);
            return capture;
        }
        void Move(double x, double y = 0)
        {
            Check(Step(x, y) && Step(), "menu consumes navigation and neutral");
        }
        void Select()
        {
            Check(Step(trigger: 1) && Step(), "panel consumes submit and release");
        }
        string path = Path.Combine(directory, "quick-profile-request");
        string digest = new string('d', 64);
        void Respond(string operation, string response, bool triggerOnReceipt = false)
        {
            var request = File.ReadAllText(path).Split('|');
            Check(request[2] == operation && request[3] == (operation is "review" or "restart" ? "-" : digest),
                "review-bound panel request " + operation);
            File.Delete(path);
            File.WriteAllText(Path.Combine(directory, "quick-profile-response"), request[1] + "|" + response);
            Thread.Sleep(215);
            if (triggerOnReceipt)
            {
                Step(trigger: 1);
                Step(trigger: 1);
                Check(!File.Exists(path), "a trigger held across the new review cannot execute unseen values");
            }
            Step();
        }
        void Review()
        {
            Respond("review", "live_pending|" + digest + "|false|1|0|true|1|0",
                panel.ProfileFocus == PanelAction.ApplyProfile || panel.ProfileFocus == PanelAction.SaveProfile);
            Check(panel.CanSaveTilt && panel.CanApplyProfile, "matching review enables live operations");
        }

        Check(!Step() && Step(click: true) && panel.Visible && panel.Hover == PanelAction.Profiles,
            "neutral arms owned stick click without an extension switch");
        Step(trigger: 1);
        Check(!panel.EditingProfile, "opening chord cannot activate Live");
        Step();
        Select();
        Check(panel.EditingProfile && panel.ProfileFocus == PanelAction.ReviewProfile, "Live selects Review");
        Move(1);
        Select();
        Check(panel.ProfileRequestPending && panel.Hover == PanelAction.None, "pending review blocks Apply");
        Review();
        Step(x: 1, trigger: 1);
        Step(trigger: 1);
        Step();
        Check(!File.Exists(path), "releasing a conflicting stick cannot convert a held trigger into Apply");
        Select();
        Respond("apply", "stale");
        Check(!panel.CanApplyProfile && panel.ProfileStatus == "REVIEW AGAIN", "stale plan needs new review");
        Move(-1);
        Select();
        Review();
        Step(1);
        Step(1);
        Step(.5);
        Step(1);
        Check(panel.ProfileFocus == PanelAction.ApplyProfile, "held and partial deflections do not repeat");
        Step();
        Select();
        // A live tracking command clears the panel while awaiting the next valid pose.
        ResetPanel();
        Check(Step(trigger: 1) && !Step(), "command interruption preserves release gate");
        Step(click: true);
        Step();
        Select();
        Respond("apply", "applied");
        Check(panel.ProfileStatus == "LIVE APPLIED", "reopening consumes the interrupted edit receipt once");
        Select();
        Review();
        File.WriteAllText(path, "busy");
        Select();
        Check(!panel.CanApplyProfile && !panel.CanSaveTilt && panel.ProfileStatus == "UNAVAILABLE",
            "failed review revokes old permissions");
        File.Delete(path);
        Select();
        Review();
        Move(1);
        Move(1);
        Select();
        Respond("save", "saved");
        Check(panel.ProfileStatus == "LIVE SETTINGS SAVED" && !panel.CanSaveTilt, "Save requires another review before repeating");
        Move(0, -1);
        Check(panel.ProfileFocus == PanelAction.ScaleUp && panel.Hover == PanelAction.None,
            "disabled world scale is focusable but cannot submit");
        Move(0, 1);
        Move(0, 1);
        Select();
        Respond("restart", "restart|restart_required|auto|auto|plugin|0.05|25,0,0|50,0,0|0,0,0|0,0,0|0,0,0|0,0,0");
        Move(0, 1);
        Select();
        Check(panel.RestartFocus == 4 && !File.Exists(path), "restart rows show help without issuing a command");
        Step(back: true);
        Step();
        Respond("review", "restart_required|" + digest + "|false|1|0|true|1|0");
        Check(!panel.EditingRestart && !panel.CanSaveTilt && !panel.CanApplyProfile, "Back returns to mixed-plan refusal");
        Check(Step(back: true) && !panel.Visible && Step(trigger: 1) && !Step() && !Step(trigger: 1),
            "Back closes, holds neutral delivery through release, then restores gameplay");
        Step();
        Step(click: true);
        Step(delay: .11);
        Check(!panel.Visible && Step(1) && !Step(), "stale samples close and require neutral");
        Step(click: true);
        competing = true;
        Check(Step(trigger: 1) && outerPanelBinding == null && !panel.Visible, "competing owner cancels input");
        competing = false;
        Step();
        Step(click: true);
        OnApplicationFocus(false);
        Check(!panel.Visible && outerPanelBinding == null && Step(trigger: 1) && !Step(), "focus loss releases safely");
        Step(click: true);
        Step();
        Check(Step(click: true) && !panel.Visible && Step(click: true) && !panel.Visible, "held toggle cannot reopen");
        Console.WriteLine("PASS Outer Wilds menu capture, navigation, reviewed apply/save, interruption and recovery");
    }
}
