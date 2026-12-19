using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using Result = Ugevr.AuthoringRendererResult;

static class MaterialSetScopeChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Rig") { Id = 700 };
        var roots = new[] { root };
        var shared = new Material { Id = 701, Marker = 10 };
        var replacement = new Material { Id = 702, Marker = 20 };
        var foreign = new Material { Id = 703, Marker = 30 };
        (Renderer Renderer, AuthoringHandle Handle) Add(string name, int id)
        {
            var node = new GameObject(name) { Id = id };
            root.transform.Children.Add(node);
            var renderer = new MeshRenderer { Id = id + 10, gameObject = node, Shared = new[] { shared, shared } };
            node.Attached.Add(renderer);
            Check(browser.Resolve(roots, new AuthoringSelector("Map", new[] { "Rig", name },
                typeof(MeshRenderer).AssemblyQualifiedName), out var handle) == AuthoringStatus.Unique,
                "resolve renderer " + name);
            return (renderer, handle);
        }
        var first = Add("First", 704);
        var second = Add("Second", 705);
        var unrelated = Add("Unrelated", 706);
        var approval = new[] { first.Handle, second.Handle };
        var bindings = new[]
        {
            new AuthoringMaterialBinding(first.Handle, 0, replacement, 2, shared),
            new AuthoringMaterialBinding(second.Handle, 1, replacement, 2, shared)
        };
        AuthoringMaterialSetScope Enabled() => new(bindings, true);
        var scope = Enabled();
        Action forbidden = () => throw new InvalidOperationException("unexpected material-set draw");
        Check(new AuthoringMaterialSetScope(bindings).Render(browser, roots, approval, forbidden) == Result.Disabled &&
              first.Renderer.MaterialReads == 0 && second.Renderer.MaterialReads == 0, "default does not read slots");
        Check(scope.Render(browser, roots, new[] { first.Handle, unrelated.Handle }, forbidden) ==
              Result.InvalidSelection && first.Renderer.MaterialWrites == 0, "wrong approval refuses every write");
        var duplicate = new AuthoringMaterialSetScope(new[] { bindings[0], bindings[0] }, true);
        Check(duplicate.Render(browser, roots, new[] { first.Handle, first.Handle }, forbidden) == Result.Overlap &&
              first.Renderer.MaterialWrites == 0, "same-renderer bindings cannot overlap");

        second.Renderer.Shared[1] = foreign;
        Check(scope.Render(browser, roots, approval, forbidden) == Result.StaleMaterialApproval &&
              first.Renderer.MaterialWrites == 0 && second.Renderer.MaterialWrites == 0, "stale later slot prevents all writes");
        second.Renderer.Shared[1] = shared;
        var shadow = new AuthoringRendererScope(second.Handle, AuthoringRendererMode.NoShadowCasting);
        Check(shadow.Render(browser, roots, second.Handle, () =>
            Check(scope.Render(browser, roots, approval, forbidden) == Result.Overlap &&
                  first.Renderer.MaterialWrites == 0, "later lease conflict prevents all writes")) == Result.Rendered,
            "shares existing renderer lease");

        Check(scope.Render(browser, roots, approval, () =>
        {
            Check(ReferenceEquals(first.Renderer.Shared[0], replacement) &&
                  ReferenceEquals(first.Renderer.Shared[1], shared) &&
                  ReferenceEquals(second.Renderer.Shared[0], shared) &&
                  ReferenceEquals(second.Renderer.Shared[1], replacement) &&
                  ReferenceEquals(unrelated.Renderer.Shared[0], shared), "draw sees both selected bindings only");
            first.Renderer.Shared[1] = foreign;
        }) == Result.Rendered &&
              ReferenceEquals(first.Renderer.Shared[0], shared) && ReferenceEquals(first.Renderer.Shared[1], foreign) &&
              ReferenceEquals(second.Renderer.Shared[1], shared) && unrelated.Renderer.MaterialWrites == 0 &&
              shared.Marker == 10 && replacement.Marker == 20 && foreign.Marker == 30,
              "restore only selected slots; preserve unrelated slot edits, renderer and assets");

        var setterFault = new ApplicationException("later renderer rejected assignment");
        second.Renderer.MaterialSetter = value => { if (ReferenceEquals(value[1], replacement)) throw setterFault; };
        try
        {
            Enabled().Render(browser, roots, approval, forbidden);
            throw new InvalidOperationException("partial setter failure swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, setterFault)) { }
        Check(ReferenceEquals(first.Renderer.Shared[0], shared) &&
              ReferenceEquals(second.Renderer.Shared[1], shared), "partial later setter restores both slots");
        second.Renderer.MaterialSetter = null;

        first.Renderer.MaterialSetter = value =>
        {
            if (ReferenceEquals(value[0], replacement)) second.Renderer.Shared[1] = foreign;
        };
        Check(Enabled().Render(browser, roots, approval, forbidden) == Result.StaleMaterialApproval &&
              ReferenceEquals(first.Renderer.Shared[0], shared) && ReferenceEquals(second.Renderer.Shared[1], foreign),
              "an intervening edit before assignment is preserved and the draw is skipped");
        first.Renderer.MaterialSetter = null;
        second.Renderer.Shared[1] = shared;

        var duplicateObject = new GameObject("First") { Id = 707 };
        second.Renderer.MaterialSetter = value =>
        {
            if (ReferenceEquals(value[1], replacement)) root.transform.Children.Add(duplicateObject);
        };
        Check(Enabled().Render(browser, roots, approval, forbidden) == Result.InvalidSelection &&
              ReferenceEquals(first.Renderer.Shared[0], shared) &&
              ReferenceEquals(first.Renderer.Shared[1], foreign) &&
              ReferenceEquals(second.Renderer.Shared[1], shared) && unrelated.Renderer.MaterialWrites == 0 &&
              shared.Marker == 10 && replacement.Marker == 20,
              "structural ambiguity after assignment skips the draw and restores only owned slots");
        second.Renderer.MaterialSetter = null;
        root.transform.Children.Remove(duplicateObject);

        var drawFault = new ApplicationException("draw fault");
        var conflictScope = Enabled();
        try
        {
            conflictScope.Render(browser, roots, approval, () =>
            {
                second.Renderer.Shared[1] = foreign;
                throw drawFault;
            });
            throw new InvalidOperationException("conflicting set restoration accepted");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(ReferenceEquals(error.Operation, drawFault) && error.Restoration != null,
                "draw and restoration failure are both reported");
        }
        Check(ReferenceEquals(first.Renderer.Shared[0], shared) &&
              ReferenceEquals(second.Renderer.Shared[1], foreign) &&
              conflictScope.Render(browser, roots, approval, forbidden) == Result.Disabled,
              "preserve intervening selected edit and retire failed scope");
        Console.WriteLine("Selected renderer-set material scope checks passed.");
    }
}
