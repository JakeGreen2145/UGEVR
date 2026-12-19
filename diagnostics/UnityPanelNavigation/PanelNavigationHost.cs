using System;
using System.IO;
using System.Threading;
using Ugevr;
using UnityEngine;
using Valve.VR;

// Fixture seam for the production panel partial. Native submission and application
// focus are supplied by the authored fixture; camera selection and panel state are real.
public sealed partial class Injector : IDisposable
{
    readonly CVRSystem system = new CVRSystem(), compositor = new CVRSystem();
    readonly PoseCommands poseCommands = new PoseCommands();
    readonly CameraLifetime cameras = new CameraLifetime(new RenderActivity());
    readonly object universal = null, highDefinition = null;
    readonly RenderTexture[] eyes;
    readonly InjectorSession session;
    readonly GameObject desktop;
    readonly Camera camera;
    readonly string statusPath;
    readonly GameplayObserver gameplay = new GameplayObserver();
    readonly RigidPose head;
    long pendingCamera;
    ulong generation = 1, frameId;
    double now;
    ControlledPanelNavigation navigation;

    Injector(RenderTexture[] eyes, RigidPose head, string directory)
    {
        this.eyes = eyes;
        this.head = head;
        statusPath = Path.Combine(directory, "injector-status.yaml");
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
            session = new InjectorSession(Guid.NewGuid().ToString("D"), directory, process.Id);
        desktop = new GameObject("Controlled panel desktop camera");
        camera = desktop.AddComponent<Camera>();
        pendingCamera = cameras.Select(camera);
        panelThread = Thread.CurrentThread;
        Publish(true);
    }

    bool ShortcutContextEligible() => CameraLifetime.DesktopCandidate(cameras.Current);
    bool ShortcutEligible() => ShortcutContextEligible();
    double InputClock() => now;

    void Publish(bool force)
    {
        session.Publish(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(now),
            Application.unityVersion, true, false, false, 0, force, generation, frameId);
        if (session.LastError.Length != 0) throw new InvalidOperationException(session.LastError);
    }

    static class Logger
    {
        public static void LogInfo(string message) => Debug.Log(message);
        public static void LogWarning(string message) => Debug.LogWarning(message);
    }

    ControlledPanelPointer Read(ulong generation, ulong frame, RigidPose pose)
    {
        return new ControlledPanelPointer {
            Generation = generation, Frame = frame, Source = 1, OriginEpoch = 1,
            Exclusive = true, Navigation = navigation
        };
    }

    // Independent gameplay sink sees only the menu-filtered shared buttons.
    // Directions/Submit/Back are delivered solely on Read's dedicated channel.
    sealed class GameplayObserver
    {
        ControlledPanelMenuButtons previous;
        public int KeyboardEdges { get; private set; }
        public int StickEdges { get; private set; }

        public void Receive(ControlledPanelMenuButtons levels)
        {
            var edges = levels & ~previous;
            if ((edges & ControlledPanelMenuButtons.Keyboard) != 0) KeyboardEdges++;
            if ((edges & ControlledPanelMenuButtons.StickClick) != 0) StickEdges++;
            previous = levels;
        }
    }

    internal static void RunOwnedPlacement(RenderTexture[] eyes, RigidPose head, string output,
        Action<string, Action> capturePair)
    {
        using (var host = new Injector(eyes, head, Path.Combine(output, "owned-session")))
        using (var trace = new StreamWriter(Path.Combine(output, "owned-trace.txt")))
            host.Exercise(trace, capturePair);
    }

    void Exercise(StreamWriter trace, Action<string, Action> capturePair)
    {
        const ControlledPanelMenuButtons keyboard = ControlledPanelMenuButtons.Keyboard;
        const ControlledPanelMenuButtons stick = ControlledPanelMenuButtons.StickClick;
        const ControlledPanelNavigation neutral = ControlledPanelNavigation.None;
        const ControlledPanelNavigation submit = ControlledPanelNavigation.Submit;
        const ControlledPanelNavigation right = ControlledPanelNavigation.Right;
        var optics = new StereoOptics(system);
        using (var menu = BindControlledPanelMenu(Read, keyboard, settings: true, navigation: true))
        {
            if (menu == null) throw new InvalidOperationException("Controlled menu registration was refused.");
            void Step(string name, ControlledPanelNavigation action = neutral,
                ControlledPanelMenuButtons buttons = ControlledPanelMenuButtons.None,
                bool ownsInput = true, bool capture = false)
            {
                frameId++;
                now += .01;
                navigation = action;
                gameplay.Receive(menu.Sample(frameId, buttons, ownsInput, focused: true, tracked: true));
                SamplePanel(head, ETrackingResult.Running_OK);
                pendingCamera = cameras.Select(camera);
                if (panelSample.HasValue) CommitPanelSample(pendingCamera, head);
                if (capture) capturePair(name, () => DrawPanel(optics, head));
                var placement = PanelPlacementSettings.FormatDefault(session.AppliedPanelPlacement);
                var expected = "panel_placement: '" + placement + "'";
                var persisted = Array.FindAll(File.ReadAllLines(statusPath),
                    line => line.StartsWith("panel_placement:", StringComparison.Ordinal));
                if (persisted.Length != 1 || persisted[0] != expected)
                    throw new InvalidOperationException("Session placement heartbeat differs at " + name);
                trace.WriteLine(FormattableString.Invariant(
                    $"{name} {panel.Hover} {(panel.Visible ? panelPlacement.ToString() : "None")} {placement} {gameplay.KeyboardEdges} {gameplay.StickEdges}"));
            }

            Step("owned-gameplay", buttons: keyboard | stick, ownsInput: false);
            Step("owned-neutral");
            Step("owned-open-held", right, keyboard | stick);
            Step("owned-still-held", right, keyboard);
            Step("owned-release");
            Step("owned-right", right);
            Step("owned-preview-neutral");
            Step("owned-preview", submit, capture: true);
            Step("owned-loss", submit, ownsInput: false, capture: true);
            Step("owned-unarmed", submit, keyboard);
            Step("owned-rearm");
            Step("owned-open", submit, keyboard);
            Step("owned-apply-neutral");
            Step("owned-apply-right", right);
            Step("owned-apply-preview-neutral");
            Step("owned-apply-preview", submit);
            Step("owned-down-neutral");
            Step("owned-down", ControlledPanelNavigation.Down);
            Step("owned-left-neutral");
            Step("owned-left", ControlledPanelNavigation.Left);
            Step("owned-submit-neutral");
            Step("owned-applied", submit, capture: true);
            Step("owned-reopen-neutral");
            Step("owned-reopen", buttons: keyboard, capture: true);
        }
    }

    public void Dispose()
    {
        try { ResetPanel(); }
        finally
        {
            cameras.Dispose();
            UnityEngine.Object.Destroy(desktop);
        }
    }
}

namespace Ugevr
{
    internal static class ViewmodelPass
    {
        internal static bool BuiltIn => true;
    }
}
