using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;

static class ReattachmentChecks
{
    const string Game = "steam:383870";
    static readonly string Build = new('a', 64);
    static readonly AuthoringSelector Selection = new("Map", new[] { "Root", "Mesh" });

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static GameObject Mesh(GameObject root)
    {
        var leaf = new GameObject("Mesh", root) { scene = root.scene };
        leaf.Attached.Add(new MeshRenderer());
        return leaf;
    }

    static VisualAttachmentSample Sample(long frame) =>
        new(VisualSource.RightGrip, frame, new RigidPose(new Position(10, 20, 30), Orientation.Identity), true);

    public static void Run()
    {
        var reviewed = $"""
            schema_version: "1"
            game_id: "{Game}"
            build_sha256: "{Build}"
            scene_name: "Map"
            path_count: "2"
            path_0: "Root"
            path_1: "Mesh"
            component_type: ""
            kind: "visual_attachment_snapshot"
            selector_revision: "1"
            selector_sha256: "{Build}"
            rule_revision: "2"
            calibration_revision: "3"
            source: "RightGrip"
            offset_world: "0.5,0.25,0.125"
            rotation_xyzw: "0,0,0,1"
            """;
        string current = reviewed;
        int storeReads = 0;
        var owner = new RebindingVisualAttachment(Thread.CurrentThread, reviewed, Game, Build, Selection,
            1, 2, 3, VisualSource.RightGrip, () => { ++storeReads; return current; });
        var root = new GameObject("Root");
        var leaf = Mesh(root);
        var roots = new[] { root };
        var t = leaf.transform;
        Action forbidden = () => throw new InvalidOperationException("unexpected draw");
        void Refuse(long frame, AuthoringStatus expected)
        {
            Check(!owner.TryRender(roots, frame, Sample(frame), forbidden, out var status) && status == expected,
                $"expected {expected}, received {status}");
        }

        Refuse(1, AuthoringStatus.Disabled);
        Check(owner.InspectTarget(roots, out var previous) == AuthoringStatus.Unique, "first preview");
        Check(owner.InspectTarget(roots, out var offer) == AuthoringStatus.Unique && storeReads == 0, "preview only");
        Refuse(1, AuthoringStatus.Disabled);
        Check(owner.ConfirmTarget(roots, previous) == AuthoringStatus.Stale, "superseded preview");
        Check(Task.Run(() => owner.ConfirmTarget(roots, offer)).GetAwaiter().GetResult() ==
              AuthoringStatus.WrongThread, "confirmation must run on Unity thread");

        var duplicate = Mesh(root);
        Check(owner.ConfirmTarget(roots, offer) == AuthoringStatus.Ambiguous, "duplicates at confirmation");
        Check(owner.InspectTarget(roots, out var ambiguous) == AuthoringStatus.Ambiguous && ambiguous == null,
              "duplicates at inspection");
        duplicate.name = "Other";
        Check(owner.ConfirmTarget(roots, offer) == AuthoringStatus.Stale, "consumed failed offer");
        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              owner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "confirm unique target");
        var saved = (t.localPosition, t.localRotation, t.hasChanged);
        Check(owner.TryRender(roots, 1, Sample(1), () =>
        {
            Check(t.position == new Vector3(10.5f, 20.25f, 30.125f), "reviewed calibrated pose");
            Check(owner.InspectTarget(roots, out _) == AuthoringStatus.Disabled, "no reentrant inspection");
        }, out var rendered) && rendered == AuthoringStatus.Unique, "render confirmed target");
        Check(saved == (t.localPosition, t.localRotation, t.hasChanged), "restore position, rotation and changed flag");

        leaf.name = "Gone";
        Refuse(2, AuthoringStatus.Missing);
        leaf.name = "Mesh";
        Refuse(2, AuthoringStatus.Disabled);
        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              owner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "renew after missing");
        duplicate.name = "Mesh";
        Refuse(2, AuthoringStatus.Ambiguous);
        duplicate.name = "Other";
        Refuse(2, AuthoringStatus.Disabled);
        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              owner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "renew after ambiguity");

        var replacementRoot = new GameObject("Root") { scene = new("Map", 2) };
        var replacement = Mesh(replacementRoot);
        roots = new[] { replacementRoot };
        Refuse(2, AuthoringStatus.Stale);
        Refuse(2, AuthoringStatus.Disabled);
        Check(replacement.transform.Writes == 0 && owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique,
              "scene replacement needs explicit confirmation");
        replacement.Dead = true;
        replacementRoot.transform.Children.Clear();
        var respawn = Mesh(replacementRoot);
        Check(owner.ConfirmTarget(roots, offer) == AuthoringStatus.Destroyed && respawn.transform.Writes == 0,
              "respawn after inspection cannot inherit approval");
        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              owner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "renew respawn");
        Refuse(1, AuthoringStatus.Unique); // Accepted frame numbers survive rebinding.

        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique, "inspect attached target");
        int readsBeforeDetach = storeReads;
        owner.Detach();
        Check(storeReads == readsBeforeDetach && current == reviewed, "detach does not touch saved records");
        Check(owner.ConfirmTarget(roots, offer) == AuthoringStatus.Stale, "detach invalidates offered approval");
        Refuse(2, AuthoringStatus.Disabled);
        Check(owner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              owner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "attach after detach");
        current = null;
        Refuse(2, AuthoringStatus.Disabled);
        current = reviewed;
        Check(owner.InspectTarget(roots, out _) == AuthoringStatus.Disabled && respawn.transform.Writes == 0,
              "removed rule retires owner until a fresh review");

        var faultOwner = new RebindingVisualAttachment(Thread.CurrentThread, reviewed, Game, Build, Selection,
            1, 2, 3, VisualSource.RightGrip, () => reviewed);
        Check(faultOwner.InspectTarget(roots, out offer) == AuthoringStatus.Unique &&
              faultOwner.ConfirmTarget(roots, offer) == AuthoringStatus.Unique, "confirm draw fault fixture");
        var failure = new ApplicationException("draw failure");
        var rt = respawn.transform;
        var respawnSaved = (rt.localPosition, rt.localRotation, rt.hasChanged);
        try
        {
            faultOwner.TryRender(roots, 2, Sample(2), () => throw failure, out _);
            throw new InvalidOperationException("draw failure swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, failure)) { }
        Check(respawnSaved == (rt.localPosition, rt.localRotation, rt.hasChanged) &&
              faultOwner.InspectTarget(roots, out _) == AuthoringStatus.Disabled, "draw fault restores and retires");
        CheckDetachScope(reviewed);
        Console.WriteLine("Scene-safe visual reattachment checks passed");
    }

    static void CheckDetachScope(string reviewed)
    {
        var thread = Thread.CurrentThread;
        var root = new GameObject("Root");
        var roots = new[] { root };
        int reads = 0;
        RebindingVisualAttachment Attach(string name)
        {
            var leaf = Mesh(root);
            leaf.name = name;
            var selector = new AuthoringSelector("Map", new[] { "Root", name });
            var snapshot = reviewed.Replace("path_1: \"Mesh\"", $"path_1: \"{name}\"");
            var owner = new RebindingVisualAttachment(thread, snapshot, Game, Build, selector,
                1, 2, 3, VisualSource.RightGrip, () => { ++reads; return snapshot; });
            Renew(owner);
            return owner;
        }

        void Renew(RebindingVisualAttachment owner) =>
            Check(owner.InspectTarget(roots, out var candidate) == AuthoringStatus.Unique &&
                  owner.ConfirmTarget(roots, candidate) == AuthoringStatus.Unique, "renew exact batch target");

        var first = Attach("First");
        var second = Attach("Second");
        var unrelated = Attach("Unrelated");
        var scope = new[] { first, second };
        Check(RebindingVisualAttachment.PreviewDetach(new[] { first, first }, out _) == AuthoringStatus.Ambiguous,
            "duplicate target refused");
        Check(RebindingVisualAttachment.PreviewDetach(new RebindingVisualAttachment[33], out _) ==
              AuthoringStatus.LimitExceeded, "detach work is bounded");
        Check(RebindingVisualAttachment.PreviewDetach(scope, out var stale) == AuthoringStatus.Complete,
            "preview the exact selected live scope");
        second.Detach();
        Renew(second);
        Check(stale.Confirm() == AuthoringStatus.Stale &&
              first.TryRender(roots, 1, Sample(1), () => { }, out _), "stale approval leaves other owners attached");

        int before = reads;
        Check(RebindingVisualAttachment.PreviewDetach(scope, out var superseded) == AuthoringStatus.Complete,
            "preview scope before overlap");
        Check(RebindingVisualAttachment.PreviewDetach(new[] { second, unrelated }, out var newer) ==
              AuthoringStatus.Complete && superseded.Confirm() == AuthoringStatus.Stale &&
              Task.Run(newer.Cancel).GetAwaiter().GetResult() == AuthoringStatus.WrongThread &&
              newer.Cancel() == AuthoringStatus.Complete && newer.Confirm() == AuthoringStatus.Stale &&
              reads == before, "overlap retires old confirmation and cancellation consumes only the new preview");
        Check(first.TryRender(roots, 2, Sample(2), () => { }, out _) &&
              second.TryRender(roots, 2, Sample(2), () => { }, out _) &&
              unrelated.TryRender(roots, 2, Sample(2), () => { }, out _), "cancellation leaves every owner attached");
        before = reads;
        Check(RebindingVisualAttachment.PreviewDetach(scope, out var confirmed) == AuthoringStatus.Complete &&
              confirmed.Targets.Count == 2 && confirmed.Targets[0].Selector.Path[1] == "First" &&
              confirmed.Targets[1].Selector.Path[1] == "Second", "inspect exact displayed scope");
        scope[0] = unrelated;
        Check(Task.Run(confirmed.Confirm).GetAwaiter().GetResult() == AuthoringStatus.WrongThread &&
              confirmed.Confirm() == AuthoringStatus.Complete && confirmed.Confirm() == AuthoringStatus.Stale &&
              reads == before, "one-shot confirmation uses copied scope and avoids storage");
        Action forbidden = () => throw new InvalidOperationException("detached target drew");
        Check(!first.TryRender(roots, 3, Sample(3), forbidden, out var firstStatus) &&
              firstStatus == AuthoringStatus.Disabled &&
              !second.TryRender(roots, 3, Sample(3), forbidden, out var secondStatus) &&
              secondStatus == AuthoringStatus.Disabled &&
              unrelated.TryRender(roots, 3, Sample(3), () => { }, out _), "only approved scope stops rendering");
        Renew(first);
        Check(first.TryRender(roots, 3, Sample(3), () => { }, out _), "saved state remains available after detach");
    }
}
