using System;
using System.Globalization;
using Ugevr;
using UnityEngine;

// Observe the actual component callback. The independent #588 oracle uses
// scenario ordinals, so retain the unadjusted host identity separately.
public sealed class WestConfirmObserver : MonoBehaviour, IOpenXRLocalPlayer, IDisposable
{
    Injector source;
    WestConfirmObserver peer;
    OpenXRLocalInput link;
    uint profile;
    int pairs, events, eyes, tick, lastTick = -1;
    bool invalid, closed;
    Camera rendering;
    RenderTexture active, first, second;

    public static Action<ulong,ulong,ulong,ulong,RenderTexture,RenderTexture> Attach(Behaviour injector, uint profile)
    {
        var player = new GameObject("Jitter recipient").AddComponent<WestConfirmObserver>();
        try
        {
            return player.StartObservation(injector, profile);
        }
        catch { player.Dispose(); throw; }
    }

    Action<ulong,ulong,ulong,ulong,RenderTexture,RenderTexture> StartObservation(Behaviour injector, uint selected)
    {
        var player = this;
        player.source = (Injector)injector;
        player.profile = selected;
        player.peer = new GameObject("Unselected peer").AddComponent<WestConfirmObserver>();
        player.link = player.gameObject.AddComponent<OpenXRLocalInput>();
        player.Bind();
        Camera.onPreRender += player.Before;
        Camera.onPostRender += player.After;
        return player.Observe;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Camera.onPreRender -= Before;
        Camera.onPostRender -= After;
        try { if (link != null) link.Unbind(); }
        finally
        {
            if (peer != null) Destroy(peer.gameObject);
            Destroy(gameObject);
        }
    }

    void Bind()
    {
        link.Bind(source, this);
        link.MapButtons(this, new OpenXRLocalButtonMap(OpenXRLocalButtonSource.RightPrimary, OpenXRLocalGameButton.West));
        link.MapConfirm(this, OpenXRLocalConfirmSource.RightTrigger);
    }

    void Before(Camera camera)
    {
        if (camera.name != "UGEVR OpenXR eye") return;
        if (eyes == 0) tick = Time.frameCount;
        invalid |= rendering != null || eyes > 1 || tick != Time.frameCount ||
            camera.enabled || camera.targetTexture == null;
        rendering = camera;
        active = camera.targetTexture;
    }

    void After(Camera camera)
    {
        if (camera.name != "UGEVR OpenXR eye") return;
        invalid |= rendering != camera || tick != Time.frameCount || active != camera.targetTexture;
        if (eyes++ == 0) first = active;
        else second = active;
        active = null;
        rendering = null;
    }

    public bool AcceptOpenXR(OpenXRLocalEvent input)
    {
        if (closed) return false;
        ++events;
        bool cancel = input.Phase == OpenXRLocalPhase.Cancelled;
        int pair = cancel ? pairs : pairs + 1;
        bool closing = cancel && pair == 22;
        if (peer == null || invalid || link.Bound == cancel || rendering != null ||
            (closing ? eyes != 0 : eyes != 2 || tick != Time.frameCount) ||
            input.Source != OpenXRLocalSource.OpenXR || input.DeviceId != 0 || input.Profile != profile ||
            input.Generation != (pair <= 15 ? 1UL : 2UL) || input.Frame != (ulong)pair + 1 ||
            input.Epoch != (pair <= 15 ? 0UL : 1UL) ||
            input.DisplayTime != pair * 11111111L || input.South || input.East || input.Start ||
            input.MoveX != 0 || input.MoveY != 0 || input.LookX != 0 || input.LookY != 0)
        {
            invalid = true;
            return false;
        }
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "JITTER_HOST event={0} pair={1} frame={2} time={3} epoch={4}", events, pair,
            input.Frame, input.DisplayTime, input.Epoch));
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "WEST_CONFIRM profile={0} generation={1} frame={2} phase={3} source={4} device={5} west={6} confirm={7} trigger={8:F3}",
            input.Profile, input.Generation, pair <= 15 ? pair : pair-1, input.Phase, input.Source,
            input.DeviceId, input.West ? 1 : 0, input.Confirm ? 1 : 0, input.Trigger));
        return true;
    }

    void Observe(ulong pair, ulong generation, ulong frame, ulong time, RenderTexture left, RenderTexture right)
    {
        if (closed || invalid || !Application.isFocused || peer.events != 0 || rendering != null)
            throw new InvalidOperationException("Jitter ownership or eye failure");
        if (pair == 0)
        {
            if (pairs != 22 || events != 17 || eyes != 0 || link.Bound)
                throw new InvalidOperationException("Incomplete jitter drain");
            Debug.Log("JITTER_HOST drained pairs=22 events=17 peer=0");
            Dispose();
            return;
        }
        int expected = pairs < 3 ? 0 : pairs < 15 ? pairs-2 : pairs < 19 ? 13 : pairs-5;
        if (pair != (ulong)pairs+1 || frame != pair+1 || time != pair*11111111UL ||
            generation != (pair <= 15 ? 1UL : 2UL) || events != expected || link.Bound != (pair != 16) ||
            eyes != 2 || first == second || first != left || second != right || tick != Time.frameCount ||
            tick <= lastTick)
            throw new InvalidOperationException("Unexpected jitter delivery at pair " + pair);
        if (pair == 16) Bind(); // Explicitly select again after the cancellation-only pair.
        Debug.Log("JITTER_HOST pair=" + pair + " generation=" + generation + " eyes=2 events=" + events);
        ++pairs;
        lastTick = tick;
        eyes = 0;
        first = second = null;
    }
}
