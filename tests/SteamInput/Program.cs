using System;
using System.Collections.Generic;
using System.Threading;
using UGEVR.SteamInput;

static class Program
{
    static readonly SteamInputDigitalAction Selected = new SteamInputDigitalAction(771, 101, 301, 501, "local_interact");

    // Game-side recipient. Only a normal release can execute a release action.
    sealed class Player
    {
        public readonly List<SteamInputDigitalEvent> Events = new List<SteamInputDigitalEvent>();
        public bool Held;
        public int ReleaseActions;

        public void Accept(SteamInputDigitalReceipt sample)
        {
            Check(sample.Action.AppId == 771 && sample.Action.Controller == 101 && sample.Action.ActionSet == 301 &&
                sample.Action.Action == 501 && sample.Action.ActionName == "local_interact",
                "recipient saw a different Steam Input action");
            Events.Add(sample.Event);
            switch (sample.Event)
            {
                case SteamInputDigitalEvent.Admitted:
                    Check(!Held, "admitted while held");
                    break;
                case SteamInputDigitalEvent.Pressed:
                    Check(!Held, "duplicate press reached the recipient");
                    Held = true;
                    break;
                case SteamInputDigitalEvent.Released:
                    Check(Held, "duplicate release reached the recipient");
                    Held = false;
                    ++ReleaseActions;
                    break;
                case SteamInputDigitalEvent.Cancelled:
                    Held = false;
                    break;
                default: throw new Exception("missing receipt");
            }
        }
    }

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static SteamInputDigitalFrame Source(ulong generation, ulong frame, bool pressed = false)
    {
        return new SteamInputDigitalFrame {
            Action = Selected, Generation = generation, Number = frame, OwnsRecipient = true,
            Focused = true, Connected = true, Active = true, Pressed = pressed
        };
    }

    static SteamInputDigitalReceipt Submit(SteamInputDigitalRoute route, Player player, SteamInputDigitalFrame input)
    {
        SteamInputDigitalReceipt receipt;
        if (route.TrySubmit(player, input, out receipt)) player.Accept(receipt);
        else Check(receipt.Event == SteamInputDigitalEvent.None && receipt.Generation == 0, "nonempty dropped frame");
        return receipt;
    }

    static void Admit(SteamInputDigitalRoute route, Player player, ulong generation, ulong first = 1)
    {
        Submit(route, player, Source(generation, first));
        Submit(route, player, Source(generation, first + 1));
        var admission = Submit(route, player, Source(generation, first + 2));
        Check(admission.Event == SteamInputDigitalEvent.Admitted && admission.Frame == first + 2, "wrong admission");
    }

    static void EdgeAndDisconnect()
    {
        var player = new Player();
        var peer = new Player();
        var route = new SteamInputDigitalRoute(player);
        Check(!route.TryBind(peer, Selected, 1) && !route.TryBind(player, default(SteamInputDigitalAction), 1) &&
            !route.TryBind(player, Selected, 0) && route.TryBind(player, Selected, 1), "incorrect binding admission");
        Check(!route.TryBind(player, Selected, 2), "bound a duplicate route");
        Check(!route.TrySubmit(peer, Source(1, 1), out _) && !route.TryRevoke(peer, out _) && route.IsBound,
            "peer accessed selected recipient");

        Submit(route, player, Source(1, 1));
        Submit(route, player, Source(1, 1)); // Same frame cannot count twice.
        Submit(route, player, Source(1, 2, true));
        Submit(route, player, Source(1, 2, true));
        Check(player.Events.Count == 0 && route.IsBound, "held input admitted or an identical duplicate revoked");
        Admit(route, player, 1, 3);
        Submit(route, player, Source(1, 6, true));
        Submit(route, player, Source(1, 6, true));
        Submit(route, player, Source(1, 7, true));
        Submit(route, player, Source(1, 8));
        Submit(route, player, Source(1, 9));
        Submit(route, player, Source(1, 10, true));
        Submit(route, player, Source(1, 11, true));
        var lost = Source(1, 11);
        lost.Connected = false;
        var cancelled = Submit(route, player, lost);
        Check(cancelled.Event == SteamInputDigitalEvent.Cancelled && cancelled.Loss == SteamInputDigitalLoss.Disconnected &&
            cancelled.Frame == 11 && cancelled.Generation == 1 && !route.IsBound && !player.Held, "disconnect did not cancel");
        Submit(route, player, Source(1, 12));
        Check(!route.TryRevoke(player, out _) && !route.TryBind(player, Selected, 1) && route.TryBind(player, Selected, 2),
            "closed generation reopened or cancelled twice");

        Submit(route, player, Source(1, 13, true)); // Delayed old-generation frame.
        Submit(route, player, Source(2, 1, true));
        Submit(route, player, Source(2, 2, true));
        Admit(route, player, 2, 3);
        Submit(route, player, Source(2, 6, true));
        Submit(route, player, Source(2, 7));
        Check(string.Join(",", player.Events) == "Admitted,Pressed,Released,Pressed,Cancelled,Admitted,Pressed,Released" &&
            player.ReleaseActions == 2 && peer.Events.Count == 0, "held, stale or cancelled data generated a game action");
        Console.WriteLine("PASS exact Steam Input edge, duplicate frame, disconnect and fresh reconnect trace");
    }

    static void LossControls()
    {
        var cases = new (SteamInputDigitalLoss, Func<SteamInputDigitalFrame, SteamInputDigitalFrame>)[] {
            (SteamInputDigitalLoss.FocusLost, f => { f.Focused = false; return f; }),
            (SteamInputDigitalLoss.CompetingRoute, f => { f.OwnsRecipient = false; return f; }),
            (SteamInputDigitalLoss.Inactive, f => { f.Active = false; return f; }),
            (SteamInputDigitalLoss.InvalidFrame, f => { f.Number = 3; return f; }),
            (SteamInputDigitalLoss.InvalidFrame, f => { f.Number = 4; return f; }),
            (SteamInputDigitalLoss.IdentityChanged, f => { f.Generation = 2; return f; }),
            (SteamInputDigitalLoss.IdentityChanged, ReplacedAction(new SteamInputDigitalAction(772, 101, 301, 501, "local_interact"))),
            (SteamInputDigitalLoss.IdentityChanged, ReplacedAction(new SteamInputDigitalAction(771, 102, 301, 501, "local_interact"))),
            (SteamInputDigitalLoss.IdentityChanged, ReplacedAction(new SteamInputDigitalAction(771, 101, 302, 501, "local_interact"))),
            (SteamInputDigitalLoss.IdentityChanged, ReplacedAction(new SteamInputDigitalAction(771, 101, 301, 502, "local_interact"))),
            (SteamInputDigitalLoss.IdentityChanged, ReplacedAction(new SteamInputDigitalAction(771, 101, 301, 501, "Local_interact")))
        };
        foreach (var item in cases)
        {
            var player = new Player();
            var route = new SteamInputDigitalRoute(player);
            Check(route.TryBind(player, Selected, 1), "bind failed");
            Admit(route, player, 1);
            Submit(route, player, Source(1, 4, true));
            var cancelled = Submit(route, player, item.Item2(Source(1, 5)));
            Check(cancelled.Event == SteamInputDigitalEvent.Cancelled && cancelled.Loss == item.Item1 &&
                route.LastLoss == item.Item1 && cancelled.Frame == 4 && player.ReleaseActions == 0 && !player.Held,
                "loss delivered an ordinary release or changed last accepted identity");
        }

        var local = new Player();
        var selected = new SteamInputDigitalRoute(local);
        Check(selected.TryBind(local, Selected, 1), "bind failed");
        var thread = new Thread(() => {
            Check(!selected.TrySubmit(local, Source(1, 1, true), out _) && !selected.TryRevoke(local, out _),
                "wrong thread changed the route");
        });
        thread.Start();
        thread.Join();
        var inactive = Source(1, 1);
        inactive.Active = false;
        Submit(selected, local, inactive);
        Check(!selected.IsBound && selected.LastLoss == SteamInputDigitalLoss.Inactive && local.Events.Count == 0,
            "a pre-admission loss emitted input");
        Check(selected.TryBind(local, Selected, 2), "fresh selection unavailable");
        Admit(selected, local, 2);
        Submit(selected, local, Source(2, 4, true));
        Check(selected.TryRevoke(local, out var stop) && stop.Loss == SteamInputDigitalLoss.Revoked,
            "explicit teardown without a subsequent frame did not cancel");
        local.Accept(stop);
        Check(!local.Held && local.ReleaseActions == 0 && !selected.TryRevoke(local, out _),
            "teardown acted as a release or repeated");
        Console.WriteLine("PASS route, focus, identity, context, stale frame and teardown refusal controls");
    }

    static Func<SteamInputDigitalFrame, SteamInputDigitalFrame> ReplacedAction(SteamInputDigitalAction action)
    {
        return frame => { frame.Action = action; return frame; };
    }

    static void Main()
    {
        EdgeAndDisconnect();
        LossControls();
    }
}
