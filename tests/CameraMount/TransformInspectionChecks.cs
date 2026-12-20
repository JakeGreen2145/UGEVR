using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

static class TransformInspectionChecks
{
    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    static bool Near(Vector3 value, float x, float y, float z) =>
        MathF.Abs(value.x - x) < .0001f && MathF.Abs(value.y - y) < .0001f && MathF.Abs(value.z - z) < .0001f;

    static bool Near(Quaternion value, float x, float y, float z, float w) =>
        MathF.Abs(Quaternion.Dot(value, new Quaternion(x, y, z, w))) > .9999f;

    public static void Run()
    {
        var thread = Thread.CurrentThread;
        var browser = new AuthoringBrowser(thread, true);
        var root = new GameObject("Rig");
        var socket = new GameObject("Socket", root);
        var roots = new[] { root };
        var path = new[] { "Rig", "Socket" };
        var selector = new AuthoringSelector("MountRoom", path, typeof(Transform).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out var handle) == Unique, "select exact socket Transform");
        Check(browser.Resolve(roots, new AuthoringSelector("MountRoom", path), out var obj) == Unique,
              "select socket object");
        var t = socket.transform;
        float quarter = MathF.Sqrt(.5f);
        root.transform.LocalPosition = new(10, 20, 30);
        root.transform.LocalRotation = new(0, 0, quarter, quarter);
        t.LocalPosition = new(2, 3, 4);
        t.LocalRotation = new(quarter, 0, 0, quarter);

        Check(new AuthoringBrowser(thread).InspectTransform(roots, handle, out var disabled) == Disabled &&
              disabled == null, "inspection is opt-in");
        Check(Task.Run(() => browser.InspectTransform(roots, handle, out _)).GetAwaiter().GetResult() == WrongThread &&
              t.PositionReads == 0 && t.RotationReads == 0, "wrong thread observes no pose");
        Check(browser.InspectTransform(roots, handle, out var first) == Complete &&
              first.Selector == handle.Selector &&
              Near(first.LocalPosition, 2, 3, 4) && Near(first.LocalRotation, quarter, 0, 0, quarter) &&
              Near(first.WorldPosition, 7, 22, 34) && Near(first.WorldRotation, .5f, .5f, .5f, .5f),
              "local socket pose and independently predicted Z-rotated parent pose");
        root.transform.LocalPosition = new(20, 30, 40);
        root.transform.LocalRotation = new(0, quarter, 0, quarter);
        Check(browser.InspectTransform(roots, obj, out var second) == Complete &&
              Near(second.LocalPosition, 2, 3, 4) && Near(second.LocalRotation, quarter, 0, 0, quarter) &&
              Near(second.WorldPosition, 24, 33, 38) && Near(second.WorldRotation, .5f, .5f, -.5f, .5f) &&
              Near(first.WorldPosition, 7, 22, 34) && Near(first.WorldRotation, .5f, .5f, .5f, .5f),
              "object inspection tracks parent motion while the first snapshot stays immutable");

        int reads = t.PositionReads;
        var duplicate = new GameObject("Socket", root);
        Check(browser.InspectTransform(roots, handle, out var refused) == Ambiguous && refused == null &&
              t.PositionReads == reads, "ambiguous path refuses before observing pose");
        duplicate.name = "Other";
        var script = new Gameplay { gameObject = socket };
        socket.Attached.Add(script);
        Check(browser.Resolve(roots, new AuthoringSelector("MountRoom", path, typeof(Gameplay).AssemblyQualifiedName),
              out var unsupported) == Unique &&
              browser.InspectTransform(roots, unsupported, out refused) == UnsupportedComponent && refused == null &&
              script.Calls == 0, "unrelated component cannot be inspected");
        socket.name = "Retired";
        var replacement = new GameObject("Socket", root);
        Check(browser.InspectTransform(roots, handle, out refused) == Stale && refused == null &&
              replacement.transform.PositionReads == 0, "replacement never inherits approval");
        var newRoot = new GameObject("Rig") { scene = new("MountRoom", 2) };
        var newSocket = new GameObject("Socket", newRoot);
        var newRoots = new[] { newRoot };
        Check(browser.InspectTransform(newRoots, handle, out refused) == Stale && refused == null &&
              browser.InspectTransform(newRoots, obj, out refused) == Stale && refused == null &&
              newSocket.transform.PositionReads == 0, "replacing the hierarchy retires both forms of old handle");
        Check(browser.Resolve(newRoots, selector, out var fresh) == Unique &&
              browser.InspectTransform(newRoots, fresh, out var renewed) == Complete &&
              renewed.Selector == fresh.Selector && newSocket.transform.PositionReads == 1,
              "a fresh selection observes the replacement hierarchy");
        t.Dead = true;
        Check(browser.InspectTransform(roots, handle, out refused) == Destroyed && refused == null &&
              t.PoseWrites == 0 && root.transform.PoseWrites == 0, "destroyed approval refuses and inspector writes nothing");
        Console.WriteLine("Read-only Transform and socket pose checks passed.");
    }
}
