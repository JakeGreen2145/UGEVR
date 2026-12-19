using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using S = Ugevr.AuthoringOperationStatus;

static class CameraViewChecks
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
        var camera = new Camera { Id = 57 };
        root.Attached.Add(camera);
        var selector = new AuthoringSelector("Map", new[] { "Rig" }, typeof(Camera).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out var target) == AuthoringStatus.Unique, "resolve the camera");
        var ops = new AuthoringOperations(browser, true);
        var ambiguous = new[] { root, new GameObject("Rig") };
        Check(ops.PreviewResetView(ambiguous, "author", target, 5).Validation == AuthoringStatus.Ambiguous,
              "a camera type cannot disambiguate the object path");
        Check(new AuthoringOperations(browser).PreviewResetView(roots, "author", target, 5).Status ==
              S.Unsupported, "default is disabled");

        AuthoringOperation Preview(long frame)
        {
            var preview = ops.PreviewResetView(roots, "author", target, frame);
            Check(preview.Status == S.Previewed, "preview");
            return preview.Command;
        }

        AuthoringOperation Approve(long frame)
        {
            var command = Preview(frame);
            Check(ops.Approve(command).Status == S.Queued, "exact approval");
            return command;
        }

        var view = Preview(5);
        Check(view.Signature == "void UnityEngine.Camera.ResetWorldToCameraMatrix()" &&
              !view.Reversible && view.Mask == null && camera.ViewResets == 0 &&
              ops.ExecuteLateUpdate(roots, view, 5).Status == S.NotApproved, "preview is irreversible and inert");
        Check(ops.Approve(view).Status == S.Queued, "author approves the preview");
        Check(ops.ExecuteLateUpdate(roots, view, 4).Status == S.TooEarly &&
              ops.ExecuteLateUpdate(roots, view, 5).Status == S.Applied &&
              ops.ExecuteLateUpdate(roots, view, 5).Status == S.Stale &&
              camera.ViewResets == 1 && !camera.CustomView && camera.Calls == 0 && camera.Sets == 0 &&
              ops.PreviewRestore(roots, view, 6).Status == S.Stale, "reset only the view exactly once");

        view = Approve(6);
        Check(ops.ExecuteLateUpdate(ambiguous, view, 6).Validation == AuthoringStatus.Ambiguous,
              "queued approval cannot cross structural ambiguity");
        view = Approve(7);
        var replacement = new Camera { Id = camera.Id };
        root.Attached[1] = replacement;
        Check(ops.ExecuteLateUpdate(roots, view, 7).Validation == AuthoringStatus.Stale &&
              replacement.ViewResets == 0 && camera.ViewResets == 1, "replacement with recycled ID is untouched");
        root.Attached[1] = camera;
        view = Approve(8);
        camera.Dead = true;
        Check(ops.ExecuteLateUpdate(roots, view, 8).Validation == AuthoringStatus.Destroyed &&
              camera.ViewResets == 1, "destroyed camera is untouched");
        camera.Dead = false;

        view = Approve(9);
        camera.FailEffect = true;
        camera.CustomView = true;
        Check(ops.ExecuteLateUpdate(roots, view, 9).Status == S.EffectUnknown &&
              ops.ExecuteLateUpdate(roots, view, 9).Status == S.Stale &&
              camera.ViewResets == 2 && !camera.CustomView, "throwing reset is consumed without automatic retry");
        Console.WriteLine("Approved camera view reset checks passed.");
    }
}
