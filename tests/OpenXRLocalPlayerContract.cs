// CPU-only Unity lifecycle stand-ins. The real action route, injector partial,
// binding component, paired mapper, native mailbox and scripted loader are linked.
using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Rumble = Ugevr.OpenXRLocalRumbleResult;

namespace UnityEngine
{
    public class DisallowMultipleComponent : Attribute {}
    public class Behaviour {}
    public class GameObject
    {
        public GameObject(string name) {}
        public T AddComponent<T>() where T : MonoBehaviour, new() { return new T { gameObject = this }; }
    }
    public class MonoBehaviour : Behaviour
    {
        public GameObject gameObject = new GameObject("stub");
        internal static int Destroyed;
        protected static void Destroy(GameObject obj) { ++Destroyed; }
        public bool isActiveAndEnabled = true;
    }
    public static class Time { public static int frameCount; }
    public static class Debug { public static void Log(string message) { Console.WriteLine(message); } }
    public class RenderTexture {}
    public class Camera
    {
        public string name = "UGEVR OpenXR eye";
        public bool enabled = false;
        public RenderTexture targetTexture;
        public static event Action<Camera> onPreRender, onPostRender;
        internal static bool Detached { get { return onPreRender == null && onPostRender == null; } }
        public static void Eye(RenderTexture target)
        {
            var camera = new Camera { targetTexture = target };
            onPreRender(camera);
            onPostRender(camera);
        }
    }
    public static class Application { public static bool isFocused = true; }
}

namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal enum Pass { Pending, Submitted, Tick }
        internal Host host;
    }
    internal sealed partial class OpenXRBuiltInOwner
    {
        internal OpenXRD3D11Scheduler scheduler;
        internal OpenXRD3D11Handoff.Frame LastScheduled { get; set; }
        partial void CheckActionCleanup(Host.Status final);
        partial void CaptureActions(OpenXRD3D11Handoff.Frame frame);
    }
}

public partial class Injector : UnityEngine.Behaviour
{
    partial void SelectPairedActions(string loader);
    partial void StartPairedActions();
    partial void CheckLocalActionOwner();
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass);
    partial void ClosePairedActions(bool replacing);
    bool stopXR = false, pumpingXR = false;
    OpenXRBuiltInOwner openXR;
    bool OwnsOpenXR() { return !stopXR; }
    static class Config
    {
        internal static bool Local;
        internal static string Profile = "none";
        internal static readonly Entry<string> Game = new Entry<string> { Value = "steam:1001" };
        internal class Entry<T>
        {
            internal T Value;
            internal event EventHandler SettingChanged;
            internal void Change(T next)
            {
                Value = next;
                if (SettingChanged != null) SettingChanged(this, EventArgs.Empty);
            }
        }
        internal static Entry<T> Bind<T>(string group, string key, T value, string description)
        {
            if (key == "GameplayInputProfile") value = (T)(object)Profile;
            if (key == "OpenXRBindingGameId") return (Entry<T>)(object)Game;
            if (key == "EnableOpenXRLocalPlayer" && Local) value = (T)(object)true;
            return new Entry<T> { Value = value };
        }
    }
    static class Logger { internal static void LogError(string text) { throw new Exception(text); } }
    internal Injector(Host host)
    {
        openXR = new OpenXRBuiltInOwner { scheduler = new OpenXRD3D11Scheduler { host = host } };
    }
    internal void Select(bool local, string profile)
    {
        Config.Local = local;
        Config.Profile = profile;
        SelectPairedActions("scripted");
    }
    internal OpenXRActionRoute Enable()
    {
        Select(true, "none");
        StartPairedActions();
        return openXR.ActionRoute;
    }
    internal void CheckOwner() { CheckLocalActionOwner(); }
    internal OpenXRActionRoute StartRecording()
    {
        Select(false, "none");
        StartPairedActions();
        return openXR.ActionRoute;
    }
    internal void CloseForReplacement() { ClosePairedActions(true); }
    internal OpenXRActionRoute StartReplacement(Host next)
    {
        openXR = new OpenXRBuiltInOwner { scheduler = new OpenXRD3D11Scheduler { host = next } };
        StartPairedActions();
        return openXR.ActionRoute;
    }
    internal void RevokeBinding()
    {
        Config.Game.Change("steam:1002");
        Config.Game.Change("steam:1001");
        try { CheckLocalActionOwner(); }
        catch (InvalidOperationException) {
            ClosePairedActions(true);
            try { StartPairedActions(); }
            catch (InvalidOperationException error) {
                if (!error.Message.StartsWith("OpenXR binding identity revoked")) throw;
                ClosePairedActions(false);
                return;
            }
        }
        throw new Exception("Binding revocation did not survive restore and replacement");
    }
    internal void Pass(OpenXRD3D11Scheduler.Pass pass, OpenXRD3D11Handoff.Frame frame)
    {
        openXR.LastScheduled = frame;
        DeliverPairedActions(pass);
    }
    internal bool LocalSelected { get { return localActions; } }
    internal OpenXRActionSelection Selection { get { return actionSelection; } }
}

internal sealed class LocalPlayerContract
{
    sealed class Player : MonoBehaviour, IOpenXRLocalPlayer, IOpenXRLocalGamepad
    {
        internal readonly List<OpenXRLocalEvent> Events = new List<OpenXRLocalEvent>();
        internal Action During;
        internal bool RefuseSample, RefuseCancel;
        internal bool Held;
        internal int NormalReleases;
        internal int Reads;
        internal LocalGamepadSample Cached;
        internal Action DuringRead;
        public bool TryGetLocalGamepad(out LocalGamepadSample sample)
        {
            ++Reads;
            if (DuringRead != null) DuringRead();
            sample = Cached;
            return true;
        }
        bool receiving;
        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            Check(!receiving, "nested delivery");
            receiving = true;
            try {
                Events.Add(input);
                if (Held && !input.West && input.Phase == OpenXRLocalPhase.Sample) ++NormalReleases;
                Held = input.West;
                if (During != null) During();
                return !(input.Phase == OpenXRLocalPhase.Sample && RefuseSample) &&
                       !(input.Phase == OpenXRLocalPhase.Cancelled && RefuseCancel);
            } finally { receiving = false; }
        }
    }

    readonly Player player = new Player(), peer = new Player();
    readonly OpenXRLocalInput local = new OpenXRLocalInput(), other = new OpenXRLocalInput();
    readonly Injector injector;
    readonly string mode;
    IDisposable menu;
    OpenXRLocalFeedback feedback;
    OpenXRLocalFeedback.SoftwareHost consumer;
    internal readonly OpenXRActionRoute Route;

    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
    static void Refuses(Action call)
    {
        try { call(); } catch (InvalidOperationException) { return; }
        throw new Exception("Expected local refusal");
    }
    static bool Neutral(OpenXRLocalEvent e)
    {
        return !e.West && !e.East && !e.South && !e.Start && e.MoveX == 0 && e.MoveY == 0 &&
               e.LookX == 0 && e.LookY == 0 && e.Trigger == 0;
    }

    internal LocalPlayerContract(Host host, string mode)
    {
        this.mode = mode;
        injector = new Injector(host);
        local.gameObject = player.gameObject;
        other.gameObject = peer.gameObject;
        Refuses(() => local.Bind(injector, player));
        var recording = new Injector(host);
        recording.Select(false, "none");
        Check(!recording.LocalSelected, "local input must be opt-in");
        Refuses(() => recording.CaptureLocalInputForMenu());
        Refuses(() => local.Bind(recording, player));
        Refuses(() => new Injector(host).Select(true, "other"));
        Route = injector.Enable();
        Refuses(() => local.Bind(injector, peer));
        Application.isFocused = false;
        Refuses(() => local.Bind(injector, player));
        Application.isFocused = true;
        player.isActiveAndEnabled = false;
        Refuses(() => local.Bind(injector, player));
        player.isActiveAndEnabled = true;
        local.Bind(injector, player);
        injector.Pass(OpenXRD3D11Scheduler.Pass.Tick, new OpenXRD3D11Handoff.Frame());
        Check(local.Bound && player.Events.Count == 0, "startup tick stole local registration");
        Refuses(() => other.Bind(injector, peer));
        other.Unbind();
        Refuses(() => local.SelectGamepad(peer, 42));
        Refuses(() => local.SelectGamepad(player, 0));
        Refuses(() => local.SelectOpenXR(player));
        if (mode == "menu-fresh") {
            var capture = injector.CaptureLocalInputForMenu();
            bool refused = false;
            var thread = new System.Threading.Thread(() => {
                try { capture.Dispose(); }
                catch (InvalidOperationException) { refused = true; }
            });
            thread.Start();
            thread.Join();
            Check(refused, "background thread released local input");
            Refuses(() => other.Bind(injector, peer));
            capture.Dispose();
            local.Bind(injector, player);
        }
        if (mode == "pad" || mode == "dpad" || mode == "return" || mode == "menu-read") {
            local.SelectGamepad(player, 42);
            Refuses(() => local.SelectGamepad(player, 42));
        }
        if (mode == "dpad") {
            Refuses(() => local.MapDpad(peer, OpenXRLocalStick.Move, OpenXRLocalModifier.West));
            Refuses(() => local.MapDpad(player, OpenXRLocalStick.None, OpenXRLocalModifier.West));
            Refuses(() => local.MapDpad(player, OpenXRLocalStick.Move, (OpenXRLocalModifier)35));
            local.MapConfirm(player, OpenXRLocalConfirmSource.SouthButton);
            Refuses(() => local.MapDpad(player, OpenXRLocalStick.Move, OpenXRLocalModifier.South));
            local.MapDpad(player, OpenXRLocalStick.Move, OpenXRLocalModifier.West);
            Refuses(() => local.MapDpad(player, OpenXRLocalStick.Look, OpenXRLocalModifier.West));
        }
        if (mode == "pad") Refuses(() => local.MapStickDeadzones(player, .5f, .25f));
        if (mode == "disable") {
            Refuses(() => local.MapStickDeadzones(peer, .5f, .25f));
            local.MapStickDeadzones(player, .5f, .25f);
            Refuses(() => local.MapStickDeadzones(player, .3f, .4f));
        }
        if (mode == "pad" || mode == "disable") {
            Refuses(() => local.MapConfirm(peer, OpenXRLocalConfirmSource.SouthButton));
            Refuses(() => local.MapConfirm(player, OpenXRLocalConfirmSource.None));
            Refuses(() => local.MapConfirm(player, (OpenXRLocalConfirmSource)35));
            local.MapConfirm(player, mode == "pad" ? OpenXRLocalConfirmSource.SouthButton : OpenXRLocalConfirmSource.RightTrigger);
            Refuses(() => local.MapConfirm(player, OpenXRLocalConfirmSource.RightTrigger));
        }
        if (mode == "switch" || mode == "pad" || mode == "disable" || mode == "menu-held") {
            Refuses(() => other.RecordFeedback(peer));
            Refuses(() => local.RecordFeedback(peer));
            if (mode == "pad" || mode == "switch") {
                Refuses(() => local.RecordFeedback(player, OpenXRLocalSource.Gamepad, 43));
                feedback = mode == "pad" ? local.RecordFeedback(player, OpenXRLocalSource.Gamepad, 42)
                                          : local.RecordFeedback(player, OpenXRLocalSource.OpenXR, 0);
            } else feedback = local.RecordFeedback(player);
            consumer = feedback.OpenSoftwareHost(player, OpenXRLocalHands.Both);
            Refuses(() => local.RecordFeedback(player));
            player.During = Reply;
        }
    }

    void Reply()
    {
        var input = player.Events[player.Events.Count-1];
        Check(!feedback.TryRumble(peer, input, 1, 1), "peer feedback");
        if (mode == "pad" || mode == "switch") {
            var source = mode == "pad" ? OpenXRLocalSource.Gamepad : OpenXRLocalSource.OpenXR;
            int id = mode == "pad" ? 42 : 0;
            Check(!feedback.TryRumble(player, input, 1, 1), "address bypass");
            Check(feedback.StageRumble(player, input, source, id, .25f, .75f) ==
                  (input.Phase == OpenXRLocalPhase.Sample ? Rumble.Staged : Rumble.Refused), "addressed reply");
            Check(feedback.StageRumble(player, input, source, id, 1, 1) == Rumble.Refused, "duplicate addressed reply");
        } else Check(feedback.TryRumble(player, input, .25f, .75f) == (input.Phase == OpenXRLocalPhase.Sample),
                     "feedback outside a selected sample");
        Check(!feedback.TryRumble(player, input, 1, 1), "duplicate feedback");
        if (input.Phase == OpenXRLocalPhase.Cancelled)
            Check(feedback.Closed && consumer.Closed && consumer.Left.Intensity == 0 &&
                  consumer.Right.Intensity == 0, "late feedback cleanup");
    }

    internal void BeforeFrame(int sample)
    {
        if (mode == "menu-resume" && sample == 1) {
            using (injector.CaptureLocalInputForMenu()) {
                Check(!local.Bound && player.Events.Count == 0, "cancelled before admission");
                Refuses(() => other.Bind(injector, peer));
            }
            local.Bind(injector, player);
        }
        if (sample != 4) return;
        if (mode == "menu-held") {
            player.During = () => {
                Reply();
                player.During = Reply;
                menu = injector.CaptureLocalInputForMenu();
                Check(feedback.Closed && feedback.Accepted == 0, "menu committed a staged reply");
                Check(!local.Bound && player.Held, "expected deferred cancellation");
            };
        }
        if (mode == "menu-read")
            player.DuringRead = () => menu = injector.CaptureLocalInputForMenu();
    }

    static LocalGamepadSample Pad(int frame, bool held)
    {
        return new LocalGamepadSample {
            DeviceId = 42, UnityFrame = frame, Sequence = (ulong)frame,
            State = new OwnedDualPadState {
                Pad = new OwnedPadState { Added=true, Enabled=true, ButtonDown=held, Y=held ? -.4 : 0 },
                LookX = held ? .3 : 0, RightTrigger = held ? .6 : 0, SouthDown=held
            }
        };
    }

    internal void Submit(OpenXRD3D11Handoff.Frame frame)
    {
        player.Cached = Pad(Time.frameCount, Time.frameCount == 4);
        if (mode == "dpad" && Time.frameCount == 4) player.Cached.State.Pad.Y = -.8;
        if (mode == "menu-pending" && Time.frameCount == 4)
            menu = injector.CaptureLocalInputForMenu();
        injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, frame);
        if (consumer != null)
            Check(consumer.TryConsume() == (Time.frameCount == 4 && mode != "menu-held"),
                  "host missed accepted feedback or consumed a cancelled offer");
        injector.Pass(OpenXRD3D11Scheduler.Pass.Pending, frame);
        if (consumer != null) Check(!consumer.TryConsume(), "duplicate pending feedback");
    }

    internal void CheckFrame(int sample)
    {
        Check(peer.Events.Count == 0 && !other.Bound, "peer received local input");
        if (mode.StartsWith("menu-") && mode != "menu-fresh") {
            CheckMenu(sample);
            return;
        }
        if (mode == "return") {
            if (sample == 1) local.SelectOpenXR(player);
            Check(player.Reads == 1 && player.Events.Count == 0, "replayed pre-switch neutral or held XR");
            return;
        }
        if (mode == "dpad") {
            Check(player.Events.Count == (sample < 3 ? 0 : sample == 3 ? 1 : sample == 4 ? 2 : 3),
                  "unexpected shifted delivery");
            if (sample == 4) {
                var e = player.Events[1];
                Check(e.DpadShifted && e.Dpad == OpenXRLocalDirection.Down && e.MoveY == 0 && !e.West &&
                      e.Confirm && e.South && e.LookX == .3 && e.Trigger == .6, "shift consumed unrelated controls");
                local.SelectOpenXR(player);
                var cancel = player.Events[2];
                Check(cancel.Phase == OpenXRLocalPhase.Cancelled && !cancel.DpadShifted &&
                      cancel.Dpad == OpenXRLocalDirection.None && Neutral(cancel), "shift cancellation");
            }
            return;
        }
        if (mode == "pad") {
            Check(player.Reads == Math.Min(sample,4), "read more than once or after revocation");
            if (sample == 4) {
                var held = player.Events[1];
                Check(held.Confirm && held.ConfirmSource == OpenXRLocalConfirmSource.SouthButton,
                      "explicit button confirm");
                Check(held.Source == OpenXRLocalSource.Gamepad && held.DeviceId == 42 && held.GamepadSequence == 4 &&
                    held.Phase == OpenXRLocalPhase.Sample && held.West && held.South && !held.East &&
                    held.MoveY == -.4 && held.LookX == .3 && held.Trigger == .6, "mixed gamepad and VR controls");
                local.SelectOpenXR(player);
                Check(!player.Events[2].Confirm && player.Events[2].ConfirmSource == OpenXRLocalConfirmSource.SouthButton,
                      "confirm cancellation on source switch");
                Refuses(() => local.RecordFeedback(player, OpenXRLocalSource.Gamepad, 42));
            }
            Check(player.Events.Count == (sample < 3 ? 0 : sample == 3 ? 1 : 3), "gamepad event count");
            if (sample >= 4) CheckCancelled(player, OpenXRLocalSource.Gamepad);
            return;
        }
        if (mode == "switch" && sample == 4) {
            Check(player.Held, "expected held XR");
            local.SelectGamepad(player, 42);
            Refuses(() => local.RecordFeedback(player, OpenXRLocalSource.OpenXR, 0));
            CheckCancelled(player, OpenXRLocalSource.OpenXR);
            Check(local.Bound && player.Reads == 0, "eager device read");
            return;
        }
        if ((mode == "refuse-switch" || mode == "refuse-menu") && sample == 4) {
            player.RefuseCancel = true;
            if (mode == "refuse-menu") Refuses(() => injector.CaptureLocalInputForMenu());
            else Refuses(() => local.SelectGamepad(player, 42));
            CheckCancelled(player, OpenXRLocalSource.OpenXR);
            return;
        }
        Check(player.Events.Count == Math.Min(3, Math.Max(0, sample - 2)), "admission or stale delivery");
        if (sample == 3) {
            var e = player.Events[0];
            Check(local.Bound && e.Phase == OpenXRLocalPhase.Admitted && Neutral(e) &&
                  e.Frame == 4 && e.Generation == 1 && e.DisplayTime == 33333333, "neutral admission");
        }
        if (sample == 4) {
            var e = player.Events[1];
            Check(player.Held && e.Phase == OpenXRLocalPhase.Sample && e.Frame == 5 &&
                  e.Profile == 1 && e.Epoch == 0 && e.DisplayTime == 44444444 &&
                  Math.Abs(e.MoveX - (mode == "disable" ? .2 : .5)) < .0001 && e.MoveY == 0 && e.LookX == 0 &&
                  Math.Abs(e.LookY + (mode == "disable" ? .2 : .25)) < .0001 && e.West && e.East && !e.South &&
                  !e.Start && e.Trigger == .75, "accepted mapped controls");
            if (mode == "disable") {
                Check(!e.Confirm && e.ConfirmSource == OpenXRLocalConfirmSource.RightTrigger, "early trigger confirm");
                player.isActiveAndEnabled = false;
                injector.CheckOwner();
                player.isActiveAndEnabled = true;
                Check(!local.Bound && player.Events.Count == 3 && !player.Held, "pending owner loss");
            }
        }
        if (sample >= 5) {
            var e = player.Events[2];
            Check(!local.Bound && !player.Held && player.NormalReleases == 0 &&
                  e.Phase == OpenXRLocalPhase.Cancelled && Neutral(e) && e.Frame == 5 &&
                  e.Generation == 1 && e.Epoch == 0, "neutral cancellation and release");
        }
    }

    void CheckMenu(int sample)
    {
        if (mode == "menu-resume") {
            // Frame one was the release frame. Samples two and three alone
            // cannot admit a new owner before held input on frame four.
            Check(player.Events.Count == 0, "reused menu or held input");
            return;
        }
        if (sample < 4) {
            Check(player.Events.Count == (sample == 3 ? 1 : 0), "unexpected menu admission");
            return;
        }
        if (mode == "menu-switch" && sample == 4) {
            player.During = () => injector.CaptureLocalInputForMenu().Dispose();
            Refuses(() => local.SelectGamepad(player, 42));
            player.During = null;
        }
        bool suppressed = mode == "menu-pending" || mode == "menu-read";
        Check(!local.Bound && player.Events.Count == (suppressed ? 2 : 3) &&
              !player.Held && player.NormalReleases == 0, "menu forwarded a stale sample or release");
        var last = player.Events[player.Events.Count-1];
        Check(last.Phase == OpenXRLocalPhase.Cancelled && Neutral(last) &&
              last.Frame == (suppressed ? 4UL : 5UL) && last.Generation == 1, "menu identity");
        if (mode == "menu-read")
            Check(player.Reads == 4 && last.DeviceId == 42 && last.GamepadSequence == 3, "menu cache read escaped");
        if (mode == "menu-switch") return;
        if (sample == 4) {
            var nested = injector.CaptureLocalInputForMenu();
            menu.Dispose();
            menu.Dispose();
            Refuses(() => local.Bind(injector, player));
            Refuses(() => other.Bind(injector, peer));
            menu = nested;
        }
        if (sample == 5) {
            Refuses(() => other.Bind(injector, peer));
            menu.Dispose();
            Check(!local.Bound, "menu resumed automatically");
            other.Bind(injector, peer);
            other.Unbind();
        }
    }

    static void CheckCancelled(Player target, OpenXRLocalSource source)
    {
        var e = target.Events[target.Events.Count-1];
        Check(e.Phase == OpenXRLocalPhase.Cancelled && Neutral(e) && e.Source == source &&
              e.DeviceId == (source == OpenXRLocalSource.Gamepad ? 42 : 0) &&
              e.GamepadSequence == (source == OpenXRLocalSource.Gamepad ? 4UL : 0UL) &&
              target.NormalReleases == 0 && !target.Held, "wrong source cancellation");
    }

    internal void CheckFailedSwitch()
    {
        Refuses(() => local.Bind(injector, player));
        Refuses(Route.Close);
        Refuses(Route.Close);
        Check(!local.Bound && player.Reads == 0 && player.Events.Count == 3, "unconfirmed takeover");
        Console.WriteLine("PASS refused cancellation blocks takeover and cleanup confirmation " + mode);
    }

    internal void CheckClosed()
    {
        if (feedback != null)
            Check(feedback.Closed && feedback.Accepted == (mode == "menu-held" ? 0 : 1) &&
                  feedback.Left.Intensity == 0 && feedback.Right.Intensity == 0, "feedback outlived selection");
        local.Unbind();
        CheckFrame(8);
        Refuses(() => local.Bind(injector, player));
        Check(Route.Receipts.Length == 0, "simultaneous recording route");
        if (mode.StartsWith("menu-")) Console.WriteLine("PASS local ownership " + mode);
        CheckLifetime();
        if (mode == "pad") { CheckGamepad(); CheckFeedback(); CheckFeedbackHost(); CheckAddressedFeedback(); }
        Console.WriteLine("PASS local component admission, accepted native pair, peer isolation and neutral release");
    }

    // Separate managed-only entry. Never constructs a graphics or action host.
    static void Main()
    {
        CheckFeedback();
        CheckFeedbackHost();
        CheckAddressedFeedback();
    }

    static void CheckAddressedFeedback()
    {
        var slot = new OpenXRLocalDelivery();
        var receiver = new Player();
        var peer = new Player();
        const OpenXRLocalSource gamepad = OpenXRLocalSource.Gamepad;
        var pair = new ActionPair { Generation=1, Profile=1 };
        long time = 0;
        OpenXRLocalEvent old = new OpenXRLocalEvent();
        OpenXRLocalFeedback retired = null;
        // Reuse the first slot after an intervening handoff. Device IDs alone
        // cannot authorize a stale callback, even with an identical sequence.
        foreach (int id in new [] {42, 43, 42}) {
            var link = slot.Bind(receiver, () => true);
            link.DeviceId = id;
            Refuses(() => link.RecordAddressedFeedback(receiver, OpenXRLocalSource.OpenXR, id));
            Refuses(() => link.RecordAddressedFeedback(receiver, gamepad, 0));
            var recorder = link.RecordAddressedFeedback(receiver, gamepad, id, () => time);
            var host = recorder.OpenSoftwareHost(receiver, OpenXRLocalHands.Both);
            int commandId = id;
            float low = 2, high = -1;
            var expected = Rumble.Staged;
            receiver.During = () => {
                var e = receiver.Events[receiver.Events.Count-1];
                if (e.Phase == OpenXRLocalPhase.Cancelled) {
                    Check(host.Closed && host.Right.Stops == 1 && host.Left.Stops == 2, "late handoff stop");
                    return;
                }
                if (e.Phase == OpenXRLocalPhase.Admitted) return;
                Check(recorder.StageRumble(peer, e, gamepad, id, 1, 1) == Rumble.Refused &&
                      recorder.StageRumble(receiver, old, gamepad, id, 1, 1) == Rumble.Refused &&
                      recorder.StageRumble(receiver, e, OpenXRLocalSource.OpenXR, id, 1, 1) == Rumble.WrongSource &&
                      !recorder.TryRumble(receiver, e, 1, 1), "source, slot or offer bypass");
                if (retired != null)
                    Check(retired.StageRumble(receiver, e, gamepad, id, 1, 1) == Rumble.Refused, "retired recorder");
                Check(recorder.StageRumble(receiver, e, gamepad, commandId, low, high) == expected, "motor conversion");
                if (old.Frame == 0) old = e;
            };
            Action<int> submit = frame => {
                var cached = Pad(frame, false);
                cached.DeviceId = id;
                receiver.Cached = cached;
                pair.Number = (ulong)frame;
                slot.UseOpenXR(pair, 0, frame);
                slot.UseOpenXR(pair, 0, frame);
            };
            for (int frame=1; frame<=3; ++frame) submit(frame);
            Check(recorder.Accepted == 0 && !host.TryConsume(), "played during fresh admission");
            submit(4);
            Check(host.TryConsume() && host.Left.Intensity == 1 && host.Left.FrequencyHz == 80 &&
                  host.Right.Pulses == 0, "left clamp");
            time += 20;
            commandId = id == 42 ? 43 : 42;
            low = 0; high = 1;
            expected = Rumble.WrongSource;
            submit(5);
            Check(!host.TryConsume() && host.Left.Intensity == 1 && host.Right.Pulses == 0, "wrong slot stop or pulse");
            commandId = id;
            expected = Rumble.Unsupported;
            high = float.NaN;
            submit(6);
            Check(!host.TryConsume() && host.Left.Intensity == 1, "partly converted invalid channels");
            expected = Rumble.Staged;
            high = .375f;
            submit(7);
            Check(host.Left.Stops == 1 && host.TryConsume() && host.Right.Intensity == .375f &&
                  host.Right.FrequencyHz == 160, "right pattern");
            time += 99;
            Check(host.Right.Intensity == .375f, "early expiry");
            ++time;
            Check(host.Right.Intensity == 0 && host.Right.Stops == 0, "expiry or stale refresh");
            low = .625f; high = 3;
            submit(8);
            Check(host.TryConsume() && host.Left.Intensity == .625f && host.Right.Intensity == 1 &&
                  recorder.Accepted == 3 && !host.ActuatorAvailable, "final pair");
            link.Dispose();
            Check(host.Closed && host.Left.Stops == 2 && host.Right.Stops == 1 && !host.TryConsume(), "slot handoff");
            retired = recorder;
        }
        Console.WriteLine("PASS addressed feedback, slot reuse, independent channels and deadlines");
    }

    static void CheckFeedbackHost()
    {
        var slot = new OpenXRLocalDelivery();
        var receiver = new Player();
        var pair = new ActionPair { Generation=1, Number=1, DisplayTime=10, Profile=1 };
        var zero = new OwnedDualPadState();
        bool eligible = true;
        long time = 0;
        var link = slot.Bind(receiver, () => eligible);
        var feedback = link.RecordFeedback(receiver, () => time);
        Refuses(() => feedback.OpenSoftwareHost(new Player(), OpenXRLocalHands.Left));
        Refuses(() => feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.None));
        Refuses(() => feedback.OpenSoftwareHost(receiver, (OpenXRLocalHands)5));
        slot.Publish(pair, 0, zero);
        float low = .125f, high = .75f;
        OpenXRLocalFeedback.SoftwareHost host = null;
        receiver.During = () => {
            var input = receiver.Events[receiver.Events.Count-1];
            if (input.Phase == OpenXRLocalPhase.Cancelled) {
                Check(host.Closed && host.Left.Intensity == 0 && host.Right.Intensity == 0, "late host stop");
                return;
            }
            Check(feedback.TryRumble(receiver, input, low, high), "host offer");
            if (host != null) Check(!host.TryConsume(), "host consumed during delivery");
        };
        Action send = () => { ++pair.Number; pair.DisplayTime += 10; slot.Publish(pair, 0, zero); };
        send();
        host = feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.Right);
        Check(!host.ActuatorAvailable && !host.TryConsume(), "actuator claim or historical playback");
        Refuses(() => feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.Left));
        send();
        bool rejected = false;
        var worker = new System.Threading.Thread(() => {
            if (host.TryConsume()) return;
            try { host.Dispose(); } catch (InvalidOperationException) { rejected = true; }
        });
        worker.Start();
        worker.Join();
        time = 90;
        Check(rejected && host.TryConsume() && !host.TryConsume() &&
              host.LastUnassigned == OpenXRLocalHands.Left && host.Left.Pulses == 0 &&
              host.Right.Pulses == 1 && host.Right.Intensity == .75f && host.Right.FrequencyHz == 160,
              "wrong hand, duplicate or missing command");
        time = 100;
        Check(host.Right.Intensity == 0, "late consumption extended the deadline");
        send();
        time += 101;
        Check(host.TryConsume() && host.Right.Pulses == 1, "expired command replay");
        send();
        Check(host.TryConsume(), "fresh right");
        host.Dispose();
        var stale = host;
        Check(stale.Right.Stops == 1 && !stale.TryConsume() && !feedback.Closed, "detach");
        host = feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.Both);
        send();
        low = .5f;
        send();
        Check(host.TryConsume() && host.Left.Pulses == 1 && host.Left.Intensity == .5f &&
              host.Left.FrequencyHz == 80 && host.Right.Intensity == .75f &&
              host.LastUnassigned == OpenXRLocalHands.None, "latest pair");
        stale.Dispose();
        high = 0;
        send();
        Check(host.Right.Stops == 1 && host.Left.Stops == 0 && host.Left.Intensity == .5f,
              "explicit stop waited for host or disturbed peer hand");
        slot.Revoke();
        Check(host.Left.Stops == 1 && host.Right.Stops == 1 && !host.TryConsume(), "menu stop");
        Refuses(() => feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.Both));

        link = slot.Bind(receiver, () => eligible);
        feedback = link.RecordFeedback(receiver, () => time);
        host = feedback.OpenSoftwareHost(receiver, OpenXRLocalHands.Left);
        receiver.During = null;
        send();
        receiver.During = () => {
            var input = receiver.Events[receiver.Events.Count-1];
            if (input.Phase == OpenXRLocalPhase.Sample)
                Check(feedback.TryRumble(receiver, input, 1, 1), "replacement offer");
        };
        send();
        eligible = false;
        Check(!host.TryConsume() && host.Closed && host.Left.Pulses == 0, "owner lost before consumption");
        Console.WriteLine("PASS bounded cooperative host, assigned software hands, expiry and output loss");
    }

    static void CheckFeedback()
    {
        var slot = new OpenXRLocalDelivery();
        var receiver = new Player();
        var pair = new ActionPair { Generation=1, Number=3, DisplayTime=30, Profile=1 };
        var zero = new OwnedDualPadState();
        long time = 0;
        var link = slot.Bind(receiver, () => true);
        var output = link.RecordFeedback(receiver, () => time);
        slot.Publish(pair, 0, zero);
        float low = 1.5f, high = -1;
        OpenXRLocalEvent previous = new OpenXRLocalEvent();
        receiver.During = () => {
            var input = receiver.Events[receiver.Events.Count-1];
            if (input.Phase != OpenXRLocalPhase.Sample) {
                Check(output.Closed && output.Left.Intensity == 0 && output.Right.Intensity == 0,
                    "cancel before feedback stop");
                return;
            }
            var wrong = input;
            wrong.DeviceId++;
            Check(!output.TryRumble(receiver, wrong, 1, 1) && !output.TryRumble(receiver, previous, 1, 1) &&
                  !output.TryRumble(receiver, input, float.NaN, 1) &&
                  !output.TryRumble(receiver, input, 1, float.PositiveInfinity), "unowned or malformed feedback");
            bool accepted = true;
            var worker = new System.Threading.Thread(() => accepted = output.TryRumble(receiver, input, 1, 1));
            worker.Start();
            worker.Join();
            Check(!accepted && output.TryRumble(receiver, input, low, high), "feedback thread");
            previous = input;
        };
        Action send = () => { ++pair.Number; slot.Publish(pair, 0, zero); };
        send();
        Check(!output.ActuatorAvailable && !output.TryRumble(receiver, previous, 1, 1) &&
              output.Left.Intensity == 1 && output.Left.FrequencyHz == 80 && output.Right.Pulses == 0, "left clamp");
        time = 50;
        low = 0; high = .625f;
        send();
        Check(output.Left.Stops == 1 && output.Left.Intensity == 0 && output.Right.FrequencyHz == 160,
              "hand isolation");
        time = 149;
        Check(output.Right.Intensity == .625f, "short pulse");
        ++time;
        Check(output.Right.Intensity == 0 && output.Right.Stops == 0, "missing expiry");
        low = .25f;
        send();
        slot.Revoke(); // Same path as a menu capture outside the callback.
        link.Dispose();
        Check(output.Accepted == 3 && output.Left.Stops == 2 && output.Right.Stops == 1, "duplicate or missing stop");
        var old = output;
        receiver.During = null;
        link = slot.Bind(receiver, () => true);
        output = link.RecordFeedback(receiver, () => time);
        slot.Publish(pair, 0, zero);
        receiver.During = () => {
            var input = receiver.Events[receiver.Events.Count-1];
            if (input.Phase == OpenXRLocalPhase.Sample)
                Check(!old.TryRumble(receiver, input, 1, 1) && !output.TryRumble(receiver, previous, 1, 1) &&
                      output.TryRumble(receiver, input, 1, 1), "stale binding");
        };
        receiver.RefuseSample = true;
        Refuses(send);
        Check(output.Closed && output.Accepted == 0 && output.Left.Pulses == 0 && output.Right.Pulses == 0,
              "feedback committed after refusal");
        Console.WriteLine("PASS selected software hands, clamp, expiry, refusal and cancellation");
    }

    static void CheckGamepad()
    {
        foreach (var fault in new [] { "device", "frame", "sequence", "axis", "trigger", "disabled", "unbind", "normal" }) {
            var slot = new OpenXRLocalDelivery();
            var receiver = new Player();
            var link = slot.Bind(receiver, () => true);
            link.DeviceId = 42;
            link.LastUnityFrame = 0;
            var pair = new ActionPair { Generation=2, Profile=2 };
            for (int i=0; i<=7; ++i) {
                pair.Number = (ulong)i+1;
                pair.DisplayTime = i+100;
                // One neutral, held interruption, then three fresh neutral pairs.
                var next = Pad(i, i == 2 || i == 6);
                if (i == 7) {
                    switch (fault) {
                    case "device": next.DeviceId++; break;
                    case "frame": --next.UnityFrame; break;
                    case "sequence": --next.Sequence; break;
                    case "axis": next.State.LookY = Double.NaN; break;
                    case "trigger": next.State.RightTrigger = 1.1; break;
                    case "disabled": next.State.Pad.Enabled = false; break;
                    case "unbind": receiver.DuringRead = link.Dispose; break;
                    }
                }
                receiver.Cached = next;
                Check(!slot.UseOpenXR(pair, 1, i) && !slot.UseOpenXR(pair, 1, i), "unexpected fallback");
                Check(receiver.Reads == i && receiver.Events.Count == Math.Max(0,i-4), "duplicate or premature delivery");
            }
            var admission = receiver.Events[0];
            var last = receiver.Events[2];
            Check(admission.Phase == OpenXRLocalPhase.Admitted && admission.GamepadSequence == 5 &&
                Neutral(admission) && receiver.Events[1].West && Neutral(last), "gamepad neutral gate");
            if (fault == "normal")
                Check(link.Bound && last.Phase == OpenXRLocalPhase.Sample && receiver.NormalReleases == 1,
                      "legitimate release missing");
            else
                Check(!link.Bound && last.Phase == OpenXRLocalPhase.Cancelled && last.DeviceId == 42 &&
                      last.GamepadSequence == 6 && last.Frame == 7 && receiver.NormalReleases == 0,
                      "failed gamepad loss " + fault);
            slot.Close();
        }
        Console.WriteLine("PASS deliberate local gamepad selection, fresh samples, duplicate suppression and cancellation");
    }

    static void CheckLifetime()
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var next = new Player();
        var pair = new ActionPair { Generation=1, Number=3, DisplayTime=30, Profile=1 };
        var zero = new OwnedDualPadState();
        var held = new OwnedDualPadState { Pad = new OwnedPadState { ButtonDown=true } };
        var first = slot.Bind(player, () => true);
        Refuses(() => slot.Publish(pair, 0, held));
        slot.Publish(pair, 0, zero);
        ++pair.Number; pair.DisplayTime += 10;
        slot.Publish(pair, 0, held);
        ++pair.Number; pair.DisplayTime += 10;
        slot.Publish(pair, 0, zero);
        Check(player.NormalReleases == 1, "ordinary release");
        first.Dispose();
        bool enabled = true;
        var second = slot.Bind(next, () => enabled);
        first.Dispose();
        Check(second.Bound, "stale disposal revoked successor");
        slot.Publish(pair, 0, zero);
        enabled = false;
        Check(!slot.Ready && !second.Bound && next.Events.Count == 2, "disabled target retained");
        var third = slot.Bind(next, () => true);
        slot.Publish(pair, 0, zero);
        next.During = () => third.Dispose();
        slot.Publish(pair, 0, held);
        Check(!third.Bound && !next.Held && next.NormalReleases == 0, "reentrant release");
        next.During = null;
        next.RefuseSample = true;
        var fourth = slot.Bind(next, () => true);
        slot.Publish(pair, 0, zero);
        Refuses(() => slot.Publish(pair, 0, held));
        Check(!fourth.Bound && !next.Held, "refusal cleanup");
        next.RefuseCancel = true;
        slot.Bind(next, () => true);
        slot.Publish(pair, 0, zero);
        Refuses(slot.Close);
        Refuses(slot.Close);
        Refuses(() => slot.Bind(player, () => true));
    }
}
