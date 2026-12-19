using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using S = Ugevr.AuthoringOperationStatus;

static class CameraDepthChecks
{
    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Rig");
        var roots = new[] { root };
        var camera = new Camera { gameObject = root, Id = 80, DepthValue = -2 };
        root.Attached.Add(camera);
        var selector = new AuthoringSelector("Map", new[] { "Rig" }, typeof(Camera).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out var target) == AuthoringStatus.Unique, "camera selection");
        Check(browser.Resolve(roots, selector, out var duplicateHandle) == AuthoringStatus.Unique, "new handle");
        var operations = new AuthoringOperations(browser, true);
        const string owner = "depth author";

        AuthoringCameraInfo Inspect()
        {
            Check(browser.InspectCamera(roots, target, out var info) == AuthoringStatus.Complete,
                  "inspect exact target");
            return info;
        }
        AuthoringOperationResult Run(AuthoringOperation command) =>
            operations.ExecuteLateUpdate(roots, command, command.Frame);
        AuthoringOperation Queue(AuthoringOperationResult preview)
        {
            Check(preview.Status == S.Previewed, "preview");
            Check(operations.Approve(preview.Command).Status == S.Queued, "explicit approval");
            return preview.Command;
        }

        var baseline = Inspect();
        Check(operations.PreviewDepth(roots, owner, duplicateHandle, baseline, 4, 10).Status == S.InvalidRequest,
              "an observation cannot transfer to a separately resolved handle");
        Check(operations.PreviewDepth(roots, owner, target, null, 4, 10).Status == S.InvalidRequest,
              "missing inspection");
        foreach (var invalid in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            Check(operations.PreviewDepth(roots, owner, target, baseline, invalid, 10).Status == S.InvalidRequest,
                  "nonfinite requested value");
            camera.DepthValue = invalid;
            Check(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 10).Status == S.InvalidRequest,
                  "nonfinite inspected baseline");
        }
        camera.DepthValue = -2;
        int reads = camera.DepthGets;
        var preview = operations.PreviewDepth(roots, owner, target, baseline, 4, 10);
        var edit = preview.Command;
        Check(edit.Reversible && edit.Depth == 4 && edit.ExpectedDepth == -2 && edit.Mask == null &&
              edit.Signature == "UnityEngine.Camera.depth = System.Single" &&
              Run(edit).Status == S.NotApproved && camera.DepthGets == reads && camera.DepthSets == 0,
              "preview displays exact old and new values without reading or writing depth");
        Queue(preview);
        Check(operations.Approve(edit).Status == S.Duplicate, "no duplicate approvals");
        camera.DepthValue = 8;
        Check(Run(edit).Status == S.ExternalChange && Run(edit).Status == S.Stale &&
              camera.DepthValue == 8 && camera.DepthSets == 0, "game change after inspection defeats approval");

        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 11));
        var replacement = new Camera { gameObject = root, Id = camera.Id, DepthValue = 8 };
        root.Attached[1] = replacement;
        Check(Run(edit).Validation == AuthoringStatus.Stale && replacement.DepthSets == 0,
              "replacement with recycled identity is untouched");
        root.Attached[1] = camera;

        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 12));
        Check(operations.ExecuteLateUpdate(new[] { root, new GameObject("Rig") }, edit, 12).Validation ==
              AuthoringStatus.Ambiguous && camera.DepthSets == 0, "ambiguous owner cannot be edited");
        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 8, 13));
        Check(Run(edit).Status == S.Unchanged && operations.PreviewRestore(roots, edit, 14).Status == S.Stale &&
              camera.DepthSets == 0, "equal depth takes no ownership");

        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 14));
        Check(Run(edit).Status == S.Applied && Run(edit).Status == S.Stale &&
              camera.DepthValue == 4 && camera.DepthSets == 1, "exact depth change executes once");
        var restorePreview = operations.PreviewRestore(roots, edit, 15);
        var restore = restorePreview.Command;
        Check(restore.Kind == AuthoringOperationKind.RestoreDepth && restore.Depth == 8 &&
              restore.ExpectedDepth == 4 && Run(restore).Status == S.NotApproved,
              "restore is a separate approval with the opposite values");
        Queue(restorePreview);
        camera.Value = 71;
        camera.orthographic = true;
        camera.enabled = false;
        Check(Run(restore).Status == S.Restored && Run(restore).Status == S.Stale &&
              camera.DepthValue == 8 && camera.DepthSets == 2 && camera.Value == 71 &&
              camera.orthographic && !camera.enabled && camera.Calls == 0 && camera.ViewResets == 0 &&
              camera.Sets == 0, "restore only edits depth, preserving other game changes");

        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 16));
        Check(Run(edit).Status == S.Applied, "edit again");
        restore = Queue(operations.PreviewRestore(roots, edit, 17));
        camera.DepthValue = 9;
        Check(Run(restore).Status == S.ExternalChange && camera.DepthValue == 9 && camera.DepthSets == 3 &&
              operations.PreviewRestore(roots, edit, 18).Status == S.Stale,
              "external depth edits retire restoration ownership");

        camera.IgnoreDepthWrite = true;
        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 18));
        Check(Run(edit).Status == S.EffectUnknown && camera.DepthValue == 9 &&
              operations.PreviewRestore(roots, edit, 19).Status == S.Stale, "unconfirmed setter grants no ownership");
        camera.IgnoreDepthWrite = false;
        edit = Queue(operations.PreviewDepth(roots, owner, target, Inspect(), 4, 19));
        Check(Run(edit).Status == S.Applied, "edit before destruction");
        restore = Queue(operations.PreviewRestore(roots, edit, 20));
        camera.Dead = true;
        Check(Run(restore).Validation == AuthoringStatus.Destroyed && camera.DepthSets == 5,
              "destroyed camera refuses restore");
        camera.Dead = false;
        Check(operations.PreviewRestore(roots, edit, 21).Status == S.Stale,
              "reviving a wrapper cannot revive restore ownership");
        Console.WriteLine("Approved camera depth edit and restoration checks passed.");
    }
}
