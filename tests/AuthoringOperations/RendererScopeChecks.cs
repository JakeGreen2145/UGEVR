using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using Mode = Ugevr.AuthoringRendererMode;
using Result = Ugevr.AuthoringRendererResult;

static class RendererScopeChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Rig") { Id = 100 };
        var mesh = new GameObject("Mesh") { Id = 101 };
        var skin = new GameObject("Skin") { Id = 102 };
        var renderer = new MeshRenderer { Id = 103, gameObject = mesh, Anchor = root.transform };
        var skinned = new SkinnedMeshRenderer { Id = 104, gameObject = skin };
        mesh.Attached.Add(renderer);
        mesh.Attached.Add(new Player { Id = 105 });
        skin.Attached.Add(skinned);
        root.transform.Children.Add(mesh);
        root.transform.Children.Add(skin);
        var roots = new[] { root };
        var meshSelector = new AuthoringSelector("Map", new[] { "Rig", "Mesh" }, typeof(MeshRenderer).AssemblyQualifiedName);
        var skinSelector = new AuthoringSelector("Map", new[] { "Rig", "Skin" }, typeof(SkinnedMeshRenderer).AssemblyQualifiedName);
        Check(browser.Resolve(roots, meshSelector, out var handle) == AuthoringStatus.Unique, "mesh selector");
        Check(browser.Resolve(roots, skinSelector, out var skinHandle) == AuthoringStatus.Unique, "skin selector");
        Action forbidden = () => throw new InvalidOperationException("unexpected draw");
        Check(new AuthoringRendererScope(handle).Render(browser, roots, handle, forbidden) == Result.Disabled &&
              renderer.VisibilityWrites == 0 && renderer.ShadowWrites == 0, "default does not edit");
        var mask = new AuthoringRendererScope(handle, Mode.Hidden);
        var shadow = new AuthoringRendererScope(handle, Mode.NoShadowCasting);
        Check(browser.Resolve(roots, meshSelector, out var otherHandle) == AuthoringStatus.Unique &&
              mask.Render(browser, roots, otherHandle, forbidden) == Result.InvalidSelection,
              "exact approved handle");
        Check(Task.Run(() => mask.Render(browser, roots, handle, forbidden)).GetAwaiter().GetResult() ==
              Result.InvalidSelection, "Unity thread required");

        var duplicate = new GameObject("Mesh") { Id = 106 };
        root.transform.Children.Add(duplicate);
        Check(mask.Render(browser, roots, handle, forbidden) == Result.InvalidSelection &&
              renderer.VisibilityWrites == 0, "duplicate structural path without second renderer");
        root.transform.Children.RemoveAt(2);

        var skinShadow = new AuthoringRendererScope(skinHandle, Mode.NoShadowCasting);
        Check(mask.Render(browser, roots, handle, () =>
        {
            Check(renderer.Hidden && renderer.enabled && renderer.Shadow == ShadowCastingMode.On &&
                  ReferenceEquals(renderer.Anchor, root.transform), "only selected visibility changed");
            Check(mask.Render(browser, roots, handle, forbidden) == Result.Overlap &&
                  shadow.Render(browser, roots, handle, forbidden) == Result.Overlap,
                  "same renderer same/different mode overlap");
            Check(skinShadow.Render(browser, roots, skinHandle, () =>
                Check(skinned.Shadow == ShadowCastingMode.Off && renderer.Hidden && !skinned.Hidden,
                      "independent renderer can be scoped")) == Result.Rendered, "other renderer allowed");
            Check(skinned.Shadow == ShadowCastingMode.On && renderer.Hidden, "inner renderer restored first");
        }) == Result.Rendered && !renderer.Hidden && renderer.VisibilityWrites == 2 &&
              renderer.ShadowWrites == 0 && Player.SideEffects == 0, "outer renderer restored, game getters unused");

        renderer.Shadow = ShadowCastingMode.ShadowsOnly;
        Check(shadow.Render(browser, roots, handle, forbidden) == Result.WouldRevealRenderer &&
              renderer.ShadowWrites == 0, "shadow suppression cannot reveal a shadows-only object");
        renderer.Shadow = ShadowCastingMode.Off;
        Check(shadow.Render(browser, roots, handle, () => renderer.Shadow = ShadowCastingMode.TwoSided) ==
              Result.Rendered && renderer.Shadow == ShadowCastingMode.TwoSided && renderer.ShadowWrites == 0,
              "unchanged property never owns restoration");

        var drawFailure = new ApplicationException("draw");
        try
        {
            shadow.Render(browser, roots, handle, () =>
            {
                renderer.Hidden = true; // A different writer controls the other property.
                throw drawFailure;
            });
            throw new Exception("draw error swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, drawFailure)) { }
        Check(renderer.Shadow == ShadowCastingMode.TwoSided && renderer.Hidden &&
              shadow.Render(browser, roots, handle, forbidden) == Result.Disabled,
              "draw fault restores only own property and retires scope");
        renderer.Hidden = false;

        var setterFailure = new ApplicationException("partial setter");
        renderer.VisibilitySetter = value => { if (value) throw setterFailure; };
        var partial = new AuthoringRendererScope(handle, Mode.Hidden);
        try
        {
            partial.Render(browser, roots, handle, forbidden);
            throw new Exception("setter error swallowed");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, setterFailure)) { }
        Check(!renderer.Hidden, "setter threw after writing, original restored");
        renderer.VisibilitySetter = null;

        var conflicted = new AuthoringRendererScope(handle, Mode.NoShadowCasting);
        try
        {
            conflicted.Render(browser, roots, handle, () =>
            {
                renderer.Shadow = ShadowCastingMode.On;
                throw drawFailure;
            });
            throw new Exception("conflict swallowed");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(ReferenceEquals(error.Operation, drawFailure) && error.Restoration != null &&
                  renderer.Shadow == ShadowCastingMode.On, "preserve draw and conflicting external state");
        }

        var failedRestore = new AuthoringRendererScope(handle, Mode.Hidden);
        renderer.VisibilitySetter = value => { if (!value) throw setterFailure; };
        try
        {
            failedRestore.Render(browser, roots, handle, () => throw drawFailure);
            throw new Exception("restore error swallowed");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(ReferenceEquals(error.Operation, drawFailure) && ReferenceEquals(error.Restoration, setterFailure),
                  "report both draw and restoration failures");
        }
        renderer.VisibilitySetter = null;

        var replacementRoot = new GameObject("Rig") { Id = 107, scene = new("Map", 2) };
        var replacementMesh = new GameObject("Mesh") { Id = 108, scene = replacementRoot.scene };
        var replacement = new MeshRenderer { Id = 109, gameObject = replacementMesh };
        replacementMesh.Attached.Add(replacement);
        replacementRoot.transform.Children.Add(replacementMesh);
        var nextRoots = new[] { replacementRoot };
        Check(mask.Render(browser, roots, handle, () => root.scene = new("Map", 3)) == Result.Rendered &&
              !renderer.Hidden && replacement.VisibilityWrites == 0, "scene transition restores only borrowed renderer");
        Check(mask.Render(browser, nextRoots, handle, forbidden) == Result.InvalidSelection,
              "old selector handle cannot scope replacement scene");
        Check(browser.Resolve(nextRoots, meshSelector, out var replacementHandle) == AuthoringStatus.Unique,
              "replacement explicitly selected");
        var next = new AuthoringRendererScope(replacementHandle, Mode.Hidden);
        try
        {
            next.Render(browser, nextRoots, replacementHandle, () => replacement.Dead = true);
            throw new Exception("destroyed renderer silently accepted");
        }
        catch (AuthoringRendererRestorationException error)
        {
            Check(error.Operation == null && replacement.VisibilityWrites == 1,
                  "destroyed renderer reported without a further write");
        }
        Console.WriteLine("Selected renderer and shadow scope checks passed");
    }
}
