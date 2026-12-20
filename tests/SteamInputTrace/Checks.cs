using System;
using System.IO;
using System.Text.Json;

namespace UGEVR.SteamInput.Trace;

internal static class Checks
{
    static readonly Capture Capture = new("i18-synthetic", "Cooperative Unity fixture", new string('a', 64), "local");
    static readonly ActionKey Before = new(771, "local_interact", 101, 301, 501, 4);
    static readonly ActionKey After = new(771, "local_interact", 102, 302, 502, 5);
    static readonly Plan Trial = new(Capture, Before, After, "app-pad:42");

    static Receipt Event(ActionKey action, ulong frame, Edge edge, Loss loss = Loss.None) =>
        new(Capture.Recipient, Source.SteamInput, action, frame, edge, loss);

    static Tick Record(ulong frame, ActionKey action, bool? down, params Receipt[] receipts) =>
        new(frame, action, true, down, null, receipts);

    static Trace Fixture() => new(Capture,
        new[] { Source.SteamInput, Source.Vr, Source.EmulatedGamepad },
        new[] {
            Record(100, Before, false),
            Record(101, Before, false),
            Record(102, Before, false, Event(Before, 102, Edge.Admitted)),
            Record(103, Before, true, Event(Before, 103, Edge.Pressed)),
            Record(104, Before, true),
            Record(105, Before, true) with {
                Competition = new Competition("app-pad:42", Source.EmulatedGamepad, CompetitionDecision.Refused)
            },
            Record(106, Before, false, Event(Before, 106, Edge.Released)),
            Record(107, Before, true, Event(Before, 107, Edge.Pressed)),
            Record(108, Before, null, Event(Before, 107, Edge.Cancelled, Loss.Disconnected)),
            Record(109, After, true),
            Record(110, Before, true),
            Record(111, After, false),
            Record(112, After, false),
            Record(113, After, false, Event(After, 113, Edge.Admitted)),
            Record(114, After, true, Event(After, 114, Edge.Pressed)),
            Record(115, After, false, Event(After, 115, Edge.Released)),
            Record(116, After, null, Event(After, 115, Edge.Cancelled, Loss.Revoked))
        });

    internal static void Run(JsonSerializerOptions json)
    {
        var plan = JsonSerializer.Deserialize<Plan>(JsonSerializer.Serialize(Trial, json), json)!;
        var trace = JsonSerializer.Deserialize<Trace>(JsonSerializer.Serialize(Fixture(), json), json)!;
        var result = RecipientTrace.Verify(plan, trace);
        if (result != "recipientTrace=pass receipts=9 competingDevice=refused remapOrigin=unknown")
            throw new Exception("Trace incorrectly reported physical remap origin or count.");

        Reject(3, t => t with { Receipts = new[] { t.Receipts[0], t.Receipts[0] } }, "duplicate Steam press");
        Reject(4, t => t with { Receipts = new[] { Event(Before, 104, Edge.Pressed) with { Route = Source.Vr } } },
            "duplicate VR press");
        Reject(3, t => t with { Receipts = new[] { t.Receipts[0] with { Route = Source.EmulatedGamepad } } },
            "gamepad substituted for the Steam Input route");
        Reject(3, t => t with { Receipts = new[] { t.Receipts[0] with { Recipient = "peer" } } }, "wrong recipient");
        Reject(5, t => t with { Competition = null }, "missing competing-device refusal");
        Reject(5, t => t with { Competition = t.Competition! with { Device = "app-pad:43" } }, "different competing device");
        Reject(5, t => t with { Competition = t.Competition! with { Decision = CompetitionDecision.Accepted } },
            "competing device accepted");
        Reject(5, t => t with { Receipts = new[] { Event(Before, 105, Edge.Pressed) } }, "receipt during refusal");
        Reject(8, t => t with { Receipts = new[] { Event(Before, 107, Edge.Released) } }, "disconnect as release");
        Reject(8, t => t with { Receipts = new[] { t.Receipts[0] with { Frame = 108 } } }, "loss overwrote accepted identity");
        Reject(9, t => t with { Receipts = new[] { Event(After, 109, Edge.Admitted) } }, "held reconnect admitted");
        Reject(10, t => t with { Receipts = new[] { Event(Before, 110, Edge.Pressed) } }, "retired generation replay");
        Reject(13, t => t with { Receipts = new[] { Event(Before, 113, Edge.Admitted) } }, "reconnect uses old action");
        Reject(13, t => t with { SteamPressed = true }, "non-neutral reconnect admission");
        Reject(13, t => t with { Frame = 112 }, "repeated frame");
        Reject(14, t => t with { VrEmulationActive = false }, "VR emulation disabled");
        Reject(Fixture() with { Ticks = Fixture().Ticks[..^1] }, "missing teardown");
        Reject(Fixture() with { ObservedRoutes = new[] { Source.SteamInput, Source.SteamInput, Source.Vr } },
            "unobserved emulated route");
        Reject(Fixture() with { Capture = Capture with { PlayerSha256 = new string('b', 64) } }, "wrong player digest");
        RejectJson(JsonSerializer.Serialize(trace, json).Insert(1, "\"remapOrigin\":\"ButtonA\","), json,
            "caller-supplied physical origin");
        RejectJson(JsonSerializer.Serialize(trace, json).Insert(1, "\"ticks\":[],"), json, "duplicate trace fields");
        Console.WriteLine(result);
        Console.WriteLine("PASS 21 independent capture refusal controls");
    }

    static void Reject(int index, Func<Tick, Tick> mutate, string scenario)
    {
        var trace = Fixture();
        trace.Ticks[index] = mutate(trace.Ticks[index]);
        Reject(trace, scenario);
    }

    static void Reject(Trace trace, string scenario)
    {
        try { RecipientTrace.Verify(Trial, trace); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + scenario + ".");
    }

    static void RejectJson(string document, JsonSerializerOptions json, string scenario)
    {
        try { JsonSerializer.Deserialize<Trace>(document, json); }
        catch (JsonException) { return; }
        throw new Exception("Accepted " + scenario + ".");
    }
}
