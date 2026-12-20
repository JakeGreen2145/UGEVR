using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using Status = Ugevr.AuthoringOperationStatus;

static class FixtureCallChecks
{
    sealed class Receiver : Component, IAuthoringFixtureReceiver
    {
        internal int Calls, Value;
        internal bool Enabled;
        internal Action DuringCall;

        public void ApplyFixtureValue(int value, bool enabled)
        {
            Calls++;
            Value = value;
            Enabled = enabled;
            DuringCall?.Invoke();
        }
    }

    sealed class WrongSignature : Component
    {
        public void ApplyFixtureValue(string value)
        {
            throw new InvalidOperationException("unapproved signature was invoked");
        }
    }

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Fixture");
        var child = new GameObject("Receiver");
        root.transform.Children.Add(child);
        var receiver = new Receiver { gameObject = child };
        child.Attached.Add(receiver);
        var wrong = new WrongSignature { gameObject = child };
        child.Attached.Add(wrong);
        var roots = new[] { root };
        var path = new[] { "Fixture", "Receiver" };
        Check(browser.Resolve(roots, new AuthoringSelector("Map", path, typeof(Receiver).AssemblyQualifiedName),
            out var handle) == AuthoringStatus.Unique, "resolve exact receiver");
        Check(browser.Resolve(roots, new AuthoringSelector("Map", path, typeof(WrongSignature).AssemblyQualifiedName),
            out var unsupported) == AuthoringStatus.Unique, "resolve unapproved script");
        try
        {
            _ = new AuthoringOperations(browser, true, wrong);
            throw new InvalidOperationException("wrong signature was accepted");
        }
        catch (ArgumentException) { }
        Check(new AuthoringOperations(browser, true).PreviewFixtureValue(roots, "fixture", handle, 42, true, 5).Status ==
            Status.Unsupported, "the fixture receiver must be explicitly bound");
        var ops = new AuthoringOperations(browser, true, receiver);
        Check(ops.PreviewFixtureValue(roots, "fixture", unsupported, 42, true, 5).Status == Status.Unsupported,
            "unbound script signature refused");
        var preview = ops.PreviewFixtureValue(roots, "fixture", handle, 42, true, 5);
        var command = preview.Command;
        Check(preview.Status == Status.Previewed && AuthoringOperation.Phase == "LateUpdate" &&
            command.Signature.Contains("System.Int32, System.Boolean") &&
            command.FixtureArguments.Value.Value == 42 && command.FixtureArguments.Value.Enabled &&
            ops.ExecuteLateUpdate(roots, command, 5).Status == Status.NotApproved && receiver.Calls == 0,
            "review typed arguments and phase before approval");
        Check(ops.Approve(command).Status == Status.Queued && ops.Approve(command).Status == Status.Duplicate &&
            ops.ExecuteLateUpdate(roots, command, 4).Status == Status.TooEarly, "duplicate and early phase control");
        receiver.DuringCall = () =>
            Check(ops.ExecuteLateUpdate(roots, command, 5).Status == Status.Stale, "consume before callback");
        Check(ops.ExecuteLateUpdate(roots, command, 5).Status == Status.Applied &&
            receiver.Calls == 1 && receiver.Value == 42 && receiver.Enabled &&
            ops.ExecuteLateUpdate(roots, command, 5).Status == Status.Stale, "exact single execution");

        command = ops.PreviewFixtureValue(roots, "fixture", handle, 0, false, 6).Command;
        Check(ops.Approve(command).Status == Status.Queued, "approve next fixture command");
        root.transform.Children.Add(new GameObject("Receiver"));
        var refusal = ops.ExecuteLateUpdate(roots, command, 6);
        Check(refusal.Status == Status.InvalidTarget && refusal.Validation == AuthoringStatus.Ambiguous &&
            receiver.Calls == 1 && Player.SideEffects == 0, "structural ambiguity refuses after approval");
        Console.WriteLine("Cooperative typed fixture call checks passed.");
    }
}
