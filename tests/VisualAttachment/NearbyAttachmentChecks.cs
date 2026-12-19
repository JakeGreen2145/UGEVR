using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;

static class NearbyAttachmentChecks
{
    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var player = new GameObject("Player");
        var held = new GameObject("Held", player);
        held.Attached.Add(new MeshRenderer());
        var world = new GameObject("World");
        var target = new GameObject("Target", world);
        target.Attached.Add(new MeshRenderer());
        var other = new GameObject("Other", world);
        var roots = new[] { player, world };
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var center = new Vector3(14, 5, 6);
        string filter = typeof(MeshRenderer).AssemblyQualifiedName;

        Check(Task.Run(() => browser.ResolveNearby(roots, player, center, 1, filter, out _))
              .GetAwaiter().GetResult() == AuthoringStatus.WrongThread, "Unity-thread query only");
        Check(browser.ResolveNearby(roots, player, center, float.NaN, filter, out _) ==
              AuthoringStatus.InvalidScope, "reject nonfinite radius");
        Check(browser.ResolveNearby(new[] { player, world, held }, player, center, 1, filter, out _) ==
              AuthoringStatus.InvalidScope, "nested approved root cannot bypass protection");
        Check(browser.ResolveNearby(roots, player, new Vector3(50, 5, 6), 1, filter, out var missing) ==
              AuthoringStatus.Missing && missing == null, "empty overlap returns no candidate");
        Check(browser.ResolveNearby(roots, player, center, 1, null, out var broad) ==
              AuthoringStatus.Ambiguous && broad == null, "unfiltered overlap is ambiguous");
        other.Attached.Add(new MeshRenderer());
        Check(browser.ResolveNearby(roots, player, center, 1, filter, out broad) ==
              AuthoringStatus.Ambiguous && broad == null, "two nearby typed matches are ambiguous");
        other.name = "Target";
        other.transform.localPosition = new(20, 5, 6);
        Check(browser.ResolveNearby(roots, player, center, 1, filter, out broad) ==
              AuthoringStatus.Ambiguous && broad == null, "far duplicate still invalidates structural selector");
        other.name = "Other";
        other.transform.localPosition = new(4, 5, 6);
        other.activeInHierarchy = false;
        Check(browser.ResolveNearby(roots, player, center, 1, filter, out var candidate) ==
              AuthoringStatus.Unique && candidate.Selector.Path[1] == "Target", "filtered explicit candidate");
        Check(target.transform.Writes == 0 && player.transform.Writes == 0, "preview made no writes");

        var offset = new RigidPose(default, Orientation.Identity);
        var attachment = new VisualAttachment(candidate, VisualSource.Hmd, offset);
        var sample = new VisualAttachmentSample(VisualSource.Hmd, 1,
            new RigidPose(new Position(20, 30, 40), Orientation.Identity), true);
        Check(attachment.TryRender(browser, roots, candidate, 1, sample, () =>
        {
            Check(target.transform.position == new Vector3(20, 30, 40), "explicit approved object draws at pose");
            Check(player.transform.Writes == 0 && held.transform.Writes == 0, "protected subtree stays untouched");
        }) && target.transform.position == center && player.transform.Writes == 0 && held.transform.Writes == 0,
            "scoped render restores selected object only");
        target.name = "Retired";
        _ = new GameObject("Target", world);
        Check(!attachment.TryRender(browser, roots, candidate, 2, new VisualAttachmentSample(
            VisualSource.Hmd, 2, sample.WorldPose, true), () => throw new InvalidOperationException("replacement drew")),
            "replacement needs fresh approval");
        Console.WriteLine("Nearby authoring selection and protected attachment checks passed.");
    }
}
