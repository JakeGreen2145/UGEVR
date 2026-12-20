using System;
using UGEVR.SteamInput.Fixture;
using UnityEngine;

static class Program
{
    const string Flag = "-ugevr-steam-input-unity";
    const string Identity = "STEAM_INPUT_UNITY app=771 controller=101 set=301 action=501 name=local_interact ";
    static readonly string[] Expected = {
        "generation=1 frame=3 event=Admitted loss=None held=0 releases=0",
        "generation=1 frame=4 event=Pressed loss=None held=1 releases=0",
        "generation=1 frame=6 event=Released loss=None held=0 releases=1",
        "generation=1 frame=7 event=Pressed loss=None held=1 releases=1",
        "generation=1 frame=7 event=Cancelled loss=CompetingRoute held=0 releases=1",
        "STEAM_INPUT_UNITY competing-press steam-held=0",
        "generation=2 frame=4 event=Admitted loss=None held=0 releases=1",
        "generation=2 frame=5 event=Pressed loss=None held=1 releases=1",
        "generation=2 frame=5 event=Cancelled loss=Disconnected held=0 releases=1"
    };

    static SteamInputUnityProbe Create()
    {
        return new SteamInputUnityProbe { Local = new SteamInputUnityRecipient(), Peer = new SteamInputUnityRecipient() };
    }

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static void Reject(Action setup)
    {
        try { setup(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid opt-in or recipient selection accepted.");
    }

    static void CompleteScenario()
    {
        Debug.Lines.Clear();
        var probe = Create();
        var local = probe.Local;
        var peer = probe.Peer;
        Check(probe.TryArm(new[] { Flag }), "Explicit opt-in refused.");
        Reject(() => probe.TryArm(new[] { Flag }));
        // Editing the public scene references after arming must not retarget delivery.
        probe.Local = new SteamInputUnityRecipient();
        probe.Peer = local;
        for (int i = 0; i < 20; ++i) probe.Step();
        Check(probe.Complete, "Expected the full fixture sequence.");
        probe.Step();
        probe.Stop();
        Check(Debug.Lines.Count == Expected.Length + 1, "Missing or duplicate trace line.");
        for (int i = 0; i < Expected.Length; ++i)
        {
            string expected = Expected[i].StartsWith("generation=", StringComparison.Ordinal) ? Identity + Expected[i] : Expected[i];
            Check(Debug.Lines[i] == expected, "Unexpected local trace at receipt " + i + ": " + Debug.Lines[i]);
        }
        Check(Debug.Lines[Expected.Length] == "STEAM_INPUT_UNITY passed local=8 peer=0 releases=1 competing-presses=1" &&
            !local.Held && local.ReleaseActions == 1 && local.CompetingPresses == 1 &&
            peer.Receipts == 0 && peer.CompetingPresses == 0 && probe.Local.Receipts == 0,
            "A release, cancellation or replaced scene reference changed a recipient.");
        foreach (string line in Debug.Lines) Console.WriteLine(line);
    }

    static void VerifyRefusalsAndStop()
    {
        Debug.Lines.Clear();
        var disabled = Create();
        Check(!disabled.TryArm(new[] { Flag + "-off" }), "Unknown flag enabled the scenario.");
        disabled.Step();
        Check(Debug.Lines.Count == 0, "Inactive component emitted input.");
        Reject(() => disabled.TryArm(new[] { Flag, Flag }));
        disabled.Peer = disabled.Local;
        Reject(() => disabled.TryArm(new[] { Flag }));
        var probe = Create();
        Check(probe.TryArm(new[] { Flag }), "Could not arm stop control.");
        for (int i = 0; i < 4; ++i) probe.Step();
        probe.Local.isActiveAndEnabled = false;
        probe.Step();
        probe.Stop();
        probe.Step();
        Check(Debug.Lines.Count == 3 && Debug.Lines[2] ==
            Identity + "generation=1 frame=4 event=Cancelled loss=Revoked held=0 releases=0" &&
            !probe.Local.Held && probe.Local.ReleaseActions == 0 && !probe.Complete,
            "Disabled recipient received a release or subsequent delivery.");
        Reject(() => probe.TryArm(new[] { Flag }));
        Console.WriteLine("PASS explicit fixture opt-in, distinct recipient and disable cancellation");
    }

    static void Main()
    {
        CompleteScenario();
        VerifyRefusalsAndStop();
    }
}
