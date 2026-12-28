using System;
using System.Reflection;
using Ugevr;
using Hub = UnityEngine.InputSystem.InputSystem;

static partial class DualGamepadChecks
{
    static void PanelCaptureChecks(Action<bool, string> check)
    {
        foreach (bool rightConfirm in new[] { false, true })
        {
            Hub.Reset();
            PublicOwnedGamepad pad = null;
            var policy = new OpenVrDualGamepadDiagnostic(() => pad = new PublicOwnedGamepad(
                Assembly.GetExecutingAssembly(), false, OuterGamepadCompatibilityProfile.LayoutPrefix,
                OwnedGamepadButton.West, true, true, true, true, rightConfirm),
                5, .2, "refuse", true, true, true, true, rightConfirm);
            var gate = new PairedPanelReservation();
            int reads = 0, releases = 0, shortcuts = 0;
            bool open = false;
            policy.RepeatResume = true;
            var preset = GamePreset.Parse(rightConfirm ? GamePreset.RightConfirmOuter : GamePreset.AnalogOuter);
            policy.Motion = MotionSticks.Create(preset, GameplayRoute.Gamepad, true, true, 4, 30, false, () => open);
            policy.Shortcuts = new CameraShortcuts((slot, x, y) => shortcuts++, () => shortcuts++);
            policy.ReservePanelInput = (sample, neutral, time) =>
            {
                ++reads;
                bool wasOpen = open;
                bool click = (sample.Right.Pressed & (1UL << 32)) != 0;
                if (click) open = !open;
                return gate.Sample(wasOpen, open, click, neutral);
            };
            policy.ReleasePanelInput = () => { ++releases; open = false; };
            Admit(policy, Pair());
            check(reads == 0 && policy.Started, "no panel callback during pair admission");
            double now = .2;
            void Feed(LegacyPairSample sample)
            {
                policy.Tick(true, true, 1, sample, now += .05);
                Hub.NormalUpdate();
            }
            var moving = Pair();
            moving.Right.Trigger = .9;
            moving.Right.Pressed = 128;
            moving.Left.Pressed = 128;
            moving.Right.Y = moving.Left.X = .9;
            Feed(moving);
            check(!pad.ReadDual().Neutral, "gameplay reaches the owned gamepad before capture");
            var click = Pair();
            click.Right.Pressed = 1UL << 32;
            Feed(click);
            check(open && pad.ReadDual().Neutral && policy.Queues == 2, "opening actively clears the previously queued gamepad state");
            Feed(Pair());
            Feed(moving);
            var chord = Pair();
            chord.Right.Pressed = 2;
            chord.Right.X = 1;
            Feed(chord);
            Feed(Pair());
            chord.Right.X = 0;
            chord.Right.Trigger = 1;
            Feed(chord);
            Feed(Pair());
            chord.Right.Trigger = 0;
            chord.Left.Pressed = 1UL << 33;
            for (int i = 0; i < 24; i++) Feed(chord);
            check(policy.Queues == 2 && shortcuts == 0 && pad.ReadDual().Neutral,
                "panel captures sticks, buttons, trigger, Confirm, Pause and camera shortcuts");
            Feed(click);
            Feed(moving);
            check(!open && pad.ReadDual().Neutral, "held gameplay cannot leak through close");
            Feed(Pair());
            Feed(moving);
            check(!pad.ReadDual().Neutral, "neutral release restores gameplay");
            Feed(Pair());
            var grip = Pair();
            grip.Left.Pressed = grip.Right.Pressed = 1UL << (int)Valve.VR.EVRButtonId.k_EButton_Grip;
            grip.Left.Forward.v2 = grip.Right.Forward.v2 = 1;
            var tilt = grip;
            tilt.Left.Forward.v0 = tilt.Right.Forward.v0 = .6f;
            tilt.Left.Forward.v2 = tilt.Right.Forward.v2 = .8f;
            var toggle = tilt;
            toggle.Right.Pressed |= 1UL << 32;
            Feed(grip);
            Feed(tilt);
            check(pad.ReadDual().Pad.X > .99 && pad.ReadDual().LookX > .99, "both grips drive the pad before capture");
            Feed(toggle);
            Feed(tilt);
            check(open && pad.ReadDual().Neutral, "the panel cancels both active grips");
            Feed(toggle);
            Feed(tilt);
            check(!open && pad.ReadDual().Neutral, "closing the panel cannot replay held grip motion");
            Feed(Pair());
            Feed(tilt);
            check(pad.ReadDual().Neutral, "first fresh grip after capture establishes a new center");
            Feed(grip);
            check(pad.ReadDual().Pad.X < -.99 && pad.ReadDual().LookX < -.99, "motion resumes from the new center");
            Feed(Pair());
            Feed(click);
            check(policy.PauseForScene(1, now += .05) && releases == 1 && !open,
                "camera loss detaches active menu before release drains");
            Hub.NormalUpdate();
            Feed(Pair());
            policy = policy.ResumeOnce(now += .05, 1);
            check(policy != null, "confirmed scene release permits fresh admission");
            Feed(click);
            check(!open, "held click cannot reopen during admission");
            for (int i = 0; i < 3; i++) Feed(Pair());
            // Admission does not sample the panel. Its first owned neutral sample
            // clears the previous menu's reservation before a fresh grip can start.
            Feed(grip);
            Feed(tilt);
            check(pad.ReadDual().Neutral, "scene admission cannot bypass pending menu release");
            Feed(Pair());
            Feed(grip);
            Feed(tilt);
            check(pad.ReadDual().Pad.X > .99 && pad.ReadDual().LookX > .99, "scene recovery retains both motion bindings");
            Feed(click);
            check(open && policy.Started && pad.ReadDual().Neutral, "same-pair recovery preserves menu reservation");
            int before = reads;
            var replacement = Pair();
            replacement.Right.Identity = "replacement";
            Feed(replacement);
            check(before == reads && releases == 2 && !open && policy.Status == "releasing",
                "replacement controller receives no menu authority and closes the old menu");
            Feed(Pair());
            check(policy.Complete && policy.ReleaseObserved && pad.CleanupConfirmed, "normal neutral teardown survives capture");
        }
    }
}
