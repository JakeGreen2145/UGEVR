using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;

static class VisualAttachmentResetChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        const string game = "steam:383870";
        string build = new('a', 64);
        string Snapshot(string leaf) => $"""
            schema_version: "1"
            game_id: "{game}"
            build_sha256: "{build}"
            scene_name: "Map"
            path_count: "2"
            path_0: "Root"
            path_1: "{leaf}"
            component_type: ""
            kind: "visual_attachment_snapshot"
            selector_revision: "1"
            selector_sha256: "{build}"
            rule_revision: "2"
            calibration_revision: "3"
            source: "RightGrip"
            offset_world: "0.5,0.25,0.125"
            rotation_xyzw: "0,0,0,1"
            """;
        var root = new GameObject("Root");
        GameObject Leaf(string name)
        {
            var leaf = new GameObject(name, root);
            leaf.Attached.Add(new MeshRenderer());
            return leaf;
        }
        var selected = Leaf("Selected");
        var other = Leaf("Other");
        var roots = new[] { root };
        string saved = Snapshot("Selected"), otherSaved = Snapshot("Other");
        string current = saved;
        RebindingVisualAttachment Enable(string name, string snapshot, Func<string> read) =>
            new(Thread.CurrentThread, snapshot, game, build, new AuthoringSelector("Map", new[] { "Root", name }),
                1, 2, 3, VisualSource.RightGrip, read);
        var owner = Enable("Selected", saved, () => current);
        var unrelated = Enable("Other", otherSaved, () => otherSaved);
        AuthoringHandle Bind(RebindingVisualAttachment host)
        {
            Check(host.InspectTarget(roots, out var candidate) == AuthoringStatus.Unique &&
                  host.ConfirmTarget(roots, candidate) == AuthoringStatus.Unique, "explicit live approval");
            return candidate;
        }

        var target = Bind(owner);
        var otherTarget = Bind(unrelated);
        var temporary = new RigidPose(new Position(1, 2, 3), new Orientation(0, 0, 1, 1));
        var edited = new RigidPose(new Position(4, 5, 6), Orientation.Identity);
        Check(owner.PreviewReset(roots, out var missing) == AuthoringStatus.Missing && missing == null,
            "no reset when already at saved calibration");
        Check(owner.SetSessionOffset(roots, otherTarget, temporary) == AuthoringStatus.Stale, "foreign target");
        Check(owner.SetSessionOffset(roots, target, temporary) == AuthoringStatus.Complete &&
              unrelated.SetSessionOffset(roots, otherTarget, edited) == AuthoringStatus.Complete,
              "independent session offsets");
        VisualAttachmentSample Sample(long frame) => new(VisualSource.RightGrip, frame,
            new RigidPose(new Position(10, 20, 30), Orientation.Identity), true);
        void Draw(RebindingVisualAttachment host, GameObject leaf, long frame, Vector3 expected)
        {
            var t = leaf.transform;
            var before = (t.localPosition, t.localRotation, t.hasChanged);
            Check(host.TryRender(roots, frame, Sample(frame),
                  () => Check(t.position == expected, "effective source-local pose"), out _), "render");
            Check(before == (t.localPosition, t.localRotation, t.hasChanged), "explicit render restores game state");
        }
        Draw(owner, selected, 1, new(11, 22, 33));

        Check(owner.PreviewReset(roots, out var stale) == AuthoringStatus.Unique &&
              ReferenceEquals(stale.Target, target) && stale.SessionOffset.Position.Y == 2 &&
              stale.SavedOffset.Position.Y == .25, "preview shows both offsets and selected target");
        Check(owner.SetSessionOffset(roots, target, edited) == AuthoringStatus.Complete &&
              owner.ConfirmReset(roots, stale) == AuthoringStatus.Stale, "later offset survives old approval");
        target = Bind(owner);
        Draw(owner, selected, 2, new(14, 25, 36));

        Check(owner.PreviewReset(roots, out var first) == AuthoringStatus.Unique, "first reset preview");
        Check(owner.PreviewReset(roots, out var reset) == AuthoringStatus.Unique &&
              owner.ConfirmReset(roots, first) == AuthoringStatus.Stale &&
              unrelated.ConfirmReset(roots, reset) == AuthoringStatus.Stale, "latest exact owner preview only");
        Check(Task.Run(() => owner.ConfirmReset(roots, reset)).GetAwaiter().GetResult() == AuthoringStatus.WrongThread,
            "wrong-thread approval does not consume reset");
        selected.transform.localPosition = new Vector3(40, 50, 60);
        selected.transform.localRotation = new Quaternion(0, 1, 0, 0);
        selected.transform.hasChanged = false;
        var writes = selected.transform.Writes;
        var otherWrites = other.transform.Writes;
        Check(owner.ConfirmReset(roots, reset) == AuthoringStatus.Complete &&
              owner.ConfirmReset(roots, reset) == AuthoringStatus.Stale, "approved reset consumed once");
        Check(selected.transform.Writes == writes && other.transform.Writes == otherWrites &&
              current == saved && !selected.transform.hasChanged &&
              selected.transform.localPosition == new Vector3(40, 50, 60), "reset writes neither Unity nor saved records");
        Check(!owner.TryRender(roots, 2, Sample(2), () => throw new Exception("replayed frame"), out _),
            "reset does not reopen an admitted frame");
        Draw(owner, selected, 3, new(10.5f, 20.25f, 30.125f));
        Draw(unrelated, other, 3, new(14, 25, 36));

        Check(owner.SetSessionOffset(roots, target, temporary) == AuthoringStatus.Complete &&
              owner.PreviewReset(roots, out reset) == AuthoringStatus.Unique, "preview before detach");
        owner.Detach();
        Check(owner.ConfirmReset(roots, reset) == AuthoringStatus.Stale &&
              !owner.TryRender(roots, 4, Sample(4), () => throw new Exception("detached draw"), out _),
              "detach stops rendering and discards the pending reset");
        target = Bind(owner);
        Check(owner.PreviewReset(roots, out _) == AuthoringStatus.Missing, "detached offset is not revived");

        Check(owner.SetSessionOffset(roots, target, temporary) == AuthoringStatus.Complete &&
              owner.PreviewReset(roots, out reset) == AuthoringStatus.Unique, "preview before scene replacement");
        root.scene = new("Map", 2);
        Check(owner.ConfirmReset(roots, reset) == AuthoringStatus.Stale, "scene lifetime invalidates pending reset");
        target = Bind(owner);
        Check(owner.PreviewReset(roots, out _) == AuthoringStatus.Missing, "new approval starts at saved calibration");

        Check(owner.SetSessionOffset(roots, target, temporary) == AuthoringStatus.Complete &&
              owner.PreviewReset(roots, out reset) == AuthoringStatus.Unique, "preview before rule edit");
        current = saved.Replace("rule_revision: \"2\"", "rule_revision: \"4\"");
        Check(owner.ConfirmReset(roots, reset) == AuthoringStatus.Disabled && current != saved &&
              owner.InspectTarget(roots, out _) == AuthoringStatus.Disabled,
              "external saved write is preserved and retires the stale host");
        Console.WriteLine("Selected visual attachment reset checks passed");
    }
}
