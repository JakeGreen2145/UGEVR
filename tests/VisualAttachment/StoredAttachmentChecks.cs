using System;
using System.IO;
using System.Threading;
using Ugevr;
using UnityEngine;

static class StoredAttachmentChecks
{
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    public static void Run(string directory)
    {
        var context = File.ReadAllLines(Path.Combine(directory, "stored-context.txt"));
        var cli = new StoredAttachmentCli(context);
        var snapshot = File.ReadAllText(Path.Combine(directory, "resolved.yaml")).Replace("\r\n", "\n");
        var selector = new AuthoringSelector("Attachment", new[] { "Approved", "Marker" });
        StoredVisualAttachment Enable(string input, string build, VisualSource source, long ruleRevision)
        {
            return new StoredVisualAttachment(Thread.CurrentThread, input, context[2], build, selector,
                1, ruleRevision, 1, source, cli.Resolve);
        }

        void Invalid(string input, string build, VisualSource source, long revision)
        {
            try { Enable(input, build, source, revision); }
            catch (FormatException) { return; }
            throw new Exception("accepted inappropriate snapshot");
        }
        var source = VisualSource.RightGrip;
        Invalid(snapshot, new string('a', 64), source, 1);
        Invalid(snapshot, context[3], VisualSource.RightAim, 1);
        Invalid(snapshot, context[3], source, 2);
        Invalid(snapshot.Replace("\"Marker\"", "\"Other\""), context[3], source, 1);
        Invalid(snapshot + "source: \"RightGrip\"\n", context[3], source, 1);
        Invalid(snapshot.Replace("0.5,0.25,0.125", "0.5,NaN,0.125"), context[3], source, 1);

        var host = Enable(snapshot, context[3], source, 1);
        var root = new GameObject("Approved") { scene = new("Attachment", 10) };
        var leaf = new GameObject("Marker", root) { scene = root.scene };
        leaf.Attached.Add(new MeshRenderer());
        var roots = new[] { root };
        Check(host.ResolveTarget(roots, out var target) == AuthoringStatus.Unique, "stored target");
        var t = leaf.transform;
        var saved = (t.localPosition, t.localRotation, t.hasChanged);
        var pose = new RigidPose(new Position(10, 20, 30), new Orientation(0, 1, 0, 1));
        VisualAttachmentSample Sample(long frame) => new(source, frame, pose, true);
        Action forbidden = () => throw new Exception("unexpected draw");
        Check(!host.TryRender(roots, target, 0, new(VisualSource.RightAim, 0, pose, true), forbidden),
              "wrong source");
        Check(host.TryRender(roots, target, 1, Sample(1), () =>
        {
            Check(t.position == new Vector3(10.125f, 20.25f, 29.5f), "three-axis offset");
            Check(t.rotation == new Quaternion(.5f, .5f, .5f, .5f), "noncommuting rotations");
            Check(!host.TryRender(roots, target, 2, Sample(2), forbidden), "reentrant render");
        }), "actual CLI snapshot draw");
        Check(saved == (t.localPosition, t.localRotation, t.hasChanged), "restore pose and flag");
        Check(!host.TryRender(roots, target, 1, Sample(1), forbidden) &&
              !host.TryRender(roots, target, 2, Sample(1), forbidden), "consumed or stale frame");

        var duplicate = new GameObject("Marker", root) { scene = root.scene };
        Check(!host.TryRender(roots, target, 2, Sample(2), forbidden), "duplicate");
        duplicate.name = "Retired";
        root.scene = leaf.scene = duplicate.scene = new("Attachment", 11);
        Check(!host.TryRender(roots, target, 2, Sample(2), forbidden) &&
              host.ResolveTarget(roots, out _) == AuthoringStatus.Unique, "scene lifetime invalidates approval");

        var replacementRoot = new GameObject("Approved") { scene = new("Attachment", 12) };
        var replacement = new GameObject("Marker", replacementRoot) { scene = replacementRoot.scene };
        replacement.Attached.Add(new MeshRenderer());
        var replacementRoots = new[] { replacementRoot };
        Check(!host.TryRender(replacementRoots, target, 2, Sample(2), forbidden), "replacement refused");
        Check(host.ResolveTarget(replacementRoots, out var fresh) == AuthoringStatus.Unique, "new approval");
        var fault = new Exception("draw failure");
        try
        {
            host.TryRender(replacementRoots, fresh, 2, Sample(2), () => throw fault);
            throw new Exception("approved replacement did not draw");
        }
        catch (Exception error) when (ReferenceEquals(error, fault)) { }
        var r = replacement.transform;
        Check(saved == (r.localPosition, r.localRotation, r.hasChanged) &&
              !host.TryRender(replacementRoots, fresh, 3, Sample(3), forbidden), "restored and retired");

        var reattachment = new RebindingVisualAttachment(Thread.CurrentThread, snapshot, context[2], context[3],
            selector, 1, 1, 1, source, cli.Resolve);
        Check(reattachment.InspectTarget(roots, out var firstOffer) == AuthoringStatus.Unique &&
              reattachment.ConfirmTarget(roots, firstOffer) == AuthoringStatus.Unique, "real rule confirmation");
        Check(!reattachment.TryRender(replacementRoots, 2, Sample(2), forbidden, out var sceneStatus) &&
              sceneStatus == AuthoringStatus.Stale, "real rule scene transition");
        Check(reattachment.InspectTarget(replacementRoots, out var nextOffer) == AuthoringStatus.Unique &&
              reattachment.ConfirmTarget(replacementRoots, nextOffer) == AuthoringStatus.Unique &&
              reattachment.TryRender(replacementRoots, 2, Sample(2), () =>
                  Check(r.position == new Vector3(10.125f, 20.25f, 29.5f), "real rule reattachment pose"),
                  out _), "real rule replacement draw");
        string otherCalibration = cli.Run("load-calibration", "--source RightAim");
        Check(reattachment.SetSessionOffset(replacementRoots, nextOffer,
                  new RigidPose(new Position(1, 2, 3), Orientation.Identity)) == AuthoringStatus.Complete &&
              reattachment.TryRender(replacementRoots, 3, Sample(3), () =>
                  Check(r.position == new Vector3(13, 22, 29), "temporary local pose"), out _) &&
              reattachment.PreviewReset(replacementRoots, out var reset) == AuthoringStatus.Unique &&
              reattachment.ConfirmReset(replacementRoots, reset) == AuthoringStatus.Complete,
              "reset temporary adjustment on actual saved rule");
        Check(cli.Resolve() == snapshot && cli.Run("load-calibration", "--source RightAim") == otherCalibration &&
              reattachment.TryRender(replacementRoots, 4, Sample(4), () =>
                  Check(r.position == new Vector3(10.125f, 20.25f, 29.5f), "saved pose after reset"), out _),
              "reset preserves saved rule and both personal calibration records");
        reattachment.Detach();
        Check(cli.Resolve() == snapshot && saved == (r.localPosition, r.localRotation, r.hasChanged),
              "detach preserves real saved rule and restored pose");
        Check(reattachment.InspectTarget(replacementRoots, out nextOffer) == AuthoringStatus.Unique &&
              reattachment.ConfirmTarget(replacementRoots, nextOffer) == AuthoringStatus.Unique, "reattach saved rule");

        var modified = Enable(snapshot, context[3], source, 1);
        var revoked = Enable(snapshot, context[3], source, 1);
        Check(modified.ResolveTarget(replacementRoots, out var modifiedTarget) == AuthoringStatus.Unique, "modified target");
        Check(revoked.ResolveTarget(replacementRoots, out var revokedTarget) == AuthoringStatus.Unique, "revoked target");
        int writes = r.Writes;
        foreach (string name in new[] { StoredAttachmentCli.EntryPoint, "UGEVR.Controller.deps.json" })
        {
            var pinned = Enable(snapshot, context[3], source, 1);
            Check(pinned.ResolveTarget(replacementRoots, out var approved) == AuthoringStatus.Unique, "pinned target");
            string file = Path.Combine(context[0], name);
            string backup = Path.Combine(directory, name);
            File.Move(file, backup);
            try
            {
                File.WriteAllText(file, "replacement");
                try
                {
                    pinned.TryRender(replacementRoots, approved, 1, Sample(1), forbidden);
                    throw new Exception("unexpected acceptance of replacement controller file");
                }
                catch (InvalidDataException error)
                {
                    Check(error.Message == "Controller deployment hash mismatch: " + name && r.Writes == writes,
                          "replacement refused before launching the controller or applying the pose");
                }
            }
            finally { File.Move(backup, file, overwrite: true); }
        }
        cli.Run("save", "--expected-revision 1 --source LeftGrip");
        Check(!modified.TryRender(replacementRoots, modifiedTarget, 1, Sample(1), forbidden), "modified rule refused");
        cli.Run("remove", "--expected-revision 2");
        Check(!revoked.TryRender(replacementRoots, revokedTarget, 1, Sample(1), forbidden) &&
              r.Writes == writes, "removed rule made no writes");
        Check(!reattachment.TryRender(replacementRoots, 5, Sample(5), forbidden, out var removed) &&
              removed == AuthoringStatus.Disabled && r.Writes == writes, "saved removal retires live workflow");
        Console.WriteLine("Stored attachment checks passed with real controller snapshots");
    }
}
