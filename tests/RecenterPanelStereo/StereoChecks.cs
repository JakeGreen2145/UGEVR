using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    readonly CVRSystem system = new(), compositor = new();
    readonly PoseCommands poseCommands = new();
    TrackingOrigin origin => poseCommands.Origin;
    readonly CameraLifetime cameras = new(new RenderActivity());
    long pendingCamera;
    readonly RenderTexture[] eyes = { new(), new() };
    readonly object universal = null, highDefinition = null;
    ulong generation = 4, frameId;
    double now;
    bool eligible = true, rendering = true;
    bool ShortcutContextEligible() => eligible && cameras.Current != null;
    bool ShortcutEligible() => ShortcutContextEligible() && rendering;
    double InputClock() => now;
    static class Logger
    {
        public static void LogWarning(string message) {}
        public static int applied;
        public static void LogInfo(string message)
        {
            if (message.StartsWith("CONTROLLED_PANEL applied=position_and_yaw ")) ++applied;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    bool competing;
    bool HasCompetingPanelInput() => competing;

    void CheckQuickProfileInput()
    {
        var camera = new Camera();
        Camera.allCameras = new[] { camera };
        pendingCamera = cameras.Select(camera);
        var head = new RigidPose(new Position(0, 0, 0), Orientation.Yaw(0));
        var aim = head;
        var optics = new StereoOptics(system);
        bool Step(bool down, bool stick = false)
        {
            ++frameId;
            now += .01;
            var right = new RewiredPanelTestHand { Index = 2, Aim = aim, Trigger = down ? 1 : 0,
                Pressed = stick ? FirewatchPanelStick : 0 };
            bool captured = ReserveFirewatchPanelInput(
                new RewiredPairSample { Right = right, CompletedAt = now }, !down && !stick);
            SamplePanel(head, ETrackingResult.Running_OK);
            if (panelSample.HasValue) CommitPanelSample(cameras.Select(camera), head);
            DrawPanel(optics, head);
            return captured;
        }
        ProductionPanelThread = Thread.CurrentThread;
        ReleaseProductionPanelInput = ReleaseFirewatchPanelInput;
        Check(!Step(false), "neutral input arms the Firewatch binding without capturing gameplay");
        Check(Step(false, stick: true) && panel.Visible && !panel.EditingPlacement,
            "Firewatch right stick click is consumed and opens Live-capable Quick Settings");
        Step(true);
        Step(false);
        Check(Step(true), "trigger used for the Live target stays in the panel");
        Check(panel.Pressed == PanelAction.Profiles, "aim presses the Live target");
        Step(false);
        Check(panel.Visible && panel.EditingProfile, "releasing Live opens the profile page");
        var path = Path.Combine(directory, "quick-profile-request");
        var request = File.ReadAllText(path).Split('|');
        Check(request[2] == "review", "Live page requests profile review");
        File.Delete(path);
        File.WriteAllText(Path.Combine(directory, "quick-profile-response"),
            request[1] + "|unchanged|" + new string('a', 64) + "|false|1|0|false|1|0");
        Step(false);
        Check(panel.CanToggleTilt && panel.ProfileStatus == "LIVE MATCHES SAVED" &&
            panel.ProfileValues == "TILT NOW OFF  SAVED OFF" && panel.ProfileScale == "WORLD SCALE NOW 1  SAVED 1" &&
            panel.ProfileSlot == "LOADED SLOT NOW 0  SAVED 0", "open page consumes the matching review");
        void Choose(float x, float y, PanelAction expected, string operation, string response)
        {
            aim = new RigidPose(new Position(x, y, 0), Orientation.Yaw(0));
            Step(true);
            Check(panel.Pressed == expected, "aim selects " + operation);
            Step(false);
            var outgoing = File.ReadAllText(path).Split('|');
            Check(outgoing[2] == operation, "release sends " + operation);
            File.Delete(path);
            File.WriteAllText(Path.Combine(directory, "quick-profile-response"), outgoing[1] + response);
            Thread.Sleep(220);
            Step(false);
        }
        Choose(.06f, -.055f, PanelAction.ScaleUp, "scale-up", "|applied");
        Check(panel.ProfileStatus == "LIVE APPLIED", "world scale receipt consumed");
        Choose(-.21f, -.005f, PanelAction.ReviewProfile, "review",
            "|live_pending|" + new string('b', 64) + "|false|1.1|0|false|1|0");
        Choose(.21f, -.055f, PanelAction.NextSlot, "slot-next", "|applied");
        Check(panel.ProfileStatus == "LIVE APPLIED", "loaded slot receipt consumed");
        Choose(.19f, .073f, PanelAction.ShowRestart, "restart",
            "|restart|restart_required|auto|auto|plugin|0.05|25,0,0|50,0,0|0,0,0|0,0,0|0,0,0|0,0,0");
        Check(panel.EditingRestart && panel.RestartRows.Length == 5 &&
            panel.RestartRows[1] == "NEAR CLIP  LOADED PLUGIN  SAVED 0.05" &&
            panel.RestartRows[2] == "SLOT 1 POS  LOADED 25,0,0  SAVED 50,0,0",
            "restart rows show loaded and saved values from the controller");
        aim = new RigidPose(new Position(0, .036, 0), Orientation.Yaw(0));
        Step(false);
        Check(panel.RestartFocus == 1 && panel.ProfileHelp == "NEAR CLIP APPLIES AT NEXT LAUNCH",
            "laser focus shows help for the exact restart row");
        var footerInk = new Color32(255, 164, 104, 255);
        var footerVisible = false;
        for (int i = 0; i < 16 * RecenterPanel.Width; i++)
            footerVisible |= Material.last.Panel.visible[i] == footerInk;
        Check(footerVisible, "focus help is actually painted in the stereo surface footer");
        Step(true);
        Check(panel.Pressed == PanelAction.None, "restart rows cannot accept a press");
        Step(false);
        Check(!File.Exists(path), "clicking a restart row cannot issue a command");
        Choose(-.21f, -.055f, PanelAction.ShowLive, "review",
            "|restart_required|" + new string('c', 64) + "|false|1.1|1|false|1|0");
        aim = new RigidPose(new Position(.06, -.055, 0), Orientation.Yaw(0));
        Step(false);
        Check(!panel.EditingRestart && panel.ProfileFocus == PanelAction.ScaleUp && panel.Hover == PanelAction.None &&
            panel.ProfileHelp == "MIXED PLAN NEEDS A GAME RESTART", "blocked live control explains mixed plan on focus");
        aim = new RigidPose(new Position(.295, 0, 0), Orientation.Yaw(0));
        Step(false);
        Check(panel.ProfileHelp == null, "help clears on laser exit");
        aim = new RigidPose(new Position(.21, -.005, 0), Orientation.Yaw(0));
        Step(true);
        Check(panel.Pressed == PanelAction.Close, "profile page has a reachable Close target");
        Step(false);
        Check(!panel.Visible && !panel.EditingProfile && panelReader == null, "Close clears profile input and ownership");
        Check(!Step(false), "neutral after closing restores gameplay routing");
        Check(Step(false, stick: true) && panel.Visible, "right stick reopens after neutral");
        OnApplicationFocus(false);
        Check(!panel.Visible && panelReader == null && firewatchPanelBinding == null,
            "focus loss closes the panel and releases the owning binding");
        Check(Step(true), "held trigger after focus loss remains captured");
        Check(!Step(false) && !Step(true), "fresh neutral clears capture and a subsequent press reaches gameplay");
        Console.WriteLine("PASS Firewatch stick-click, Live edits, Close and focus release");
    }
    public void CheckPanel()
    {
        var prior = RenderTexture.active = new RenderTexture();
        var desktop = new Camera();
        Camera.allCameras = new[] { desktop };
        pendingCamera = cameras.Select(desktop);
        var optics = new StereoOptics(system);
        var opening = new RigidPose(new Position(3,1,5), Orientation.Yaw(Math.PI/2));
        var head = opening;
        var sample = new ControlledPanelPointer { Exclusive=true, Source=3, OriginEpoch=2, Aim=opening };
        ReadControlledPanelPointer read = (g,f,h) => {
            sample.Generation=g;
            sample.Frame=f;
            return sample;
        };
        void Step(ETrackingResult tracking=ETrackingResult.Running_OK, Action beforeSelection=null,
                  CameraViewport viewport=null, double renderTime=0)
        {
            ++frameId;
            now += .01;
            GL.vertices.Clear();
            SamplePanel(head,tracking);
            ApplyPoseShortcut(head);
            beforeSelection?.Invoke();
            var selected = viewport == null ? CameraLifetime.Fallback(Camera.allCameras) : viewport.Find();
            long selection = cameras.Select(selected);
            if (panelSample.HasValue) CommitPanelSample(selection,head);
            now += renderTime;
            DrawPanel(optics,head);
            CheckRestored();
        }
        void CheckRestored()
        {
            Check(RenderTexture.active==prior && !GL.sRGBWrite && GL.invertCulling &&
                !GL.drawing && GL.stack==0 && !RenderTexture.scratch,"render state leaked");
        }
        // The head-locked display uses the same projection and GL cleanup,
        // but clears both targets and borrows its source only for this draw.
        GL.vertices.Clear();
        using (var display = new FlatDisplayStereo())
        {
            display.Draw(prior, eyes, optics);
            CheckRestored();
            Check(GL.vertices.Count == 8 && GL.vertices[0].target == eyes[0] && GL.vertices[4].target == eyes[1] &&
                Math.Abs(GL.vertices[0].y + .9 * prior.height / prior.width) < 1e-6 &&
                Material.last.mainTexture == null, "head-locked display aspect and targets");
            GL.vertices.Clear();
            GL.failAt = 5;
            try { display.Draw(prior, eyes, optics); throw new Exception("missing right-eye failure"); }
            catch (InvalidOperationException ex) when (ex.Message == "second eye") {}
            finally { GL.failAt = -1; }
            CheckRestored();
            Check(Material.last.mainTexture == null, "failed draw retained temporary source");
            GL.vertices.Clear();
        }
        var rightSource = new RenderTexture();
        var material = StereoQuad.CreateMaterial();
        material.mainTexture = prior;
        try
        {
            StereoQuad.Draw(material, eyes, optics, head, opening, .9, .5, null, rightSource);
            Check(GL.vertices.Count == 8 && GL.vertices[0].target == eyes[0] && GL.vertices[0].source == prior &&
                GL.vertices[4].target == eyes[1] && GL.vertices[4].source == rightSource,
                "portal presents each source to its matching eye");
        }
        finally
        {
            GL.vertices.Clear();
            UnityEngine.Object.Destroy(material);
        }
        CheckRestored();
        void Open()
        {
            head=opening;
            sample.Down=true;
            Check(OpenControlledPanel(read) && !OpenControlledPanel(read),"exclusive registration");
            Step();
            Check(GL.vertices.Count==8,"open stereo");
            sample.Down=false;
            Step();
        }
        void Closed()
        {
            Check(panelReader==null && !panelSample.HasValue && !panel.Visible && !poseCommands.HasShortcut &&
                Material.last.destroyed && Material.last.mainTexture.destroyed,"close and dispose");
        }
        Check(!OpenControlledPanel(read),"default off");
        Check(BindControlledPanelMenu(read,ControlledPanelMenuButtons.Keyboard)==null,"menu binding defaults off");
        panelThread=Thread.CurrentThread;
        Check(!Task.Run(()=>OpenControlledPanel(read)).Result,"foreign thread");
        ViewmodelPass.BuiltIn=false;
        Check(!OpenControlledPanel(read),"SRP");
        ViewmodelPass.BuiltIn=true;
        Shader.stripped=true;
        Check(!OpenControlledPanel(read),"stripped shader");
        Shader.stripped=false;
        Check(!OpenControlledPanel(read+read),"multicast");
        Open();
        head.Position.Z-=.08; // 8 cm to the right in the opening head's frame
        sample.Down=true;
        Step();
        Check(Material.last.Panel.visible[159*600+35]==new Color32(255,203,93,255),"pressed texture");
        for(int i=0;i<8;i++)
        {
            var p=GL.vertices[i];
            int sign=i<4?-1:1;
            double u=i%4>=2?1:0, v=i%4==1 || i%4==2?1:0;
            double x=.6*u-.3-.08-sign*.032, z=.99;
            double s=Math.Sin(sign*.1), c=Math.Cos(.1);
            Check(p.target==eyes[i/4] && p.u==u && p.v==v &&
                Math.Abs(p.x-(c*x-s*z))<1e-6 && Math.Abs(p.y-(.2*v-.1))<1e-6 &&
                Math.Abs(p.z+(s*x+c*z))<1e-6,"eye corner "+i);
            Check(Math.Abs(p.bounds.left/p.bounds.near-(-1+.2*sign))<1e-6 &&
                Math.Abs(p.bounds.top/p.bounds.near-1.1)<1e-6,"asymmetric projection");
        }
        head.Rotation=Orientation.Yaw(.6);
        sample.Down=false;
        Step();
        Check(GL.vertices.Count==0 && session.CameraShortcutCount==expectedCount && Logger.applied==1 &&
            origin.Center.Z==head.Position.Z && Math.Abs(origin.Yaw.Y-Math.Sin(.3))<1e-6,"latest head");
        CheckStatus();
        Closed();
        var originalCenter=origin.Center;
        var originalYaw=origin.Yaw;
        foreach (var failure in new[] { "orthographic", "target", "ambiguous" })
        {
            Open(); sample.Down=true; Step();
            sample.Down=false;
            Step(beforeSelection: () => {
                if (failure=="orthographic") desktop.orthographic=true;
                if (failure=="target") desktop.targetTexture=eyes[0];
                if (failure=="ambiguous") Camera.allCameras=new[] { desktop, new Camera() };
                Check(cameras.Current==desktop,"camera should still be live");
            }, viewport: failure=="ambiguous" ? CameraViewport.Parse("0,0,0,1,1") : null);
            Closed();
            Check(cameras.Current==null && session.CameraShortcutCount==expectedCount && Logger.applied==1 &&
                origin.Center.Equals(originalCenter) && origin.Yaw.Equals(originalYaw) &&
                GL.vertices.Count==0,"ineligible release "+failure);
            desktop.orthographic=false;
            desktop.targetTexture=null;
            Camera.allCameras=new[] { desktop };
            pendingCamera=cameras.Select(desktop);
        }
        Open(); sample.Down=true;
        var previousDepth=RenderTexture.scratch;
        Step(renderTime:.251);
        Check(GL.vertices.Count==0 && RenderTexture.scratch==previousDepth,"expired press drawn");
        Closed();
        Open();
        sample.Aim.Position.Z-=.2;
        sample.Down=true; Step();
        sample.Down=false; Step(); Closed();
        sample.Aim=opening;
        foreach(var loss in new Action[] {
            ()=>sample.Exclusive=false, ()=>sample.Source++, ()=>sample.OriginEpoch++, ()=>generation++,
            ()=>frameId++, ()=>now+=.3, ()=>eligible=false, ()=>system.available=false,
            ()=>OnApplicationFocus(false), ()=>CloseControlledPanel(read)
        })
        {
            Open(); sample.Down=true; Step(); loss(); sample.Down=false; Step(); Closed();
            sample.Exclusive=eligible=system.available=true;
        }
        Open(); Step(ETrackingResult.Running_OutOfRange); Closed();
        Check(OpenControlledPanel((g,f,h)=>sample),"stale reader"); Step(); Closed();
        ReadControlledPanelPointer interrupt=null;
        interrupt=(g,f,h)=> {
            CloseControlledPanel(interrupt);
            Check(!OpenControlledPanel(read),"reentrant open");
            return sample;
        };
        Check(OpenControlledPanel(interrupt),"interrupted reader"); Step(); Closed();
        Open(); poseCommands.RequestShortcut(now,true,true); Step();
        Check(origin.Center.Equals(opening.Position) && session.CameraShortcutCount==expectedCount &&
            Logger.applied==1,"keyboard priority");
        Closed();
        Check(OpenControlledPanel((g,f,h)=>throw new Exception()),"fault reader"); Step(); Closed();
        Open(); GL.failAt=5;
        try { Step(); throw new Exception("missed draw failure"); }
        catch(InvalidOperationException error) when(error.Message=="second eye") { ResetPanel(); }
        CheckRestored(); Closed();
        GL.failAt=-1;
        Check(!OpenControlledPanel(read, (ControlledPanelPlacement)99),"invalid placement");
        foreach (var placement in new[] { ControlledPanelPlacement.HeadFollow, ControlledPanelPlacement.Wrist })
        {
            bool wrist = placement == ControlledPanelPlacement.Wrist;
            head = new RigidPose(new Position(0,1,0), Orientation.Identity);
            sample.Wrist = new RigidPose(new Position(0,1,.45), Orientation.Identity);
            sample.Aim = head;
            sample.Down = true;
            Check(OpenControlledPanel(read, placement),"open moving panel");
            Step();
            Check(GL.vertices.Count == 8 && Math.Abs(panel.Anchor.Position.Z - (wrist ? .57 : 1)) < 1e-6,
                "initial moving anchor");
            sample.Down = false;
            Step();
            var moved = new RigidPose(new Position(.25,1,.45), Orientation.Yaw(.3));
            if (wrist) sample.Wrist = moved;
            else head = moved;
            sample.Aim = moved;
            sample.Down = true;
            Step();
            var expected = moved.Position + moved.Rotation.Rotate(new Position(0,0,wrist ? .12 : 1));
            Check((panel.Anchor.Position - expected).Equals(new Position()) &&
                panel.Anchor.Rotation.Equals(moved.Rotation) && panel.Pressed == PanelAction.Recenter &&
                GL.vertices.Count == 8, "moving panel draw and hit use the same pose");
            if (wrist) { sample.Wrist = null; Step(); }
            else Step(ETrackingResult.Running_OutOfRange);
            Check(panelReader==read && !panel.Visible && panel.Pressed==PanelAction.None &&
                GL.vertices.Count==0 && Material.last.destroyed, "loss hides and disposes moving panel");
            // The outer render loop may successfully submit a degraded HMD
            // frame, leaving ordinary render activity eligible throughout loss.
            AcknowledgePanelSubmit();
            Check(!panelRecoverySubmitted,"degraded frame cannot authorize recovery");
            if (wrist) sample.Wrist = moved;
            else
            {
                sample.Down = false;
                Step();
                Check(rendering && !panel.Visible && !panelRecoverySubmitted,
                    "a healthy pose with active rendering still needs its acknowledged submit");
                Step(ETrackingResult.Running_OutOfRange);
                AcknowledgePanelSubmit();
                Check(!panelRecoverySubmitted,"repeated loss clears the previously healthy candidate");
                rendering = false;
                Check(panelReader==read && !panel.Visible && PanelRegistrationEligible(),
                    "wait for resumed scene submission");
                Step();
                Check(!panel.Visible && !panelRecoverySubmitted,"unsubmitted healthy frame stays hidden");
                rendering = true;
                sample.Down = true;
            }
            Step();
            AcknowledgePanelSubmit();
            Check(panelRecoverySubmitted && !panel.Visible,"healthy frame acknowledges recovery gate");
            Step();
            Check(!panel.Visible && GL.vertices.Count==0,"held input cannot wake moving panel");
            sample.Down = false;
            Step();
            Check(panel.Visible && panel.Pressed==PanelAction.None && GL.vertices.Count==8 &&
                Logger.applied==1,"neutral wakes without releasing cancelled press");
            sample.Down = true;
            Step();
            Check(panel.Pressed==PanelAction.Recenter,"new press after tracking recovery");
            sample.Aim.Position.X += 2;
            sample.Down = false;
            Step();
            Check(panel.Visible && Logger.applied==1,"off-target release after recovery");
            // Native invalid-pose callbacks enter this same suspension path.
            SuspendPanelTracking();
            sample.OriginEpoch++;
            Step();
            AcknowledgePanelSubmit();
            Step();
            Closed();
            Check(OpenControlledPanel(read, placement),"open for recovery timeout");
            Step();
            SuspendPanelTracking();
            now += .26;
            Step();
            Closed();
        }
        head = new RigidPose(new Position(0,1,0), Orientation.Identity);
        sample.Wrist = null;
        void Edit()
        {
            sample.Aim = head;
            sample.Down = true;
            Check(OpenControlledPanelSettings(read) && !OpenControlledPanel(read), "settings exclusive registration");
            Step();
            Check(panel.Visible && panel.EditingPlacement && panelPlacement == session.AppliedPanelPlacement, "settings opens at default");
            sample.Down = false;
            Step();
        }
        void PointAt(int x, int y)
        {
            var offset = new Position((x-300)/1000.0,(100-y)/1000.0,-1);
            sample.Aim = new RigidPose(panel.Anchor.Position + panel.Anchor.Rotation.Rotate(offset),panel.Anchor.Rotation);
        }
        void Click(int x, int y)
        {
            PointAt(x,y);
            sample.Down = true;
            Step();
            sample.Down = false;
            Step();
        }
        Edit();
        Click(400,50);
        Check(panel.Visible && panelPlacement == ControlledPanelPlacement.HeadFollow &&
            session.AppliedPanelPlacement == ControlledPanelPlacement.Fixed, "stage follow independently of committed default");
        head.Position.X += .2;
        Step();
        Check(Math.Abs(panel.Anchor.Position.X-head.Position.X)<1e-7,"staged follow actually previews motion");
        Click(400,140);
        Closed();
        Check(session.AppliedPanelPlacement == ControlledPanelPlacement.Fixed, "cancel rolls back staging");
        Edit();
        Click(400,50);
        Click(100,140);
        Closed();
        Check(session.AppliedPanelPlacement == ControlledPanelPlacement.HeadFollow, "explicit apply changes default");
        CheckStatus();
        Check(OpenControlledPanel(read),"open using applied setting");
        Step();
        Check(panelPlacement == ControlledPanelPlacement.HeadFollow && !panel.EditingPlacement,"normal panel uses applied default");
        CloseControlledPanel(read);
        Closed();
        foreach (var loss in new[] { "tracking", "focus", "camera", "origin", "teardown", "expiry" })
        {
            Edit();
            Click(100,50);
            Check(panelPlacement == ControlledPanelPlacement.Fixed, "stage fixed in follow session");
            PointAt(100,140);
            sample.Down = true;
            Step();
            Check(panel.Pressed == PanelAction.Apply,"apply pressed");
            sample.Down = false;
            if (loss == "tracking") Step(ETrackingResult.Running_OutOfRange);
            else if (loss == "focus") OnApplicationFocus(false);
            else if (loss == "camera")
            {
                Step(beforeSelection: () => desktop.orthographic = true);
                desktop.orthographic = false;
                pendingCamera = cameras.Select(desktop);
            }
            else if (loss == "origin") { ++sample.OriginEpoch; Step(); }
            else if (loss == "expiry") { now += .26; Step(); }
            else CloseControlledPanel(read);
            Closed();
            Check(session.AppliedPanelPlacement == ControlledPanelPlacement.HeadFollow &&
                Logger.applied == 1 && session.CameraShortcutCount == expectedCount,
                "loss cancels staged apply without changing recenter or game state");
        }
        Edit();
        PointAt(100,140);
        sample.Down = true;
        Step();
        Check(panel.Pressed == PanelAction.Apply,"apply pending when desktop changes setting");
        ChangePlacementFromDesktop("fixed");
        sample.Down = false;
        Step();
        Closed();
        Check(session.AppliedPanelPlacement == ControlledPanelPlacement.Fixed,
            "desktop acknowledgment cancels older open preview before release");
        Check(OpenControlledPanel(read, ControlledPanelPlacement.HeadFollow),"open explicit override");
        Step();
        Check(panelPlacement == ControlledPanelPlacement.HeadFollow &&
            session.AppliedPanelPlacement == ControlledPanelPlacement.Fixed, "explicit open overrides preference without saving");
        CloseControlledPanel(read);
        CheckStatus();
        CheckWristGaze();
        CheckMenuEntry();
        CheckGeometry();
        CheckPlacementNavigation();
        CheckContextRay();
        Console.WriteLine("PASS controlled panel stereo, placement, recovery, settings preview/apply/rollback, pointer and cleanup");

        void CheckWristGaze()
        {
            var originBefore=origin.Center;
            var yawBefore=origin.Yaw;
            var countBefore=session.CameraShortcutCount;
            var appliedBefore=Logger.applied;
            var savedHead=head;
            var away=new RigidPose(new Position(0,0,0),Orientation.Identity);
            var gazing=new RigidPose(away.Position,Orientation.Yaw(Math.Atan2(.45,.52)));
            sample.Wrist=new RigidPose(new Position(.45,0,.4),Orientation.Identity);
            sample.Aim=away;
            sample.Down=false;
            head=away;
            Check(ArmControlledWristPanel(read) && !ArmControlledWristPanel(read),"explicit exclusive wrist activation");
            for(int i=0;i<30;i++) Step();
            Check(panelReader==read && !panel.Visible && GL.vertices.Count==0,"watching off wrist does not draw or expire fresh feed");

            head=gazing;
            sample.Down=true;
            Step();
            Check(!panel.Visible && GL.vertices.Count==0,"held input cannot gaze-open the wrist panel");
            sample.Down=false;
            sample.ContextDown=true;
            Step();
            Check(!panel.Visible && GL.vertices.Count==0,"held context cannot gaze-open the wrist panel");
            sample.ContextDown=false;
            Step();
            Check(panel.Visible && GL.vertices.Count==8 && Math.Abs(panel.Anchor.Position.X-.45)<1e-8 &&
                Math.Abs(panel.Anchor.Position.Z-.52)<1e-8,"neutral gaze opens at the tracked wrist");
            foreach(bool releaseOnLookAway in new[]{false,true})
            {
                PointAt(200,100);
                Step();
                sample.Down=true;
                Step();
                Check(panel.Pressed==PanelAction.Recenter,"owned wrist panel captured primary press");
                head=away;
                if (releaseOnLookAway) sample.Down=false;
                Step();
                Closed();
                Check(panelStereo==null,"look-away retires stereo resources immediately");
                head=gazing;
                sample.Down=false;
                Step();
                Closed();

                Check(ArmControlledWristPanel(read),"explicit wrist rearm after look-away");
                Step();
                Check(panel.Visible,"fresh neutral gaze can reopen");
            }
            sample.Wrist=null;
            Step();
            Closed();
            Check(!poseCommands.HasShortcut && Logger.applied==appliedBefore &&
                session.CameraShortcutCount==countBefore && origin.Center.Equals(originBefore) && origin.Yaw.Equals(yawBefore),
                "look-away and wrist loss retire without changing gameplay tracking");
            head=savedHead;
            sample.Aim=head;
        }

        void CheckContextRay()
        {
            head = new RigidPose(new Position(0, 1, 0), Orientation.Identity);
            sample.Aim = head;
            sample.Down = sample.ContextDown = false;
            var center = origin.Center;
            var yaw = origin.Yaw;
            var shortcutCount = session.CameraShortcutCount;
            var recenterCount = Logger.applied;
            var defaultPlacement = session.AppliedPanelPlacement;
            var gameplay = new System.Collections.Generic.List<string>();
            ulong sequence = 0;
            using var handoff = BindControlledPanelAimHandoff();
            Check(handoff != null && BindControlledPanelAimHandoff() == null, "one cooperative ray owner");
            Check(Task.Run(() =>
            {
                try { handoff.TryRoute(1, head, true, true, true, false, false, out _); return false; }
                catch (InvalidOperationException) { return true; }
            }).Result, "foreign thread cannot route gameplay aim");

            void Feed(string tag, int x, bool ownsInput = true, bool tracked = true)
            {
                var current = new RigidPose(new Position(x, 2, 3), Orientation.Identity);
                if (handoff.TryRoute(++sequence, current, ownsInput, true, tracked,
                    sample.Down, sample.ContextDown, out var output))
                {
                    Check(output.Position.X == x && output.Position.Y == 2 && output.Position.Z == 3 &&
                        output.Rotation.W == 1, "gameplay receives the current authored game ray");
                    gameplay.Add(tag);
                }
            }

            Step();
            Feed("before-open", 11);
            Edit();
            var staged = defaultPlacement == ControlledPanelPlacement.Fixed
                ? ControlledPanelPlacement.HeadFollow : ControlledPanelPlacement.Fixed;
            Click(staged == ControlledPanelPlacement.Fixed ? 100 : 400, 50);
            Check(panelPlacement == staged &&
                session.AppliedPanelPlacement == defaultPlacement, "primary preview leaves the saved choice alone");
            PointAt(100, 140);
            sample.ContextDown = true;
            Step();
            Check(panel.Pressed == PanelAction.Apply, "context press captures a real target");
            Feed("reserved-context", 12);
            sample.Down = true;
            Step();
            sample.ContextDown = false;
            Step();
            sample.Down = false;
            Step();
            Check(panel.Visible && panel.Pressed == PanelAction.None &&
                session.AppliedPanelPlacement == defaultPlacement, "overlapping buttons do not apply or cancel");

            sample.ContextDown = true;
            Step();
            PointAt(299, 99);
            sample.ContextDown = false;
            Step();
            Check(panel.Visible && panel.Pressed == PanelAction.None, "context release off the original target is inert");
            PointAt(100, 140);
            sample.ContextDown = true;
            Step();
            sample.ContextDown = false;
            Step();
            Closed();
            Feed("release-frame", 13);
            sample.ContextDown = true;
            Step();
            Feed("held-tail", 14);
            sample.ContextDown = false;
            Step();
            Feed("after-context", 15);

            sample.Aim = head;
            Check(OpenControlledPanel(read, ControlledPanelPlacement.Fixed), "open fixed ray panel for context loss");
            Step();
            PointAt(200, 100);
            Step();
            sample.ContextDown = true;
            Step();
            Check(panel.Pressed == PanelAction.Recenter, "context over recenter is captured");
            Step(ETrackingResult.Running_OutOfRange);
            Closed();
            Feed("bad-tracking", 16, tracked: false);
            Step();
            Feed("held-after-loss", 17);
            sample.ContextDown = false;
            Step();
            Feed("after-loss", 18);

            sample.Aim = head;
            Check(OpenControlledPanel(read, ControlledPanelPlacement.Fixed), "reopen explicitly");
            Step();
            PointAt(200, 100);
            Step();
            sample.ContextDown = true;
            Step();
            sample.ContextDown = false;
            Step();
            Closed();
            Feed("close-frame", 19);
            Step();
            Feed("after-close", 20);
            Check(string.Join(" ", gameplay) == "before-open after-context after-loss after-close",
                "independent gameplay aim trace resumes only on a later valid neutral sample");
            Check(session.AppliedPanelPlacement == defaultPlacement && Logger.applied == recenterCount &&
                session.CameraShortcutCount == shortcutCount && !poseCommands.HasShortcut &&
                origin.Center.X == center.X && origin.Center.Y == center.Y && origin.Center.Z == center.Z &&
                origin.Yaw.Equals(yaw), "context dismisses without committing placement or recentering");
            Check(!handoff.TryRoute(sequence, head, true, true, true, false, false, out _),
                "stale gameplay ray cannot replay");
            Check(!handoff.TryRoute(++sequence, head, true, true, true, false, true, out _),
                "stale gameplay ray requires a fresh neutral sample");
            ++generation;
            Check(!handoff.TryRoute(++sequence, head, true, true, true, false, false, out _),
                "a different render generation needs a new aim binding");
        }

        void CheckPlacementNavigation()
        {
            const ControlledPanelNavigation neutral=ControlledPanelNavigation.None;
            const ControlledPanelNavigation submit=ControlledPanelNavigation.Submit;
            var originalPosition=origin.Center;
            var originalRotation=origin.Yaw;
            var originalShortcutCount=session.CameraShortcutCount;
            var white=new Color32(248,252,255,255);
            var accent=new Color32(255,164,104,255);
            sample.Aim=default;
            sample.Down=false;
            void Nav(ControlledPanelNavigation button)
            {
                sample.Navigation=button;
                Step();
            }
            void Edge(ControlledPanelNavigation button)
            {
                Nav(neutral);
                Nav(button);
            }
            Color32 Border(int x,int y) => Material.last.Panel.visible[(199-y)*600+x];
            Check(OpenControlledPanelSettings(read,navigation:true),"explicit navigation editor");
            Nav(submit);
            Nav(submit);
            Check(panel.NavigatingPlacement && panel.Hover==PanelAction.PreviewFixed && Border(20,20)==white,
                "held opening Submit cannot act; applied option gets visible focus");
            Edge(ControlledPanelNavigation.Up);
            Check(panel.Hover==PanelAction.PreviewFixed,"focus does not wrap");
            Edge(ControlledPanelNavigation.Right);
            Nav(ControlledPanelNavigation.Down);
            Check(panel.Hover==PanelAction.PreviewFollow && Border(310,20)==white && Border(20,20)==accent &&
                GL.vertices.Count==8,"focus distinguishes staged placement in both-eye draw; no move without neutral");
            Edge(submit);
            Check(panelPlacement==ControlledPanelPlacement.HeadFollow &&
                session.AppliedPanelPlacement==ControlledPanelPlacement.Fixed && panel.Hover==PanelAction.PreviewFollow,
                "Submit previews without saving and keeps focus");
            Edge(ControlledPanelNavigation.Down);
            Check(panel.Hover==PanelAction.Cancel,"down reaches Cancel from Follow");
            Edge(ControlledPanelNavigation.Left);
            Check(panel.Hover==PanelAction.Apply && Border(20,110)==white,"left reaches Apply");
            Edge(submit);
            Closed();
            Check(session.AppliedPanelPlacement==ControlledPanelPlacement.HeadFollow,"Apply commits exactly one staged default");
            CheckStatus();

            Check(OpenControlledPanelSettings(read,navigation:true),"open navigation again");
            Nav(neutral);
            Check(panel.Hover==PanelAction.PreviewFollow,"new focus follows committed choice");
            Edge(ControlledPanelNavigation.Left);
            Edge(submit);
            Edge(ControlledPanelNavigation.Back);
            Closed();
            Check(session.AppliedPanelPlacement==ControlledPanelPlacement.HeadFollow,"Back discards navigation preview");

            foreach (var loss in new[]{"focus","desktop-revision","mixed-pointer","mixed-context","bad-action","stale-frame"})
            {
                Check(OpenControlledPanelSettings(read,navigation:true),"navigation loss fixture");
                Nav(neutral);
                Edge(ControlledPanelNavigation.Left);
                Edge(submit);
                Edge(ControlledPanelNavigation.Down);
                Nav(neutral);
                Check(panel.Hover==PanelAction.Apply,"focus is on Apply before invalidation");
                if (loss=="focus") OnApplicationFocus(false);
                if (loss=="desktop-revision") ChangePlacementFromDesktop("head-follow");
                if (loss=="mixed-pointer") sample.Down=true;
                if (loss=="mixed-context") sample.ContextDown=true;
                if (loss=="stale-frame") ++frameId;
                Nav(loss=="bad-action" ? (ControlledPanelNavigation)99 : submit);
                Closed();
                sample.Down=sample.ContextDown=false;
                Check(session.AppliedPanelPlacement==ControlledPanelPlacement.HeadFollow,
                    "invalid navigation cannot apply the staged Fixed choice");
            }

            const ControlledPanelMenuButtons key=ControlledPanelMenuButtons.Keyboard;
            using var menu=BindControlledPanelMenu(read,key,settings:true,navigation:true);
            Check(menu!=null,"owned menu can open the navigation editor");
            menu.Sample(1,ControlledPanelMenuButtons.None,true,true,true);
            Check(menu.Sample(2,key,true,true,true)==ControlledPanelMenuButtons.None,"menu key stays reserved");
            Nav(neutral);
            Check(menuPanelOpen && panel.NavigatingPlacement,"menu selects the explicit navigation route");
            Edge(ControlledPanelNavigation.Back);
            Closed();
            Check(origin.Center.Equals(originalPosition) && origin.Yaw.Equals(originalRotation) &&
                session.CameraShortcutCount==originalShortcutCount,"editor navigation never changes gameplay tracking");
            sample.Navigation=neutral;
            sample.Aim=head;
        }

        void CheckGeometry()
        {
            head=opening;
            sample.Down=false;
            sample.Aim=head;
            var hudTarget=new RenderTexture();
            var hudViewport=new Rect(.1f,.2f,.5f,.6f);
            var hudCamera=new Camera {orthographic=true,targetTexture=hudTarget,rect=hudViewport};
            var sceneCameras=new[] {desktop,hudCamera};
            Camera.allCameras=sceneCameras;
            var sceneCenter=origin.Center;
            var sceneYaw=origin.Yaw;

            void CheckPair(double distance,double scale,double headRight=0,double headUp=0)
            {
                Check(GL.vertices.Count==8,"independent panel emits four corners per eye");
                for(int i=0;i<8;i++)
                {
                    var corner=GL.vertices[i];
                    int sign=i<4?-1:1;
                    double u=i%4>=2?1:0, v=i%4==1 || i%4==2?1:0;
                    double x=(u-.5)*.6*scale-sign*.032-headRight, z=distance-.01;
                    double s=Math.Sin(sign*.1), c=Math.Cos(.1);
                    Check(corner.target==eyes[i/4] && corner.u==u && corner.v==v &&
                        Math.Abs(corner.x-(c*x-s*z))<1e-6 &&
                        Math.Abs(corner.y-((v-.5)*.2*scale-headUp))<1e-6 &&
                        Math.Abs(corner.z+(s*x+c*z))<1e-6,"independent scaled eye corner "+i);
                }
                Check(Camera.allCameras==sceneCameras && cameras.Current==desktop &&
                    hudCamera.orthographic && hudCamera.targetTexture==hudTarget && hudCamera.rect==hudViewport &&
                    !hudTarget.destroyed && origin.Center.Equals(sceneCenter) && origin.Yaw.Equals(sceneYaw),
                    "game HUD camera, viewport, target and tracking stay unchanged");
            }
            void Probe(double distance,double scale,double slope,double height,PanelAction expected,
                       double headRight=0,double headUp=0)
            {
                // The ray is authored from the opening pose, never from the model's anchor or hit bounds.
                var start=opening.Position+opening.Rotation.Rotate(new Position(0,height,0));
                var rotation=opening.Rotation*Orientation.Yaw(Math.Atan(slope));
                sample.Aim=new RigidPose(start,rotation);
                Step();
                Check(panel.Hover==expected,$"ray slope {slope}, height {height}, distance {distance}, scale {scale}");
                CheckPair(distance,scale,headRight,headUp);
            }
            foreach(var invalid in new[] {(.0,1.0),(5.01,1.0),(double.NaN,1.0),(1.0,.24),(1.0,4.01),(1.0,double.PositiveInfinity)})
                Check(!OpenControlledPanel(read,ControlledPanelPlacement.Fixed,invalid.Item1,invalid.Item2),
                    "refuse invalid panel geometry");
            Check(panelReader==null,"geometry refusal does not retain a registration");
            foreach(var geometry in new[] {
                (distance:1.0, scale:1.0, right:PanelAction.Close, left:PanelAction.Recenter, top:PanelAction.None),
                (distance:2.0, scale:1.0, right:PanelAction.None, left:PanelAction.None, top:PanelAction.None),
                (distance:1.0, scale:1.5, right:PanelAction.None, left:PanelAction.Recenter, top:PanelAction.Recenter),
                (distance:2.0, scale:1.5, right:PanelAction.Close, left:PanelAction.None, top:PanelAction.Recenter)
            })
            {
                Check(OpenControlledPanel(read,ControlledPanelPlacement.Fixed,geometry.distance,geometry.scale),"explicit panel geometry");
                Step();
                CheckPair(geometry.distance,geometry.scale);
                // These fixed rays put the right hit in Close, the button gap, or outside the panel.
                Probe(geometry.distance,geometry.scale,.165,0,geometry.right);
                Probe(geometry.distance,geometry.scale,-.25,0,geometry.left);
                Probe(geometry.distance,geometry.scale,0,.085,geometry.top);
                head=new RigidPose(opening.Position+opening.Rotation.Rotate(new Position(.12,.03,0)),opening.Rotation);
                Probe(geometry.distance,geometry.scale,.165,0,geometry.right,.12,.03);
                CloseControlledPanel(read);
                head=opening;
                sample.Aim=head;
            }
            Check(OpenControlledPanel(read,ControlledPanelPlacement.HeadFollow,1.75,1.25),"custom head follow");
            Step();
            head.Position.Z-=.15;
            Step();
            CheckPair(1.75,1.25);
            Step(ETrackingResult.Running_OutOfRange);
            Check(panelSuspended && !panel.Visible,"custom follow suspends on tracking loss");
            Step();
            AcknowledgePanelSubmit();
            sample.Down=true;
            Step();
            Check(!panel.Visible,"held input cannot recover custom geometry");
            sample.Down=false;
            Step();
            CheckPair(1.75,1.25);
            CloseControlledPanel(read);
            sample.Wrist=head;
            Check(OpenControlledPanel(read,ControlledPanelPlacement.Wrist,.25,.5),"custom wrist geometry");
            Step();
            CheckPair(.25,.5);
            CloseControlledPanel(read);
            sample.Wrist=null;
            Check(OpenControlledPanel(read,ControlledPanelPlacement.Fixed),"default geometry after custom opens");
            Step();
            CheckPair(1,1);
            CloseControlledPanel(read);
            Camera.allCameras=new[] {desktop};
        }

        void CheckMenuEntry()
        {
            const ControlledPanelMenuButtons keyboard = ControlledPanelMenuButtons.Keyboard;
            const ControlledPanelMenuButtons stick = ControlledPanelMenuButtons.StickClick;
            const ControlledPanelMenuButtons both = keyboard | stick;
            const ControlledPanelMenuButtons neutral = ControlledPanelMenuButtons.None;
            var gameplay = new System.Collections.Generic.List<string>();
            var observed = new System.Collections.Generic.List<string>();
            sample.Aim=head;
            sample.Down=false;
            using var menu = BindControlledPanelMenu(read,both);
            Check(menu!=null && BindControlledPanelMenu(read,both)==null,"one owned menu binding");
            Check(Task.Run(() =>
            {
                try { menu.Sample(1,keyboard,true,true,true); return false; }
                catch (InvalidOperationException) { return true; }
            }).Result,"foreign thread cannot route menu input");
            ulong sequence=0;
            void Feed(string tag,ControlledPanelMenuButtons buttons,bool local=true,bool focused=true,bool tracked=true)
            {
                var forwarded=menu.Sample(++sequence,buttons,local,focused,tracked);
                if(forwarded!=neutral) gameplay.Add(tag+"="+forwarded);
                observed.Add(tag+"="+(menuPanelOpen?"open":"closed"));
            }
            Feed("initial-held",keyboard);
            Feed("neutral",neutral);
            Feed("open-key",keyboard);
            Step();
            Check(panel.Visible && GL.vertices.Count==8,"owned key opens the existing stereo panel");
            Feed("held-both",both);
            Feed("stick-tail",stick);
            Feed("rearm",neutral);
            Feed("close-stick",stick);
            Closed();
            Feed("close-tail",stick);
            Feed("rearm-again",neutral);
            Feed("open-both",both);
            Step();
            PointAt(200,100);
            Step();
            sample.Down=true;
            Step();
            Check(panel.Pressed==PanelAction.Recenter,"menu loss interrupts a real pending recenter press");
            var appliedBeforeLoss=Logger.applied;
            Feed("ownership-loss",keyboard,local:false);
            Closed();
            Check(Logger.applied==appliedBeforeLoss,"cancelling menu input never applies the held action");
            sample.Down=false;
            Feed("held-recovery",keyboard);
            Feed("release",neutral);
            Feed("open-after-loss",stick);
            Step();
            OnApplicationFocus(false);
            Closed();
            Feed("held-after-focus",stick);
            Feed("focus-neutral",neutral);
            Feed("open-for-tracking-loss",keyboard);
            Step();
            Step(ETrackingResult.Running_OutOfRange);
            Closed();
            Feed("held-after-tracking",keyboard);
            Feed("ready-for-stale",neutral);
            Check(menu.Sample(sequence,stick,true,true,true)==neutral && !menuPanelOpen,"stale edge is suppressed");
            Feed("held-after-stale",stick);
            Check(string.Join(" ",observed)=="initial-held=closed neutral=closed open-key=open held-both=open stick-tail=open "+
                "rearm=open close-stick=closed close-tail=closed rearm-again=closed open-both=open ownership-loss=closed "+
                "held-recovery=closed release=closed open-after-loss=open held-after-focus=closed focus-neutral=closed "+
                "open-for-tracking-loss=open held-after-tracking=closed ready-for-stale=closed held-after-stale=closed",
                "exact independent menu state trace");
            Check(gameplay.Count==0,"independent gameplay sink got no reserved levels");

            Check(OpenControlledPanel(read),"direct open can still use the existing route");
            Feed("direct-neutral",neutral);
            Feed("direct-menu-attempt",stick);
            Check(!menuPanelOpen && panelReader==read,"menu never claims or closes a direct open");
            menu.Dispose();
            Check(panelReader==read,"disposing menu preserves direct open");
            CloseControlledPanel(read);

            using var keyboardOnly = BindControlledPanelMenu(read,keyboard,settings:true);
            Check(keyboardOnly!=null,"single-source binding");
            var control=keyboardOnly.Sample(1,stick,true,true,true);
            if(control!=neutral) gameplay.Add("unreserved="+control);
            Check(string.Join(" ",gameplay)=="unreserved=StickClick","gameplay observer sees unreserved control");
            Check(keyboardOnly.Sample(2,keyboard,true,true,true)==neutral,"settings entry reserves the key");
            Step();
            Check(menuPanelOpen && panel.EditingPlacement,"explicit settings route opens through the same gate");
            keyboardOnly.Cancel();
            Closed();
            ++generation;
            Check(keyboardOnly.Sample(3,neutral,true,true,true)==neutral &&
                keyboardOnly.Sample(4,keyboard,true,true,true)==neutral && !menuPanelOpen,
                "generation change prevents reopen");
        }
    }
}
