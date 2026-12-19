using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

static class CameraInspectionChecks
{
    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var thread = Thread.CurrentThread;
        var browser = new AuthoringBrowser(thread, true);
        var root = new GameObject("Room");
        var rig = new GameObject("View") { activeInHierarchy = false };
        var camera = new Camera { gameObject = rig, Id = 54, enabled = true, orthographic = true, depth = -2, Value = -17 };
        rig.Attached.Add(camera);
        rig.Attached.Add(new Player { gameObject = rig });
        root.transform.Children.Add(rig);
        var roots = new[] { root };
        var path = new[] { "Room", "View" };
        var selector = new AuthoringSelector("Map", path, typeof(Camera).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out var handle) == Unique, "resolve camera under approved root");
        var script = new AuthoringSelector("Map", path, typeof(Player).AssemblyQualifiedName);
        Check(browser.Resolve(roots, script, out var player) == Unique, "resolve unrelated script");
        Check(new AuthoringBrowser(thread).InspectCamera(roots, handle, out var info) == Disabled && info == null,
              "opt-in precedes inspection");
        Check(new AuthoringBrowser(thread, true).InspectCamera(roots, handle, out info) == Stale && info == null,
              "inspection uses the issuing browser");
        int reads = UnityEngine.Object.Reads;
        AuthoringStatus crossThread = Complete;
        var other = new Thread(() => crossThread = browser.InspectCamera(roots, handle, out _));
        other.Start();
        other.Join();
        Check(crossThread == WrongThread && UnityEngine.Object.Reads == reads, "wrong thread reaches no Unity reads");
        Check(browser.InspectCamera(roots, player, out info) == UnsupportedComponent && info == null,
              "no script inspection");
        Check(browser.InspectCamera(roots, handle, out info) == Complete && info != null &&
              info.Selector == handle.Selector && !info.ActiveInHierarchy && info.Enabled &&
              info.Orthographic && info.Depth == -2 && info.CullingMask == -17,
              "read the actual camera facts, including enabled camera on an inactive object");
        var observed = info;
        camera.Value = 22;
        Check(observed.CullingMask == -17, "snapshot does not follow subsequent changes");

        int maskReads = camera.Gets;
        root.transform.Children.Add(new GameObject("View"));
        Check(browser.InspectCamera(roots, handle, out info) == Ambiguous && info == null &&
              camera.Gets == maskReads, "a second object at the path refuses before camera field reads");
        root.transform.Children.RemoveAt(1);
        var replacement = new Camera { gameObject = rig, Id = camera.Id };
        rig.Attached[1] = replacement;
        Check(browser.InspectCamera(roots, handle, out info) == Stale && info == null && replacement.Gets == 0,
              "recycled ID does not authorize replacement");
        rig.Attached[1] = camera;
        camera.Dead = true;
        Check(browser.InspectCamera(roots, handle, out info) == Destroyed && info == null, "destroyed camera refuses");
        camera.Dead = false;
        var wide = new GameObject("Other");
        for (int i = 0; i < AuthoringBrowser.MaxObjects; i++) wide.transform.Children.Add(rig);
        Check(browser.InspectCamera(new[] { root, wide }, handle, out info) == LimitExceeded && info == null &&
              camera.Gets == maskReads, "budget overflow anywhere discards the observation");
        camera.FailRead = true;
        Check(browser.InspectCamera(roots, handle, out info) == Unavailable && info == null &&
              camera.Sets == 0 && camera.Calls == 0 && camera.ViewResets == 0 && Player.SideEffects == 0,
              "read failure publishes no partial data, writes or script calls");
        Console.WriteLine("Read-only camera inspection checks passed.");
    }
}
