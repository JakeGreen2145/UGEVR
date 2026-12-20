using System;
using System.Threading;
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

    static void LateControls()
    {
        const string late = "-ugevrDialLateProbe", original = "-ugevrDialProbe";
        DialScenario.Require(LateDial.Mode(new[] { original }) == original &&
            LateDial.Mode(new[] { "-batchmode", late }) == late &&
            LateDial.Mode(new[] { "-batchmode" }) == null && LateDial.Mode(new[] { late, original }) == null &&
            LateDial.Mode(new[] { late, late }) == null, "dial consent");
        var target = Create(1);
        var first = new LateDial(target, 1, null);
        bool accepted = true;
        var worker = new Thread(() => { int ignored; accepted = first.TryRead(1, out ignored); });
        worker.Start();
        worker.Join();
        int value;
        DialScenario.Require(!accepted && !first.TryRead(2, out value) && first.Reads == 0, "foreign callback");
        DialScenario.Require(first.TryRead(1, out value) && value == 0, "initial reflection");
        first.Edit();
        Reject(first.Edit, "late edit");
        DialScenario.Require(first.TryRead(1, out value) && value == 37 && target.Calls == 1, "second reflection");
        Reject(() => new LateDial(Create(2), 2, first), "generation order");
        first.Close();
        DialScenario.Require(!first.TryRead(1, out value) && first.Reads == 2, "closed live read");
        target.Dead = true;
        Reject(() => new LateDial(Create(2), 3, first), "generation order");
        Reject(() => new LateDial(Create(2, "Other"), 2, first), "late selector");
        var replacement = Create(2);
        var second = new LateDial(replacement, 2, first);
        DialScenario.Require(!first.TryRead(1, out value) && !second.TryRead(1, out value) &&
            second.Reads == 0 && second.TryRead(2, out value) && value == 0, "same-ID stale work");
        second.Edit();
        DialScenario.Require(second.TryRead(2, out value) && value == 37 && replacement.Calls == 1, "replacement read");
        replacement.Dead = true;
        DialScenario.Require(!second.TryRead(2, out value) && second.Reads == 2, "destroyed before close");
        second.Close();
        Console.WriteLine("SIMULATED late reflection, wrong thread, stale callback and replacement passed");
    }

    static void Main(string[] args)
    {
        Prelink.Check(args[0], args[1]);
        LateControls();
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
