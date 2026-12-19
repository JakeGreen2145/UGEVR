using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using Result = Ugevr.AuthoringRendererResult;

static class MaterialScopeChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Rig") { Id = 200 };
        var mesh = new GameObject("Mesh") { Id = 201 };
        var sibling = new GameObject("Other") { Id = 202 };
        var original = new Material { Id = 203, Marker = 10 };
        var alternate = new Material { Id = 204, Marker = 20 };
        var external = new Material { Id = 205, Marker = 30 };
        var renderer = new MeshRenderer { Id = 206, gameObject = mesh, Shared = new[] { original, original } };
        var other = new MeshRenderer { Id = 207, gameObject = sibling, Shared = new[] { original } };
        root.transform.Children.Add(mesh);
        root.transform.Children.Add(sibling);
        mesh.Attached.Add(renderer);
        sibling.Attached.Add(other);
        var roots = new[] { root };
        var type = typeof(MeshRenderer).AssemblyQualifiedName;
        var selector = new AuthoringSelector("Map", new[] { "Rig", "Mesh" }, type);
        var siblingSelector = new AuthoringSelector("Map", new[] { "Rig", "Other" }, type);
        Check(browser.Resolve(roots, selector, out var handle) == AuthoringStatus.Unique, "selected mesh");
        Check(browser.Resolve(roots, siblingSelector, out var otherHandle) == AuthoringStatus.Unique, "sibling");
        Action forbidden = () => throw new InvalidOperationException("unexpected draw");
        Check(new AuthoringMaterialScope(handle, 0, alternate).Render(browser, roots, handle, forbidden) ==
              Result.Disabled && renderer.MaterialReads == 0 && renderer.MaterialWrites == 0, "default reads and writes nothing");
        Check(new AuthoringMaterialScope(handle, 2, alternate, true).Render(browser, roots, handle, forbidden) ==
              Result.InvalidSlot && renderer.MaterialWrites == 0, "slot bounds");
        Check(new AuthoringMaterialScope(handle, 0, null, true).Render(browser, roots, handle, forbidden) ==
              Result.UnavailableMaterial && renderer.MaterialWrites == 0, "missing replacement");
        alternate.Dead = true;
        var scope = new AuthoringMaterialScope(handle, 0, alternate, explicitlyEnabled: true);
        Check(scope.Render(browser, roots, handle, forbidden) == Result.UnavailableMaterial &&
              renderer.MaterialWrites == 0, "destroyed replacement");
        alternate.Dead = false;
        Check(scope.Render(browser, roots, otherHandle, forbidden) == Result.InvalidSelection, "exact approval");
        var shadow = new AuthoringRendererScope(handle, AuthoringRendererMode.NoShadowCasting);
        var siblingScope = new AuthoringMaterialScope(otherHandle, 0, alternate, true);

        Check(scope.Render(browser, roots, handle, () =>
        {
            Check(ReferenceEquals(renderer.Shared[0], alternate) &&
                  ReferenceEquals(renderer.Shared[1], original) &&
                  ReferenceEquals(other.Shared[0], original), "only one renderer binding changes");
            Check(shadow.Render(browser, roots, handle, forbidden) == Result.Overlap &&
                  scope.Render(browser, roots, handle, forbidden) == Result.Overlap, "material owns the shared renderer lease");
            Check(siblingScope.Render(browser, roots, otherHandle, () =>
                  Check(ReferenceEquals(other.Shared[0], alternate), "separate renderer lease")) == Result.Rendered,
                  "different renderer can borrow independently");
            renderer.Shared[1] = external;
        }) == Result.Rendered && ReferenceEquals(renderer.Shared[0], original) &&
              ReferenceEquals(renderer.Shared[1], external) && renderer.MaterialWrites == 2 &&
              ReferenceEquals(other.Shared[0], original) && original.Marker == 10 && alternate.Marker == 20 &&
              external.Marker == 30, "restore only the borrowed slot and preserve shared assets");

        Check(shadow.Render(browser, roots, handle, () =>
            Check(scope.Render(browser, roots, handle, forbidden) == Result.Overlap,
                  "shadow lease excludes materials")) == Result.Rendered, "shared ownership on both routes");
        var unchanged = new AuthoringMaterialScope(handle, 0, original, true);
        Check(unchanged.Render(browser, roots, handle, () => renderer.Shared[0] = external) == Result.Rendered &&
              renderer.MaterialWrites == 2 && ReferenceEquals(renderer.Shared[0], external),
              "already-set scope does not take ownership");
        renderer.Shared[0] = original;

        var drawFault = new ApplicationException("draw fault");
        try
        {
            scope.Render(browser, roots, handle, () => throw drawFault);
            throw new InvalidOperationException("draw failure swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, drawFault)) { }
        Check(ReferenceEquals(renderer.Shared[0], original) && renderer.MaterialWrites == 4 &&
              scope.Render(browser, roots, handle, forbidden) == Result.Disabled, "restore after failed draw");

        var setterFault = new ApplicationException("setter fault after assignment");
        renderer.MaterialSetter = value => { if (ReferenceEquals(value[0], alternate)) throw setterFault; };
        var setterScope = new AuthoringMaterialScope(handle, 0, alternate, true);
        try
        {
            setterScope.Render(browser, roots, handle, forbidden);
            throw new InvalidOperationException("setter failure swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, setterFault)) { }
        Check(ReferenceEquals(renderer.Shared[0], original) && renderer.MaterialWrites == 6,
              "restore after partial assignment");
        renderer.MaterialSetter = null;

        var conflictScope = new AuthoringMaterialScope(handle, 0, alternate, true);
        try
        {
            conflictScope.Render(browser, roots, handle, () =>
            {
                renderer.Shared[0] = external;
                throw drawFault;
            });
            throw new InvalidOperationException("conflicting selected slot accepted");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(ReferenceEquals(error.Operation, drawFault) && error.Restoration != null &&
                  ReferenceEquals(renderer.Shared[0], external) && renderer.MaterialWrites == 7,
                  "preserve third-party selected slot and original failure");
        }

        var resized = new[] { alternate };
        var layoutScope = new AuthoringMaterialScope(handle, 0, alternate, true);
        try
        {
            layoutScope.Render(browser, roots, handle, () => renderer.Shared = resized);
            throw new InvalidOperationException("incompatible slot layout accepted");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(error.Operation == null && ReferenceEquals(renderer.Shared, resized) &&
                  renderer.MaterialWrites == 8, "leave resized material list untouched");
        }

        renderer.Shared = new[] { original };
        var destroyed = new AuthoringMaterialScope(handle, 0, alternate, true);
        try
        {
            destroyed.Render(browser, roots, handle, () => original.Dead = true);
            throw new InvalidOperationException("destroyed baseline silently restored");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(error.Operation == null && ReferenceEquals(renderer.Shared[0], alternate) &&
                  renderer.MaterialWrites == 9, "destroyed original is not rebound");
        }
        CheckPinnedApproval(browser, roots, handle, renderer, alternate, external, forbidden);
        Console.WriteLine("Selected material scope checks passed");
    }

    static void CheckPinnedApproval(AuthoringBrowser browser, GameObject[] roots, AuthoringHandle handle,
        MeshRenderer renderer, Material replacement, Material external, Action forbidden)
    {
        renderer.Shared = new Material[] { null, external };
        int writes = renderer.MaterialWrites;
        var scope = new AuthoringMaterialScope(handle, 0, replacement, 2, null, explicitlyEnabled: true);
        var disabled = new AuthoringMaterialScope(handle, 0, replacement, 2, null);
        int reads = renderer.MaterialReads;
        Check(disabled.Render(browser, roots, handle, forbidden) == Result.Disabled &&
              renderer.MaterialReads == reads, "pinned approval is opt-in");

        renderer.Shared[0] = replacement;
        Check(scope.Render(browser, roots, handle, forbidden) == Result.StaleMaterialApproval,
              "an external assignment of the replacement is still stale");
        renderer.Shared = new Material[] { null };
        Check(scope.Render(browser, roots, handle, forbidden) == Result.StaleMaterialApproval,
              "a layout change at the same valid index is stale");
        renderer.Shared = new[] { new Material { Dead = true }, external };
        Check(scope.Render(browser, roots, handle, forbidden) == Result.StaleMaterialApproval &&
              renderer.MaterialWrites == writes, "stale approvals never draw or write");

        renderer.Shared[0] = null;
        Check(scope.Render(browser, roots, handle, () =>
        {
            Check(ReferenceEquals(renderer.Shared[0], replacement), "approved empty slot was borrowed");
            renderer.Shared[1] = replacement;
        }) == Result.Rendered && ReferenceEquals(renderer.Shared[0], null) &&
              ReferenceEquals(renderer.Shared[1], replacement) && renderer.MaterialWrites == writes + 2,
              "restore the approved empty slot and preserve an unrelated edit");
    }
}
