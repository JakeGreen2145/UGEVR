using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

static class PhaseTransformChecks
{
    // Stand-in for the cooperative fixture's collider center reader. Its
    // position comes from the actual collider child transform.
    sealed class FixtureCollider : Component
    {
        internal Vector3 Center => gameObject.transform.position;
    }

    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    static bool Near(Vector3 value, float x, float y, float z) =>
        MathF.Abs(value.x - x) < .0001f && MathF.Abs(value.y - y) < .0001f && MathF.Abs(value.z - z) < .0001f;

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Fixture");
        root.transform.LocalPosition = new(10, 20, 30);
        var sibling = new GameObject("Other", root);
        var prop = new GameObject("Prop", root);
        prop.transform.LocalPosition = new(1, 2, 3);
        var muzzle = new GameObject("Muzzle", prop);
        muzzle.transform.LocalPosition = new(0, 0, 2);
        var collider = new GameObject("Collider", prop);
        collider.transform.LocalPosition = new(1, 0, 0);
        var shape = new FixtureCollider { gameObject = collider };
        collider.Attached.Add(shape);
        var roots = new[] { root };
        var owner = new object();
        var scope = new AuthoringPhaseTransformScope(browser, owner, true);
        var selection = new AuthoringSelector("MountRoom", new[] { "Fixture", "Prop" });
        var borrowedPosition = new Vector3(4, 5, 6);
        float quarter = MathF.Sqrt(.5f);
        var borrowedRotation = new Quaternion(0, quarter, 0, quarter);
        var original = prop.transform.localPosition;
        var orientation = prop.transform.localRotation;
        Action forbidden = () => throw new InvalidOperationException("unexpected gameplay phase");
        Check(new AuthoringPhaseTransformScope(browser, owner).PreviewTarget(roots, selection, out _) == Disabled,
              "default is disabled");
        Check(scope.PreviewTarget(roots, new AuthoringSelector("MountRoom", new[] { "Fixture" }), out _) ==
              InvalidScope, "approved root is protected");
        Check(scope.PreviewTarget(roots, selection, out var previous) == Unique, "preview exact child target");
        Check(scope.PreviewTarget(roots, selection, out var approval) == Unique &&
              scope.ConfirmTarget(roots, previous) == Stale &&
              !scope.TryRunPhase(roots, owner, approval, 0, borrowedPosition, borrowedRotation, forbidden), "preview alone grants no writes");
        Check(scope.ConfirmTarget(roots, approval) == Unique &&
              scope.ConfirmTarget(roots, approval) == Stale, "exact one-use confirmation");
        Check(!scope.TryRunPhase(roots, new object(), approval, 0, borrowedPosition, borrowedRotation, forbidden) &&
              !Task.Run(() => scope.TryRunPhase(roots, owner, approval, 0, borrowedPosition, borrowedRotation, forbidden)).GetAwaiter().GetResult() &&
              prop.transform.PoseWrites == 0, "wrong owner and wrong thread perform no writes");
        Check(!scope.TryRunPhase(roots, owner, approval, 0, borrowedPosition, default, forbidden) &&
              prop.transform.PoseWrites == 0, "invalid local pose performs no writes");
        var peer = new AuthoringPhaseTransformScope(browser, owner, true);
        Check(peer.PreviewTarget(roots, selection, out var peerApproval) == Unique &&
              peer.ConfirmTarget(roots, peerApproval) == Unique, "independent approval of same target");

        Check(Near(muzzle.transform.position, 11, 22, 35) && Near(shape.Center, 12, 22, 33), "baseline receivers");
        int calls = 0;
        Check(scope.TryRunPhase(roots, owner, approval, 0, borrowedPosition, borrowedRotation, () =>
        {
            ++calls;
            Check(Near(muzzle.transform.position, 16, 25, 36) && Near(shape.Center, 14, 25, 35),
                  "muzzle and collider center observe the translated and rotated prop in the phase");
            Check(!scope.TryRunPhase(roots, owner, approval, 1, borrowedPosition, borrowedRotation, forbidden) && scope.Detach(roots) == Disabled,
                  "synchronous phase cannot be entered or detached recursively");
            Check(!peer.TryRunPhase(roots, owner, peerApproval, 0, borrowedPosition, borrowedRotation, forbidden),
                  "separate approval cannot overlap borrowed transform");
        }) && calls == 1 && prop.transform.localPosition == original && prop.transform.localRotation == orientation &&
              !prop.transform.hasChanged && Near(muzzle.transform.position, 11, 22, 35) &&
              Near(shape.Center, 12, 22, 33), "restore both receiver observations after consumption");
        Check(!scope.TryRunPhase(roots, owner, approval, 0, borrowedPosition, borrowedRotation, forbidden), "step watermark rejects repeats");

        var scale = new Vector3(2, 3, 4);
        Check(!prop.transform.hasChanged &&
              scope.TryRunPhase(roots, owner, approval, 1, borrowedPosition, borrowedRotation,
                  () => prop.transform.localScale = scale) &&
              prop.transform.localScale == scale && prop.transform.localPosition == original &&
              prop.transform.localRotation == orientation && prop.transform.hasChanged,
              "an initially clean target stays dirty when the receiver changes unowned scale");

        var fault = new ApplicationException("fixture receiver failed");
        try
        {
            scope.TryRunPhase(roots, owner, approval, 2, borrowedPosition, borrowedRotation, () => throw fault);
            throw new InvalidOperationException("receiver fault was swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, fault)) { }
        Check(prop.transform.localPosition == original && prop.transform.localRotation == orientation &&
              !scope.TryRunPhase(roots, owner, approval, 3, borrowedPosition, borrowedRotation, forbidden), "fault restores and clears approval");

        Check(scope.PreviewTarget(roots, selection, out approval) == Unique && scope.ConfirmTarget(roots, approval) == Unique,
              "renew after fault");
        var foreign = new Vector3(9, 8, 7);
        try
        {
            scope.TryRunPhase(roots, owner, approval, 3, borrowedPosition, borrowedRotation, () =>
            {
                prop.transform.localPosition = foreign;
                throw fault;
            });
            throw new InvalidOperationException("foreign pose was accepted");
        }
        catch (AuthoringPhaseRestorationException error)
        {
            Check(error.RestorationErrors.Count == 1 && error.RestorationErrors[0] is InvalidOperationException &&
                  ReferenceEquals(error.Operation, fault) && ReferenceEquals(error.InnerException, fault),
                  "retain receiver fault and ownership conflict");
        }
        Check(prop.transform.localPosition == foreign && prop.transform.localRotation == orientation &&
              prop.transform.hasChanged, "preserve foreign position and restore owned rotation");

        Check(scope.PreviewTarget(roots, selection, out approval) == Unique && scope.ConfirmTarget(roots, approval) == Unique,
              "fresh approval after conflict");
        prop.name = "Retired";
        var replacement = new GameObject("Prop", root);
        Check(!scope.TryRunPhase(roots, owner, approval, 4, borrowedPosition, borrowedRotation, forbidden) && replacement.transform.PoseWrites == 0 &&
              scope.Detach(roots) == Complete && root.transform.PoseWrites == 0 && sibling.transform.PoseWrites == 0,
              "replacement, protected root and unrelated object untouched");
        Check(scope.PreviewTarget(roots, selection, out approval) == Unique && scope.ConfirmTarget(roots, approval) == Unique,
              "approve replacement for parent-change fixture");
        try
        {
            scope.TryRunPhase(roots, owner, approval, 4, borrowedPosition, borrowedRotation,
                () => replacement.transform.Reparent(sibling.transform));
            throw new InvalidOperationException("reparented scope cleaned up into a different coordinate system");
        }
        catch (AuthoringPhaseRestorationException error)
        {
            Check(error.Operation == null && error.RestorationErrors.Count == 1 &&
                  ReferenceEquals(error.InnerException, error.RestorationErrors[0]) &&
                  ReferenceEquals(replacement.transform.parent, sibling.transform) &&
                  replacement.transform.localPosition == borrowedPosition && replacement.transform.PoseWrites == 2 &&
                  replacement.transform.hasChanged, "parent change preserves the new hierarchy and makes no cleanup writes");
        }
        Check(!scope.TryRunPhase(roots, owner, approval, 5, borrowedPosition, borrowedRotation, forbidden),
              "parent conflict clears approval");
        Console.WriteLine("Cooperative phase transform and independent receiver checks passed.");
    }
}
