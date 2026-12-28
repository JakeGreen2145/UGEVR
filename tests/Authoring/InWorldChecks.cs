using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

internal static class InWorldChecks
{
    static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    static RigidPose Pose(double x = 0, double y = 0, double z = 0) =>
        new(new Position(x, y, z), Orientation.Identity);

    static GameObject Mesh(string name, int id, float depth)
    {
        var obj = new GameObject(name) { Id = id };
        obj.Attached.Add(new MeshRenderer
        {
            gameObject = obj, Id = id + 100,
            bounds = new Bounds(new Vector3(-1, -1, depth), new Vector3(1, 1, depth + 1))
        });
        return obj;
    }

    internal static void Run()
    {
        Picking();
        GrabAndRestore();
        Console.WriteLine("In-world picker and gizmo checks passed");
    }

    static void Picking()
    {
        var near = Mesh("near", 9, 2);
        var tied = Mesh("tied", 3, 2);
        var distant = Mesh("distant", 5, 6);
        var player = Mesh("player", 1, 1);
        var helper = Mesh("helper", 2, 1);
        helper.hideFlags = HideFlags.HideInHierarchy;
        var roots = new[] { near, tied, distant, player, helper };
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var picker = new InWorldPicker(new[] { player });
        var forward = Pose();

        Check(picker.Pick(roots, forward, null, forward, 2, 1.5f, out _, out _) == Missing, "Protected and hidden hits are skipped within range.");
        Check(picker.Pick(roots, forward, null, forward, 2, 10, out var hit, out float distance) == Unique &&
            ReferenceEquals(hit, tied) && distance == 2, "Equal distance is decided by instance ID.");
        Array.Reverse(roots);
        Check(picker.Pick(roots, forward, null, forward, 2, 10, out hit, out _) == Unique &&
            ReferenceEquals(hit, tied), "Tie breaking is independent of traversal order.");
        Check(picker.Select(browser, roots, hit, out var selected) == Unique &&
            selected.Selector.Path[0] == "tied", "The hit resolves to the exact scene path.");
        Check(picker.Select(browser, new[] { tied, Mesh("tied", 10, 2) }, hit, out _) == Ambiguous,
            "Duplicate paths do not silently resolve to a different object.");
        var group = new GameObject("group");
        tied.transform.parent = group.transform;
        group.transform.Children.Add(tied);
        Check(picker.Select(browser, new[] { group }, tied, out selected) == Unique &&
            selected.Selector.Path[1] == "tied", "A nested hit is pinned to its approved root.");
        tied.name = "renamed";
        Check(browser.ValidateEditorHit(new[] { group }, selected) == Stale,
            "A renamed target invalidates its previous pinned path.");
        Check(picker.Pick(new GameObject[InWorldPicker.MaxRoots + 1], forward, null, forward, 2, 10, out _, out _) ==
            LimitExceeded, "An oversized root scope is refused.");

        var rect = new RectTransform { localPosition = new Vector3(0, 0, 3), rect = new Rect(-1, -1, 2, 2) };
        var panel = new GameObject("panel", rect) { Id = 12 };
        var canvas = new Canvas { gameObject = panel, Id = 13, renderMode = RenderMode.WorldSpace };
        panel.Attached.Add(canvas);
        var uiRoots = new[] { panel, distant };
        Check(picker.Pick(uiRoots, forward, null, forward, 2, 10, out hit, out distance) == Unique &&
            ReferenceEquals(hit, panel) && distance == 3, "A world canvas beats a farther mesh.");
        Check(picker.Pick(uiRoots, Pose(2), null, forward, 2, 10, out _, out _) == Missing,
            "A ray outside a canvas rectangle misses.");
        var camera = new Camera { gameObject = new GameObject("camera") };
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        rect.localPosition = new Vector3(50, 50, 0);
        Check(picker.Pick(uiRoots, Pose(0, 0, 1), camera, forward, 2, 10, out hit, out distance) == Unique &&
            ReferenceEquals(hit, panel) && distance == 1, "Screen overlay projects through the headset view.");
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = camera;
        rect.localPosition = new Vector3(0, 0, 1);
        Check(picker.Pick(uiRoots, forward, camera, forward, 2, 10, out hit, out distance) == Unique &&
            ReferenceEquals(hit, panel) && distance == 2, "Screen camera canvas uses its own projection.");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) picker.Pick(uiRoots, forward, camera, forward, 2, 10, out _, out _);
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "Steady-state hover queries allocate zero managed bytes.");
    }

    static void GrabAndRestore()
    {
        var gizmo = new InWorldGizmo();
        var anchor = Pose(10);
        var start = new StoredVisualAttachment.EditorOffset(InWorldAnchor.LeftHand, Pose(1), 1);
        var mesh = Mesh("prop", 1, 2);
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var roots = new[] { mesh };
        var picker = new InWorldPicker(Array.Empty<GameObject>());
        Check(picker.Select(browser, roots, mesh, out var selected) == Unique, "Prop resolves.");
        var stored = new StoredVisualAttachment.EditorMount();
        stored.Commit(selected, start);
        gizmo.Begin(start, anchor, Pose(12));
        gizmo.Update(InWorldTool.Translate, Pose(13), Pose(16), 1);
        Check(gizmo.Preview.Pose.Position.X == 2 && stored.Offset.Pose.Position.X == 1,
            "Translation follows controller motion relative to the live anchor and does not write during preview.");
        gizmo.Cancel();
        Check(!gizmo.Grabbing && gizmo.Preview.Pose.Position.X == 1, "Cancel restores the full prior edit.");
        gizmo.Begin(start, anchor, Pose(12));
        gizmo.Update(InWorldTool.Rotate, anchor, new RigidPose(new Position(12, 0, 0), Orientation.Yaw(Math.PI / 2)), 1);
        gizmo.Commit(stored, selected);
        Check(!gizmo.Grabbing && stored.Offset.Pose.Rotation.Rotate(new Position(0, 0, 1)).X > .999,
            "Commit saves the anchor-local rotation.");
        gizmo.Begin(stored.Offset, anchor, Pose(12));
        gizmo.Update(InWorldTool.Scale, anchor, Pose(12, 0, Math.Log(2)), 1);
        gizmo.Commit(stored, selected);
        Check(Math.Abs(stored.Offset.Scale - 2) < 1e-10 && stored.Offset.Anchor == InWorldAnchor.LeftHand,
            "Scale commits with the previously saved rotation and anchor.");

        var transform = mesh.transform;
        transform.localPosition = new Vector3(1, 2, 3);
        transform.localRotation = new Quaternion(0, 0, 0, 1);
        transform.localScale = new Vector3(2, 3, 4);
        using (var preview = VisualAttachment.PreviewEditor(browser, roots, selected, anchor, stored.Offset, 1))
        {
            Check(preview.Applied && transform.position.x == 11 && transform.localScale == new Vector3(4, 6, 8),
                "The render scope applies the stored rigid pose and scale.");
            transform.hasChanged = true;
        }
        Check(transform.localPosition == new Vector3(1, 2, 3) && transform.localRotation.w == 1 &&
            transform.localScale == new Vector3(2, 3, 4) && !transform.hasChanged,
            "Disposing the preview restores position, rotation, scale, and the change flag.");
        gizmo.Begin(stored.Offset, anchor, Pose(12));
        gizmo.Update(InWorldTool.Scale, anchor, Pose(12, 0, 30), 1);
        gizmo.Cancel();
        Check(!gizmo.Grabbing && gizmo.Preview.Scale == 2 && stored.Offset.Scale == 2,
            "Cancelling on disable rolls back an in-flight scale to the committed value.");
        stored.Clear();
        Check(stored.Target == null, "Disabling clears the session mount.");

        var rect = new RectTransform { rect = new Rect(0, 0, 80, 40), sizeDelta = new Vector2(1, 2),
            localScale = new Vector3(1, 1, 1) };
        var hud = new GameObject("HUD", rect);
        var canvas = new Canvas { gameObject = hud, renderMode = RenderMode.ScreenSpaceOverlay };
        hud.Attached.Add(canvas);
        var hudRoots = new[] { hud };
        Check(picker.Select(browser, hudRoots, hud, out selected) == Unique, "HUD resolves.");
        using (var preview = VisualAttachment.PreviewEditor(browser, hudRoots, selected, anchor, start, 1))
            Check(preview.Applied && canvas.renderMode == RenderMode.WorldSpace && rect.sizeDelta == new Vector2(80, 40),
                "A screen HUD is borrowed at its logical size for stereo.");
        Check(canvas.renderMode == RenderMode.ScreenSpaceOverlay && rect.sizeDelta == new Vector2(1, 2) &&
            rect.localScale == new Vector3(1, 1, 1), "The HUD returns to its desktop mode and geometry.");
    }
}
