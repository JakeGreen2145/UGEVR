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
    sealed class Player : MonoBehaviour, IOpenXRLocalPlayer
    {
        internal readonly List<OpenXRLocalEvent> Events = new List<OpenXRLocalEvent>();
        internal Action During;
        internal bool RefuseSample, RefuseCancel;
        internal bool Held;
        internal int NormalReleases;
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
    readonly bool disable;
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

    internal LocalPlayerContract(Host host, bool disable)
    {
        this.disable = disable;
        injector = new Injector(host);
        local.gameObject = player.gameObject;
        other.gameObject = peer.gameObject;
        Refuses(() => local.Bind(injector, player));
        var recording = new Injector(host);
        recording.Select(false, "none");
        Check(!recording.LocalSelected, "local input must be opt-in");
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
    }

    internal void Submit(OpenXRD3D11Handoff.Frame frame)
    {
        injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, frame);
        injector.Pass(OpenXRD3D11Scheduler.Pass.Pending, frame);
    }

    internal void CheckFrame(int sample)
    {
        Check(peer.Events.Count == 0 && !other.Bound, "peer received local input");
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
            if (disable) {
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

    internal void CheckClosed()
    {
        local.Unbind();
        CheckFrame(8);
        Refuses(() => local.Bind(injector, player));
        Check(Route.Receipts.Length == 0, "simultaneous recording route");
        CheckLifetime();
        Console.WriteLine("PASS local component admission, accepted native pair, peer isolation and neutral release");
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
