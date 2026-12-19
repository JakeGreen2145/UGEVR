using System;
using System.IO;
using System.Threading;
using UnityEngine;
using Ugevr;

public sealed partial class AttachmentProbe
{
    partial void RunStoredReset(string[] context, string snapshot, AuthoringSelector selector,
        StoredAttachmentCli cli, GameObject replacement, GameObject[] roots, ref bool verified)
    {
        var host = new RebindingVisualAttachment(Thread.CurrentThread, snapshot, context[2], context[3],
            selector, 1, 1, 1, VisualSource.RightGrip, cli.Resolve);
        AuthoringHandle candidate;
        Require(host.InspectTarget(roots, out candidate) == AuthoringStatus.Unique &&
                host.ConfirmTarget(roots, candidate) == AuthoringStatus.Unique, "reset target approval");

        var discarded = new RigidPose(new Position(0, 0, 0), Orientation.Identity);
        var temporary = new RigidPose(new Position(-.5, .5, .125), Orientation.Identity);
        VisualAttachmentReset stale = null;
        Require(host.SetSessionOffset(roots, candidate, discarded) == AuthoringStatus.Complete &&
                host.PreviewReset(roots, out stale) == AuthoringStatus.Unique, "first reset preview");
        Require(host.SetSessionOffset(roots, candidate, temporary) == AuthoringStatus.Complete &&
                host.ConfirmReset(roots, stale) == AuthoringStatus.Stale, "stale reset preview accepted");

        var transform = replacement.transform;
        var originalPosition = transform.localPosition;
        var originalRotation = transform.localRotation;
        var source = new Position(.5, .5, -.125);
        var adjusted = StoredSample(5, source, Orientation.Identity);
        AuthoringStatus status;
        Require(host.TryRender(roots, 5, adjusted, delegate {
            Require(transform.position == new Vector3(0, 1, 0) &&
                Quaternion.Angle(transform.rotation, Quaternion.identity) < .1f, "temporary offset");
            Capture("reset-adjusted");
        }, out status) && status == AuthoringStatus.Unique, "temporary draw refused");
        Restored(transform, originalPosition, originalRotation, false);
        UnityEngine.Debug.Log("STORED reset stale preview refused");

        VisualAttachmentReset reset;
        Require(host.PreviewReset(roots, out reset) == AuthoringStatus.Unique &&
                ReferenceEquals(reset.Target, candidate) && reset.SessionOffset.Position.Y == .5 &&
                reset.SavedOffset.Position.Y == .25, "current reset preview");
        // Move the game pose between preview and confirmation. Neither reset nor cleanup owns this edit.
        var editedPosition = new Vector3(.25f, -.5f, 0);
        var editedRotation = Quaternion.identity;
        transform.localPosition = editedPosition;
        transform.localRotation = editedRotation;
        transform.hasChanged = false;
        Capture("reset-baseline");
        Require(host.ConfirmReset(roots, reset) == AuthoringStatus.Complete &&
                host.ConfirmReset(roots, reset) == AuthoringStatus.Stale, "reset confirmation");
        Restored(transform, editedPosition, editedRotation, false);
        Require(!host.TryRender(roots, 5, adjusted, delegate { throw new Exception("replayed reset frame"); },
                                out status) && status == AuthoringStatus.Unique, "reset reopened render frame");

        var calibrated = StoredSample(6, source, Orientation.Identity);
        Require(host.TryRender(roots, 6, calibrated, delegate {
            Require(transform.position == new Vector3(1, .75f, 0) &&
                Quaternion.Angle(transform.rotation, Quaternion.Euler(0, 0, 90)) < .1f, "saved calibration after reset");
            Capture("reset-saved");
        }, out status) && status == AuthoringStatus.Unique, "saved draw after reset refused");
        Restored(transform, editedPosition, editedRotation, false);
        Capture("reset-restored");

        var fault = new ApplicationException("reset draw fault");
        try
        {
            host.TryRender(roots, 7, StoredSample(7, source, Orientation.Identity), delegate { throw fault; }, out status);
            throw new Exception("reset draw fault was not raised");
        }
        catch (ApplicationException error) { Require(ReferenceEquals(fault, error), "reset fault identity"); }
        Restored(transform, editedPosition, editedRotation, false);
        Capture("reset-fault-restored");
        UnityEngine.Debug.Log("STORED reset saved pose and restoration");

        var current = cli.Resolve();
        var aim = cli.Run("load-calibration", "--source RightAim");
        Require(current == snapshot &&
            aim == File.ReadAllText(Path.Combine(directory, "other-calibration.yaml")).Replace("\r\n", "\n"),
            "reset changed the saved rule or personal calibration");
        File.WriteAllText(Path.Combine(directory, "reset-resolved.yaml"), current);
        File.WriteAllText(Path.Combine(directory, "reset-aim.yaml"), aim);
        UnityEngine.Debug.Log("STORED reset saved records unchanged");
        verified = true;
    }
}
