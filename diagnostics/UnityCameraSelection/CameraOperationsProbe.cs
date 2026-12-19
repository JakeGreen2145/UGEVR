using System;
using Ugevr;
using UnityEngine;
using Status = Ugevr.AuthoringOperationStatus;

public sealed class CameraOperationsProbe : MonoBehaviour
{
    const string Owner = "controlled-camera";
    Camera target;
    GameObject[] roots;
    AuthoringOperations operations;
    AuthoringHandle handle;
    AuthoringOperation pending, edit;
    Matrix4x4 original, custom;
    int stage;
    bool finished;

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public void Begin(Camera disposable, AuthoringBrowser browser)
    {
        Check(Type.GetType("Mono.Runtime") != null, "Mono owner");
        target = disposable;
        roots = new[] { target.gameObject };
        var selector = new AuthoringSelector("Selection", new[] { "ApprovedCamera" }, typeof(Camera).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out handle) == AuthoringStatus.Unique, "camera handle");
        operations = new AuthoringOperations(browser, true);
        target.cullingMask = 5;
        target.aspect = 4f/3;
        target.fieldOfView = 60;
        original = target.projectionMatrix;
        custom = original;
        custom.m02 = .375f;
        target.projectionMatrix = custom;
        Check(original.m02 == 0 && target.projectionMatrix == custom, "custom projection");
        Debug.Log("OP begin mask=5 custom=0.375");
    }

    void Queue(int frame)
    {
        var mask = target.cullingMask;
        var projection = target.projectionMatrix;
        long next = frame + 1L;
        AuthoringOperationResult preview;
        if (stage == 4) preview = operations.PreviewResetProjection(roots, Owner, handle, next);
        else if (stage % 2 == 1) preview = operations.PreviewRestore(roots, edit, next);
        else preview = operations.PreviewMask(roots, Owner, handle, stage == 0 ? 17 : 33, next);
        Check(preview.Status == Status.Previewed, "preview " + preview.Status);
        pending = preview.Command;
        Check(pending.Frame == next && pending.Owner == Owner && pending.Target == handle &&
              pending.Reversible == (stage == 0 || stage == 2), "preview identity");
        Check(operations.ExecuteLateUpdate(roots, pending, frame).Status == Status.NotApproved, "unapproved");
        Check(operations.Approve(pending).Status == Status.Queued &&
              operations.Approve(pending).Status == Status.Duplicate, "approval");
        Check(operations.ExecuteLateUpdate(roots, pending, frame).Status == Status.TooEarly, "early");
        Check(target.cullingMask == mask && target.projectionMatrix == projection, "premature mutation");
        Debug.Log("OP queued " + frame + " " + pending.Kind + " for=" + next + " NotApproved Duplicate TooEarly");
    }

    void LateUpdate()
    {
        if (finished || operations == null) return;
        try
        {
            int frame = Time.frameCount;
            if (pending != null)
            {
                Check(frame == pending.Frame, "missed frame");
                if (stage == 3) target.cullingMask = 65; // Simulate an unrelated writer after approval.
                int before = target.cullingMask;
                Check(target.projectionMatrix == custom, "premature reset");
                var result = operations.ExecuteLateUpdate(roots, pending, frame);
                var firstMask = target.cullingMask;
                var firstProjection = target.projectionMatrix;
                Check(operations.ExecuteLateUpdate(roots, pending, frame).Status == Status.Stale &&
                      target.cullingMask == firstMask && target.projectionMatrix == firstProjection, "replayed");
                var expected = stage == 1 ? Status.Restored : stage == 3 ? Status.ExternalChange : Status.Applied;
                Check(result.Status == expected && result.Command == pending, "operation " + result.Status);
                Check(firstMask == new[] {17, 5, 33, 65, 65}[stage], "mask");
                Check(firstProjection == (stage == 4 ? original : custom), "projection");
                if (stage == 0 || stage == 2) edit = pending;
                if (stage == 3) Check(operations.PreviewRestore(roots, edit, frame + 1).Status == Status.Stale,
                                      "competing change still owned");
                Debug.Log("OP executed " + frame + " " + result.Status + " " + before + " " + firstMask +
                          " original=" + (firstProjection == original) + " repeat=Stale");
                if (++stage == 5)
                {
                    finished = true;
                    Debug.Log("OP exit 0");
                    Application.Quit(0);
                    return;
                }
            }
            Queue(frame);
        }
        catch (Exception e)
        {
            finished = true;
            Debug.LogException(e);
            Debug.Log("OP exit 1");
            Application.Quit(1);
        }
    }
}
