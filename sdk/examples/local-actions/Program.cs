using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UGEVR.Actions;
using UnityEngine;

sealed class Player : MonoBehaviour, IOpenXRLocalPlayer, IOpenXRLocalGamepad
{
    internal Func<OpenXRLocalEvent, bool> Accept = e => true;
    internal int Offers, Cancellations;

    public bool AcceptOpenXR(OpenXRLocalEvent input)
    {
        if (input.Phase == OpenXRLocalPhase.Cancelled) Cancellations++;
        else Offers++;
        return Accept(input);
    }

    public bool TryGetLocalGamepad(out LocalGamepadSample sample)
    {
        throw new Exception("The observer must never read a gamepad");
    }
}

static class Program
{
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus BeginLocal(ref ActionDescriptor descriptor);
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus PublishLocal(ref ActionSnapshot value);
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus EndLocal();

    static readonly Injector injector = new Injector();
    static readonly OpenXRLocalInput input = new OpenXRLocalInput();
    static readonly Player player = new Player { gameObject = input.gameObject };
    static readonly List<ActionSnapshot> events = new List<ActionSnapshot>();
    static LocalActionBridge bridge;
    static ActionBorrow retained;
    static ulong serial;
    static int starts;
    static bool refuseStop;

    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Local action bridge check failed");
    }

    static void Refused(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected refusal");
    }

    static ActionStatus Begin(ref ActionDescriptor descriptor)
    {
        starts++;
        return BeginLocal(ref descriptor);
    }

    static ActionStatus StopHost() { return refuseStop ? ActionStatus.Busy : EndLocal(); }

    static ActionStatus Start(Player recipient, out LocalActionBridge subscription, Action<ActionBorrow> handler)
    {
        var origin = new ActionOrigin {
            Binding = ++serial, Source = ActionSource.OpenXR, Profile = ActionProfile.Index
        };
        return LocalActionBridge.Start(input, recipient, origin, Begin, StopHost, PublishLocal, handler, out subscription);
    }

    static void Record(ActionBorrow borrow)
    {
        ActionSnapshot value;
        Check(borrow.TryRead(out value) == ActionStatus.Ok && bridge.Stop() == ActionStatus.Busy);
        events.Add(value);
        retained = borrow;
    }

    static void Bind(Action<ActionBorrow> handler = null)
    {
        events.Clear();
        player.Accept = e => true;
        input.Bind(injector, player);
        Check(Start(player, out bridge, handler ?? Record) == ActionStatus.Ok);
    }

    static void Offer(int frame, uint profile = 2)
    {
        var pad = new OwnedDualPadState();
        if (frame != 1) {
            pad.Pad.ButtonDown = pad.EastDown = pad.SouthDown = pad.StartDown = true;
            pad.Pad.X = -1; pad.Pad.Y = .5; pad.LookX = 1; pad.LookY = -.25; pad.RightTrigger = .75;
        }
        injector.Delivery.Publish(new ActionPair {
            Generation = 9, Number = (ulong)frame, DisplayTime = 10000000000L + frame, Profile = profile
        }, 6, pad);
    }

    static void Cancelled(int count, ulong frame)
    {
        Check(bridge.Closed && events.Count == count);
        var last = events[count - 1];
        Check(last.Event == ActionEvent.Cancelled && last.Frame == frame && last.Generation == 9 &&
              last.DisplayTime == 10000000000L + (long)frame && last.Epoch == 6 &&
              last.Origin.Binding == events[0].Origin.Binding && last.Origin.Profile == ActionProfile.Index &&
              last.Buttons == 0 && last.MoveX == 0 && last.MoveY == 0 &&
              last.LookX == 0 && last.LookY == 0 && last.Trigger == 0);
    }

    static void Main()
    {
        LocalActionBridge other;
        input.Bind(injector, player);
        Offer(1);
        Refused(() => Start(player, out other, Record));
        input.Unbind();
        Check(starts == 0 && events.Count == 0);

        Bind();
        Refused(() => Start(player, out other, Record));
        Refused(() => Start(new Player(), out other, Record));
        var worker = new Thread(() => {
            Refused(() => Start(player, out other, Record));
            Check(bridge.Stop() == ActionStatus.WrongThread);
        });
        worker.Start(); worker.Join();
        Check(starts == 1);
        Offer(1); Offer(2);
        Check(events.Count == 2 && events[0].Event == ActionEvent.Admitted && events[0].Buttons == 0);
        var sample = events[1];
        Check(sample.Event == ActionEvent.Sample && sample.Origin.Source == ActionSource.OpenXR &&
              sample.Origin.Binding == 2 && sample.Frame == 2 && sample.Trigger == .75 &&
              sample.MoveX == -1 && sample.MoveY == .5 && sample.LookX == 1 && sample.LookY == -.25 &&
              sample.Buttons == (ActionButtons.West | ActionButtons.East | ActionButtons.South | ActionButtons.Start));
        Check(retained.TryRead(out sample) == ActionStatus.Expired && sample.Buttons == 0);
        player.Accept = e => e.Phase != OpenXRLocalPhase.Sample;
        Refused(() => Offer(3));
        input.Unbind();
        Cancelled(3, 2);

        Bind();
        player.Accept = e => e.Phase != OpenXRLocalPhase.Admitted;
        Refused(() => Offer(1));
        Check(bridge.Closed && events.Count == 0);

        Bind();
        Offer(1);
        player.Accept = e => { if (e.Phase == OpenXRLocalPhase.Sample) input.Unbind(); return true; };
        Offer(2);
        Cancelled(2, 1);

        Bind();
        Offer(1);
        Application.isFocused = false;
        Offer(2);
        Application.isFocused = true;
        Cancelled(2, 1);

        Bind();
        Offer(1); Offer(2);
        input.SelectGamepad(player, 12);
        Cancelled(3, 2);
        Refused(() => Start(player, out other, Record));
        input.SelectOpenXR(player);
        Offer(1);
        Check(events.Count == 3 && input.Bound);
        input.Unbind();

        Bind();
        Offer(1); Offer(2, 1);
        Cancelled(2, 1);
        Check(bridge.Status == ActionStatus.Unsupported && input.Bound);
        input.Unbind();

        Bind();
        Offer(1);
        player.Accept = e => {
            if (e.Phase == OpenXRLocalPhase.Sample) throw new InvalidOperationException("recipient failure");
            return true;
        };
        Refused(() => Offer(2));
        Cancelled(2, 1);

        Bind();
        Offer(1);
        player.Accept = e => {
            if (e.Phase == OpenXRLocalPhase.Sample) player.isActiveAndEnabled = false;
            return true;
        };
        Offer(2);
        player.isActiveAndEnabled = true;
        Cancelled(2, 1);

        Bind();
        Offer(1); Offer(2); Offer(2);
        Cancelled(3, 2);
        Check(bridge.Status == ActionStatus.Expired && input.Bound);
        input.Unbind();

        Bind(b => { throw new Exception("controlled observer failure"); });
        Offer(1);
        Check(bridge.Status == ActionStatus.CallbackFailed && bridge.Closed && input.Bound);
        int offers = player.Offers;
        Offer(2);
        Check(player.Offers == offers + 1);
        input.Unbind();

        Bind();
        Offer(1);
        refuseStop = true;
        Check(bridge.Stop() == ActionStatus.Busy && input.Bound);
        refuseStop = false;
        Check(bridge.Stop() == ActionStatus.Ok);
        input.Unbind();
        Cancelled(2, 1);

        Bind(b => {
            Record(b);
            if (events.Count == 2) input.Unbind();
        });
        Offer(1);
        int before = player.Cancellations;
        Check(bridge.Stop() == ActionStatus.Ok && player.Cancellations == before + 1);
        Cancelled(2, 1);

        Bind();
        input.Unbind();
        Check(bridge.Closed && events.Count == 0);

        int closes = 0;
        input.Bind(injector, player);
        input.ObserveAccepted(player, e => { throw new Exception("observer failure"); },
            () => { closes++; throw new Exception("observer cleanup failure"); });
        Offer(1); Offer(2);
        Check(input.Bound && closes == 1);
        input.Unbind();
        Check(closes == 1);
        Console.WriteLine("Local OpenXR action integration passed on " + Environment.Version);
    }
}
