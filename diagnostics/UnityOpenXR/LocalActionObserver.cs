using System;
using System.Globalization;
using UnityEngine;
using Ugevr;

// Built outside Assembly-CSharp against the exact packaged public API.
public sealed class LocalActionObserver : MonoBehaviour, IOpenXRLocalPlayer
{
    OpenXRLocalInput link;
    LocalActionObserver peer;
    int pairs, eyes, events, ordinaryReleases, tick, lastTick = -1;
    bool held, eyeHeld, invalid;
    Camera rendering;
    RenderTexture target, first, second;

    static LocalActionObserver Create(string name)
    {
        var obj = new GameObject(name);
        var player = obj.AddComponent<LocalActionObserver>();
        player.link = obj.AddComponent<OpenXRLocalInput>();
        return player;
    }

    public static Action<ulong, ulong, ulong, ulong, RenderTexture, RenderTexture> Attach(Behaviour source)
    {
        var injector = (Injector)source;
        var player = Create("Selected local player");
        player.peer = Create("Unselected peer");
        ExpectRefusal(player.link, injector, player.peer);
        player.link.Bind(injector, player);
        ExpectRefusal(player.peer.link, injector, player.peer);
        player.RequireIsolation(true);
        Camera.onPreRender += player.BeforeEye;
        Camera.onPostRender += player.AfterEye;
        Debug.Log("LOCAL_ACTION bound=selected crossObject=refused competitor=refused");
        return player.Observe;
    }

    static void ExpectRefusal(OpenXRLocalInput input, Injector source, LocalActionObserver receiver)
    {
        try { input.Bind(source, receiver); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Unexpected peer binding");
    }

    void RequireIsolation(bool bound)
    {
        if (invalid || !Application.isFocused || !isActiveAndEnabled || !peer.isActiveAndEnabled ||
            link.Bound != bound || peer.link.Bound || peer.events != 0 || ordinaryReleases != 0)
            throw new InvalidOperationException("Lost local ownership or peer isolation");
    }

    void BeforeEye(Camera camera)
    {
        if (camera.name != "UGEVR OpenXR eye") return;
        if (eyes == 0) { tick = Time.frameCount; eyeHeld = held; }
        invalid |= rendering != null || camera.enabled || camera.targetTexture == null ||
            eyes >= 2 || tick != Time.frameCount || eyeHeld != held;
        rendering = camera;
        target = camera.targetTexture;
    }

    void AfterEye(Camera camera)
    {
        if (camera.name != "UGEVR OpenXR eye") return;
        invalid |= rendering != camera || target == null || target != camera.targetTexture ||
            tick != Time.frameCount || eyeHeld != held || (eyes == 1 && first == target);
        if (eyes == 0) first = target;
        else second = target;
        ++eyes;
        rendering = null;
        target = null;
    }

    public bool AcceptOpenXR(OpenXRLocalEvent e)
    {
        ++events;
        bool admitted = events == 1 && e.Phase == OpenXRLocalPhase.Admitted;
        bool sample = events == 2 && e.Phase == OpenXRLocalPhase.Sample;
        bool cancelled = events == 3 && e.Phase == OpenXRLocalPhase.Cancelled;
        if (held && !e.West && e.Phase == OpenXRLocalPhase.Sample) ++ordinaryReleases;
        if (peer == null || rendering != null || eyes != 2 || tick != Time.frameCount ||
            pairs != events + 1 || !(admitted || sample || cancelled) ||
            e.Generation != 1 || e.Profile != 1 || e.Epoch != 0 ||
            e.Frame != (admitted ? 4UL : 5UL) || e.DisplayTime != (admitted ? 33333333L : 44444444L) ||
            held != cancelled || link.Bound == cancelled || e.West != sample || e.East != sample ||
            e.South || e.Start || e.Trigger != (sample ? .75 : 0) || e.MoveY != 0 || e.LookX != 0 ||
            (sample ? !(Math.Abs(e.MoveX - .5) < .000001 && Math.Abs(e.LookY + .25) < .000001)
                    : e.MoveX != 0 || e.LookY != 0))
        {
            invalid = true;
            return false;
        }
        held = e.West;
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "LOCAL_ACTION event={0} frame={1} time={2} move={3:F2} look={4:F2} trigger={5:F2} west={6} east={7}",
            e.Phase, e.Frame, e.DisplayTime, e.MoveX, e.LookY, e.Trigger, e.West ? 1 : 0, e.East ? 1 : 0));
        return true;
    }

    void OnDestroy()
    {
        Camera.onPreRender -= BeforeEye;
        Camera.onPostRender -= AfterEye;
    }

    // The probe supplies LastScheduled after injector LateUpdate, then zero after drain.
    void Observe(ulong pair, ulong generation, ulong frame, ulong time, RenderTexture left, RenderTexture right)
    {
        if (pair == 0)
        {
            RequireIsolation(false);
            if (pairs != 8 || eyes != 0 || rendering != null || held || events != 3)
                throw new InvalidOperationException("Incomplete local player drain");
            Debug.Log("LOCAL_ACTION drained events=" + events + " peer=" + peer.events + " releases=" + ordinaryReleases);
            Destroy(peer.gameObject);
            Destroy(gameObject);
            return;
        }
        RequireIsolation(pair <= 4);
        if (left == null || right == null || first != left || second != right)
            throw new InvalidOperationException("Unexpected local action eye order");
        if (pair != (ulong)pairs + 1 || pair > 8 || generation != (pair <= 4 ? 1UL : 2UL) ||
            frame != pair + 1 || time != pair * 11111111UL || eyes != 2 || rendering != null ||
            tick != Time.frameCount || tick <= lastTick || eyeHeld != (pair == 5) || held != (pair == 4) ||
            events != Math.Max(0, Math.Min((int)pair - 2, 3)))
            throw new InvalidOperationException("Local player stereo mismatch at pair " + pair);
        Debug.Log("LOCAL_ACTION pair=" + pair + " generation=" + generation + " frame=" + frame +
            " time=" + time + " eyes=" + eyes + " before=" + (eyeHeld ? 1 : 0) +
            " after=" + (held ? 1 : 0) + " events=" + events + " peer=" + peer.events);
        ++pairs;
        lastTick = tick;
        eyes = 0;
        first = second = null;
    }
}
