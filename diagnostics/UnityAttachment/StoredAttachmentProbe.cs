using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Ugevr;

public sealed partial class AttachmentProbe
{
    partial void RunStored(ref bool handled)
    {
        var args = Environment.GetCommandLineArgs();
        bool legacy = Array.IndexOf(args, "--stored-attachment-v1") >= 0;
        bool reset = Array.IndexOf(args, "--stored-attachment-v2") >= 0;
        if (!legacy && !reset) return;
        Require(!(legacy && reset), "select one stored attachment mode");
        handled = true;
        directory = Path.GetDirectoryName(Application.consoleLogPath);
        var context = File.ReadAllLines(Path.Combine(directory, "stored-context.txt"));
        Require(context.Length >= 7 && context[2] == "assigned:528155be-155d-4a9e-8ef6-61ebdb6cdadd",
            "stored context");
        using (var assembly = File.OpenRead(typeof(AttachmentProbe).Assembly.Location))
        using (var sha = SHA256.Create())
            Require(BitConverter.ToString(sha.ComputeHash(assembly)).Replace("-", "").ToLowerInvariant() ==
                context[3], "running assembly identity");
        var cli = new StoredAttachmentCli(context);
        var snapshot = File.ReadAllText(Path.Combine(directory, "resolved.yaml")).Replace("\r\n", "\n");
        var selector = new AuthoringSelector("Attachment", new[] { "Approved", "Marker" });
        Func<StoredVisualAttachment> enable = delegate {
            return new StoredVisualAttachment(Thread.CurrentThread, snapshot, context[2], context[3], selector,
                1, 1, 1, VisualSource.RightGrip, cli.Resolve);
        };
        var host = enable();
        PrepareCamera();

        var root = new GameObject("Approved");
        root.transform.position = new Vector3(.5f, 0, 0);
        var obj = Leaf(root);
        var t = obj.transform;
        var saved = t.localPosition;
        var rotation = t.localRotation;
        var roots = new[] { root };
        AuthoringHandle target;
        Require(host.ResolveTarget(roots, out target) == AuthoringStatus.Unique, "stored target");
        t.hasChanged = true;
        Capture("before");
        var first = StoredSample(1, new Position(-2, -1.25, -.125), Orientation.Identity);
        var second = StoredSample(2, new Position(1.75, 1, -.125), new Orientation(0, 0, 1, 1));
        Action forbidden = delegate { throw new Exception("unexpected draw"); };

        Require(host.TryRender(roots, target, 1, first, delegate {
            Require(t.position == new Vector3(-1.5f, -1, 0) &&
                Quaternion.Angle(t.rotation, Quaternion.Euler(0, 0, 90)) < .1f, "first calibrated pose");
            Capture("during0");
        }), "first draw");
        Restored(t, saved, rotation, true);
        Capture("after0");
        Require(!host.TryRender(roots, target, 1, first, forbidden) &&
            !host.TryRender(roots, target, 2, first, forbidden), "duplicate or stale frame accepted");
        Require(host.TryRender(roots, target, 2, second, delegate {
            Require(t.position == new Vector3(1.5f, 1.5f, 0) &&
                Quaternion.Angle(t.rotation, Quaternion.Euler(0, 0, 180)) < .1f, "second calibrated pose");
            Capture("during1");
        }), "second draw");
        Restored(t, saved, rotation, true);
        Capture("after1");

        t.hasChanged = false;
        var third = StoredSample(3, new Position(10, 20, 30), new Orientation(0, 1, 0, 1));
        Require(host.TryRender(roots, target, 3, third, delegate {
            Require(t.position == new Vector3(10.125f, 20.25f, 29.5f) &&
                Quaternion.Angle(t.rotation, new Quaternion(.5f, .5f, .5f, .5f)) < .1f, "3D composition");
        }), "third draw");
        Restored(t, saved, rotation, false);
        UnityEngine.Debug.Log("STORED poses and frame refusals");

        var duplicate = Leaf(root);
        AuthoringHandle candidate;
        var fourth = StoredSample(4, first.WorldPose.Position, first.WorldPose.Rotation);
        Require(host.ResolveTarget(roots, out candidate) == AuthoringStatus.Ambiguous &&
            !host.TryRender(roots, target, 4, fourth, forbidden), "duplicate target accepted");
        duplicate.name = "RetiredDuplicate";
        duplicate.SetActive(false);
        var retiredScene = SceneManager.CreateScene("RetiredAttachment");
        SceneManager.MoveGameObjectToScene(root, retiredScene);
        root.SetActive(false);
        Require(!host.TryRender(roots, target, 4, fourth, forbidden), "moved scene accepted");
        var replacementRoot = new GameObject("Approved");
        replacementRoot.transform.position = new Vector3(.5f, 0, 0);
        var replacement = Leaf(replacementRoot);
        replacement.transform.hasChanged = false;
        roots = new[] { replacementRoot };
        Require(!host.TryRender(roots, target, 4, fourth, forbidden) &&
            host.ResolveTarget(roots, out candidate) == AuthoringStatus.Unique, "replacement approval");
        var fault = new ApplicationException("draw fault");
        try
        {
            host.TryRender(roots, candidate, 4, fourth, delegate { throw fault; });
            throw new Exception("replacement draw failed to run");
        }
        catch (ApplicationException error) { Require(ReferenceEquals(fault, error), "draw error identity"); }
        Restored(replacement.transform, saved, rotation, false);
        Capture("replacement");
        UnityEngine.Debug.Log("STORED scene replacement and draw restoration");

        if (reset)
        {
            bool verified = false;
            RunStoredReset(context, snapshot, selector, cli, replacement, roots, ref verified);
            Require(verified, "reset fixture missing");
            saved = replacement.transform.localPosition;
            rotation = replacement.transform.localRotation;
        }

        var revoked = enable();
        var modified = enable();
        Require(revoked.ResolveTarget(roots, out target) == AuthoringStatus.Unique &&
            modified.ResolveTarget(roots, out candidate) == AuthoringStatus.Unique, "review replacement");
        cli.Run("save", "--expected-revision 1 --source LeftGrip");
        Require(!modified.TryRender(roots, candidate, 4, fourth, forbidden), "modified rule accepted");
        cli.Run("remove", "--expected-revision 2");
        Require(!revoked.TryRender(roots, target, 4, fourth, forbidden), "removed rule accepted");
        Restored(replacement.transform, saved, rotation, false);
        UnityEngine.Debug.Log("STORED modified and removed rules refused");
    }

    partial void RunStoredReset(string[] context, string snapshot, AuthoringSelector selector,
        StoredAttachmentCli cli, GameObject replacement, GameObject[] roots, ref bool verified);

    static VisualAttachmentSample StoredSample(long frame, Position position, Orientation rotation)
    {
        return new VisualAttachmentSample(VisualSource.RightGrip, frame, new RigidPose(position, rotation), true);
    }
}
