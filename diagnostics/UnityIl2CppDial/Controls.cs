using System;
using UGEVR.Examples;
using UnityEngine;
using UnityEngine.SceneManagement;

static class Controls
{
    sealed class Missing { public int Level { get; set; } }
    sealed class Overload { public int Level { get; set; } public void Capture(int ignored) {} }
    sealed class ReadOnly { public int Level { get; private set; } public void Capture() {} }

    static ProbeDial Create(int lifetime, string name = "Controlled dial")
    {
        var root = new GameObject(name) { scene = new Scene("OwnedDialScene", lifetime) };
        var dial = new ProbeDial { Id = 42, gameObject = root };
        root.Attached.Add(dial);
        return dial;
    }

    static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException error) {
            if (error.Message == message) return;
            throw;
        }
        throw new Exception("Expected refusal: " + message);
    }

    static void Main(string[] args)
    {
        Prelink.Check(args[0], args[1]);
        DialRetention.CheckMetadata(typeof(ProbeDial));
        foreach (var type in new[] { typeof(Missing), typeof(Overload), typeof(ReadOnly) })
            Reject(() => DialRetention.CheckMetadata(type), "missing retained Level or Capture");

        var exact = new Scene("OwnedDialScene", 1);
        foreach (var fault in new[] { "missing", "duplicate", "different lifetime", "still live" }) {
            var supplied = Create(1);
            var pending = new DialRetention(supplied);
            if (fault != "missing") pending.Unloaded(fault == "different lifetime"
                ? new Scene("OwnedDialScene", 2) : exact);
            if (fault == "duplicate") pending.Unloaded(exact);
            supplied.Dead = fault != "still live";
            Reject(pending.Retire, "expected one exact scene unload and destroyed component");
            DialScenario.Require(supplied.Calls == 0, "retirement side effect");
        }

        var original = Create(1);
        var retained = new DialRetention(original);
        Reject(() => retained.Replace(Create(2)), "replacement order");
        original.Dead = true;
        retained.Unloaded(exact);
        retained.Retire();
        Reject(() => retained.Replace(Create(2, "Other")), "expected identical structural selector");
        retained.Replace(Create(2));
        Console.WriteLine("SIMULATED metadata and matching unload, destruction, same-ID replacement passed");
    }
}
