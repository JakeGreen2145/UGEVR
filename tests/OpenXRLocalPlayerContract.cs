// CPU-only Unity lifecycle stand-ins. The real action route, injector partial,
// binding component, paired mapper, native mailbox and scripted loader are linked.
using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;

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
        protected static void Destroy(GameObject obj) {}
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
    readonly OpenXRBuiltInOwner openXR;
    bool OwnsOpenXR() { return !stopXR; }
    static class Config
    {
        internal static bool Local;
        internal static string Profile = "none";
        internal class Entry<T> { internal T Value; }
        internal static Entry<T> Bind<T>(string group, string key, T value, string description)
        {
            if (key == "GameplayInputProfile") value = (T)(object)Profile;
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
    internal void Pass(OpenXRD3D11Scheduler.Pass pass, OpenXRD3D11Handoff.Frame frame)
    {
        openXR.LastScheduled = frame;
        DeliverPairedActions(pass);
    }
    internal bool LocalSelected { get { return localActions; } }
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
        if (mode == "pad" || mode == "return" || mode == "menu-read") {
            local.SelectGamepad(player, 42);
            Refuses(() => local.SelectGamepad(player, 42));
        }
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
                player.During = null;
                menu = injector.CaptureLocalInputForMenu();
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
        if (mode == "menu-pending" && Time.frameCount == 4)
            menu = injector.CaptureLocalInputForMenu();
        injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, frame);
        injector.Pass(OpenXRD3D11Scheduler.Pass.Pending, frame);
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
        if (mode == "pad") {
            Check(player.Reads == Math.Min(sample,4), "read more than once or after revocation");
            if (sample == 4) {
                var held = player.Events[1];
                Check(held.Source == OpenXRLocalSource.Gamepad && held.DeviceId == 42 && held.GamepadSequence == 4 &&
                    held.Phase == OpenXRLocalPhase.Sample && held.West && held.South && !held.East &&
                    held.MoveY == -.4 && held.LookX == .3 && held.Trigger == .6, "mixed gamepad and VR controls");
                local.SelectOpenXR(player);
            }
            Check(player.Events.Count == (sample < 3 ? 0 : sample == 3 ? 1 : 3), "gamepad event count");
            if (sample >= 4) CheckCancelled(player, OpenXRLocalSource.Gamepad);
            return;
        }
        if (mode == "switch" && sample == 4) {
            Check(player.Held, "expected held XR");
            local.SelectGamepad(player, 42);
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
                  Math.Abs(e.MoveX - .5) < .0001 && e.MoveY == 0 && e.LookX == 0 &&
                  Math.Abs(e.LookY + .25) < .0001 && e.West && e.East && !e.South &&
                  !e.Start && e.Trigger == .75, "accepted mapped controls");
            if (mode == "disable") {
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
        local.Unbind();
        CheckFrame(8);
        Refuses(() => local.Bind(injector, player));
        Check(Route.Receipts.Length == 0, "simultaneous recording route");
        if (mode.StartsWith("menu-")) Console.WriteLine("PASS local ownership " + mode);
        CheckLifetime();
        if (mode == "pad") CheckGamepad();
        Console.WriteLine("PASS local component admission, accepted native pair, peer isolation and neutral release");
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
