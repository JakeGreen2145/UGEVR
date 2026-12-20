using System;
using System.Collections.Generic;
using System.IO;

namespace UGEVR.SteamInput.Trace;

internal enum Source { SteamInput, Vr, EmulatedGamepad }
internal enum Edge { Admitted, Pressed, Released, Cancelled }
internal enum Loss { None, Disconnected, Revoked }
internal enum CompetitionDecision { Refused, Accepted }

internal sealed record ActionKey(uint App, string ActionName, ulong Controller, ulong ActionSet,
    ulong Action, ulong Generation)
{
    internal bool Valid => App > 0 && !string.IsNullOrWhiteSpace(ActionName) &&
        Controller > 0 && ActionSet > 0 && Action > 0 && Generation > 0;
}

internal sealed record Capture(string Trial, string Player, string PlayerSha256, string Recipient);
internal sealed record Plan(Capture Capture, ActionKey Initial, ActionKey Reconnected, string CompetingDevice);
internal sealed record Competition(string Device, Source Route, CompetitionDecision Decision);
internal sealed record Receipt(string Recipient, Source Route, ActionKey Action, ulong Frame, Edge Edge, Loss Loss);

internal sealed record Tick(ulong Frame, ActionKey Action, bool VrEmulationActive, bool? SteamPressed,
    Competition? Competition, Receipt[] Receipts);

internal sealed record Trace(Capture Capture, Source[] ObservedRoutes, Tick[] Ticks);

internal static class RecipientTrace
{
    // The plan is independent of the captured receipt stream. An observer must
    // report every receipt at all three ingress paths, including rejected-device trials.
    static readonly (bool Reconnected, bool? Pressed, Edge? Edge, Loss Loss)[] Schedule =
    {
        (false, false, null, Loss.None),                 // Neutral 1
        (false, false, null, Loss.None),                 // Neutral 2
        (false, false, Edge.Admitted, Loss.None),        // Neutral 3
        (false, true, Edge.Pressed, Loss.None),
        (false, true, null, Loss.None),                  // Held
        (false, true, null, Loss.None),                  // Competing device attempted
        (false, false, Edge.Released, Loss.None),
        (false, true, Edge.Pressed, Loss.None),
        (false, null, Edge.Cancelled, Loss.Disconnected),
        (true, true, null, Loss.None),                   // Held reconnect
        (false, true, null, Loss.None),                  // Retired generation after reconnect
        (true, false, null, Loss.None),                  // Fresh neutral 1
        (true, false, null, Loss.None),                  // Fresh neutral 2
        (true, false, Edge.Admitted, Loss.None),         // Fresh neutral 3
        (true, true, Edge.Pressed, Loss.None),
        (true, false, Edge.Released, Loss.None),
        (true, null, Edge.Cancelled, Loss.Revoked)
    };
    const int CompetitionIndex = 5;

    internal static string Verify(Plan plan, Trace trace)
    {
        Check(Valid(plan), "Invalid named action, recipient or competing-device plan.");
        Check(trace.Capture == plan.Capture, "Trace does not identify the planned player, recipient and trial.");
        Check(trace.ObservedRoutes is { Length: 3 } &&
            new HashSet<Source>(trace.ObservedRoutes).SetEquals(Enum.GetValues<Source>()),
            "Steam Input, VR and emulated-gamepad recipient ingress must all be observed.");
        Check(trace.Ticks != null && trace.Ticks.Length == Schedule.Length, "Incomplete or extra capture ticks.");

        ulong previousFrame = 0;
        int receipts = 0;
        for (int i = 0; i < Schedule.Length; i++)
        {
            var tick = trace.Ticks![i];
            var expected = Schedule[i];
            Check(tick != null && tick.Frame > 0 &&
                (i == 0 || (tick.Frame > previousFrame && tick.Frame - previousFrame == 1)),
                "Capture frames are missing, repeated or reordered at tick " + (i + 1) + ".");
            Check(tick!.VrEmulationActive, "VR emulation absent at tick " + (i + 1) + ".");
            var action = expected.Reconnected ? plan.Reconnected : plan.Initial;
            Check(tick.Action == action && tick.SteamPressed == expected.Pressed,
                "Unexpected digital observation or action identity at tick " + (i + 1) + ".");
            if (i == CompetitionIndex)
                Check(tick.Competition == new Competition(plan.CompetingDevice, Source.EmulatedGamepad,
                    CompetitionDecision.Refused), "Planned competing gamepad refusal was not recorded.");
            else
                Check(tick.Competition == null, "Unexpected competing device attempt.");

            Check(tick.Receipts != null && tick.Receipts.Length == (expected.Edge.HasValue ? 1 : 0),
                "Missing or duplicate game delivery at tick " + (i + 1) + ".");
            if (expected.Edge is Edge edge)
            {
                // Both cancellation checkpoints follow a valid frame from the
                // same binding. Neither loss tick supplies an ordinary release.
                ulong originFrame = edge == Edge.Cancelled ? previousFrame : tick.Frame;
                var wanted = new Receipt(plan.Capture.Recipient, Source.SteamInput, action, originFrame, edge, expected.Loss);
                Check(tick.Receipts![0] == wanted,
                    "Recipient, route, edge or cancellation identity disagrees at tick " + (i + 1) + ".");
                ++receipts;
            }
            previousFrame = tick.Frame;
        }
        return $"recipientTrace=pass receipts={receipts} competingDevice=refused remapOrigin=unknown";
    }

    static bool Valid(Plan plan)
    {
        return plan.Capture != null && !string.IsNullOrWhiteSpace(plan.Capture.Trial) &&
            !string.IsNullOrWhiteSpace(plan.Capture.Player) && !string.IsNullOrWhiteSpace(plan.Capture.Recipient) &&
            ValidDigest(plan.Capture.PlayerSha256) && !string.IsNullOrWhiteSpace(plan.CompetingDevice) &&
            plan.Initial is { Valid: true } && plan.Reconnected is { Valid: true } &&
            plan.Initial.App == plan.Reconnected.App && plan.Initial.ActionName == plan.Reconnected.ActionName &&
            plan.Reconnected.Generation > plan.Initial.Generation;
    }

    static bool ValidDigest(string value)
    {
        if (value == null || value.Length != 64) return false;
        foreach (char character in value)
            if (!char.IsAsciiHexDigit(character)) return false;
        return true;
    }

    static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }
}
