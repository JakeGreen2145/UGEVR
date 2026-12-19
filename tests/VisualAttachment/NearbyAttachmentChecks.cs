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
#if UGEVR_NO_PHYSICS
        Check(browser.PreviewNearbyCollider(roots, player, center, 1, filter, out var unsupported) ==
              AuthoringStatus.Unavailable && unsupported == null,
              "stripped players cannot authorize a collider using the pivot query");
#else
        CheckColliderOverlap(browser);
#endif
        Console.WriteLine("Nearby authoring selection and protected attachment checks passed.");
    }

    static void CheckColliderOverlap(AuthoringBrowser browser)
    {
        var player = new GameObject("Player");
        var playerShape = new SphereCollider { gameObject = player };
        player.Attached.Add(playerShape);
        var world = new GameObject("Props");
        var target = new GameObject("LongBox", world);
        target.Attached.Add(new MeshRenderer { gameObject = target });
        target.transform.localPosition = new(30, 0, 0);
        var box = new BoxCollider { gameObject = target, SurfacePoint = new(1, 0, 0) };
        target.Attached.Add(box);
        var other = new GameObject("Other", world);
        other.Attached.Add(new MeshRenderer { gameObject = other });
        var trigger = new CapsuleCollider { gameObject = other, isTrigger = true };
        other.Attached.Add(trigger);
        var scope = new[] { player, world };
        string filter = typeof(MeshRenderer).AssemblyQualifiedName;
        AuthoringStatus Preview(out AuthoringColliderPreview preview) =>
            browser.PreviewNearbyCollider(scope, player, default, 1, filter, out preview);

        Check(browser.ResolveNearby(scope, player, default, 1, filter, out _) == AuthoringStatus.Missing,
              "the far-pivot box is outside the pivot query");
        Check(Preview(out var stale) == AuthoringStatus.Unique && stale.Selector.Path[1] == "LongBox" &&
              playerShape.SurfaceReads == 0 && trigger.SurfaceReads == 0,
              "a boundary point selects the far-pivot box while triggers and the player are excluded");
        box.SurfacePoint = new(2, 0, 0);
        Check(browser.ConfirmNearbyCollider(scope, stale, out var rejected) == AuthoringStatus.Missing &&
              rejected == null, "surface movement before confirmation refuses");
        box.SurfacePoint = default;
        Check(browser.ConfirmNearbyCollider(scope, stale, out _) == AuthoringStatus.Stale,
              "failed confirmation consumes the preview");
        Check(Preview(out stale) == AuthoringStatus.Unique, "fresh surface preview");
        var replacement = new BoxCollider { gameObject = target };
        target.Attached.Remove(box);
        target.Attached.Add(replacement);
        Check(browser.ConfirmNearbyCollider(scope, stale, out _) == AuthoringStatus.Stale,
              "a replacement collider needs new approval even on the same object");
        trigger.isTrigger = false;
        Check(Preview(out var ambiguous) == AuthoringStatus.Ambiguous && ambiguous == null,
              "two overlapping objects return no preview");
        trigger.enabled = false;
        Check(Preview(out var oldPreview) == AuthoringStatus.Unique, "first pending collider preview");
        Check(Preview(out var currentPreview) == AuthoringStatus.Unique &&
              browser.ConfirmNearbyCollider(scope, oldPreview, out _) == AuthoringStatus.Stale &&
              browser.CancelNearbyCollider(oldPreview) == AuthoringStatus.Stale,
              "superseded approval cannot confirm or cancel the current preview");
        Check(Task.Run(() => browser.CancelNearbyCollider(currentPreview)).GetAwaiter().GetResult() ==
              AuthoringStatus.WrongThread &&
              browser.CancelNearbyCollider(currentPreview) == AuthoringStatus.Complete &&
              browser.ConfirmNearbyCollider(scope, currentPreview, out _) == AuthoringStatus.Stale,
              "only the Unity thread cancels the exact pending preview");
        Check(Preview(out var beforeMiss) == AuthoringStatus.Unique &&
              browser.PreviewNearbyCollider(scope, player, new Vector3(100, 0, 0), 1, filter, out _) ==
              AuthoringStatus.Missing && browser.ConfirmNearbyCollider(scope, beforeMiss, out _) == AuthoringStatus.Stale,
              "a newer miss retires the previously displayed candidate");
        Check(Preview(out var approved) == AuthoringStatus.Unique, "disabled collider is ignored");
        Check(browser.ConfirmNearbyCollider(scope, approved, out var candidate) == AuthoringStatus.Unique &&
              browser.ConfirmNearbyCollider(scope, approved, out _) == AuthoringStatus.Stale,
              "fresh confirmation yields a one-shot exact object approval");
        target.name = "Gone";
        Check(browser.Validate(scope, candidate) == AuthoringStatus.Stale &&
              player.transform.Writes == 0, "approved object still uses normal stale-handle checks");
    }
}
