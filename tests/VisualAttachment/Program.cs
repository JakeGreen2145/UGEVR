using System;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
}

var browser = new AuthoringBrowser(Thread.CurrentThread, true);
var root = new GameObject("Root");
var roots = new[] { root };
var sibling = new GameObject("Other", root);
var leaf = new GameObject("Mesh", root);
leaf.Attached.Add(new MeshRenderer());
leaf.Attached.Add(new MeshFilter());
var selector = new AuthoringSelector("Map", new[] { "Root", "Mesh" });
Check(browser.Resolve(roots, selector, out var handle) == AuthoringStatus.Unique, "resolve");
// This surface has no Renderer.forceRenderingOff property, as on Unity 2017.
var meshSelector = new AuthoringSelector("Map", selector.Path, typeof(MeshRenderer).AssemblyQualifiedName);
Check(browser.Resolve(roots, meshSelector, out var meshHandle) == AuthoringStatus.Unique, "resolve mesh");
var hidden = new AuthoringRendererScope(meshHandle, AuthoringRendererMode.Hidden);
Check(hidden.Render(browser, roots, meshHandle, () => throw new Exception("unexpected draw")) ==
    AuthoringRendererResult.UnsupportedRenderer, "hidden scope refuses absent visibility API");
var t = leaf.transform;
var saved = (t.localPosition, t.localRotation, t.hasChanged);
void Restored()
{
    Check(saved == (t.localPosition, t.localRotation, t.hasChanged), "restore local pose and flag");
    Check(root.transform.Writes == 0 && sibling.transform.Writes == 0, "scope");
}

var pose = new RigidPose(new Position(10, 20, 30), Orientation.Yaw(Math.PI / 2));
var offset = new RigidPose(new Position(1, 2, 3), new Orientation(1, 2, 3, 4));
foreach (var source in Enum.GetValues<VisualSource>())
{
    if (source == VisualSource.None) continue;
    var attachment = new VisualAttachment(handle, source, offset);
    var sample = new VisualAttachmentSample(source, 7, pose, true);
    int draws = 0;
    Check(attachment.TryRender(browser, roots, handle, 7, sample, () =>
    {
        ++draws;
        Check(t.position == new Vector3(13, 22, 29), "source-local XYZ");
        var q = t.rotation;
        // (0,1,0,1) * (1,2,3,4), normalized.
        double n = Math.Sqrt(60);
        Check(Math.Abs(q.x*n-4) < 1e-5 && Math.Abs(q.y*n-6) < 1e-5 &&
              Math.Abs(q.z*n-2) < 1e-5 && Math.Abs(q.w*n-2) < 1e-5, "rotation order");
    }) && draws == 1, source.ToString());
    Restored();
}

var rule = new VisualAttachment(handle, VisualSource.LeftGrip, offset);
var good = new VisualAttachmentSample(VisualSource.LeftGrip, 7, pose, true);
void Refuse(string reason, VisualAttachmentSample sample, AuthoringHandle approval)
{
    int before = t.Writes;
    Check(!rule.TryRender(browser, roots, approval, 7, sample, () => throw new Exception(reason))
          && before == t.Writes, reason);
}
Refuse("no approval", good, null);
Check(browser.Resolve(roots, selector, out var other) == AuthoringStatus.Unique, "second selection");
Refuse("different approval", good, other);
int writes = t.Writes;
Check(!rule.TryRender(new AuthoringBrowser(Thread.CurrentThread), roots, handle, 7, good,
      () => throw new Exception("disabled")) && writes == t.Writes, "disabled");
Check(!rule.TryRender(browser, new[] { sibling }, handle, 7, good,
      () => throw new Exception("outside roots")) && writes == t.Writes, "outside roots");
var componentSelector = new AuthoringSelector("Map", selector.Path, typeof(Transform).AssemblyQualifiedName);
Check(browser.Resolve(roots, componentSelector, out var component) == AuthoringStatus.Unique, "component");
Check(!new VisualAttachment(component, good.Source, offset).TryRender(browser, roots, component, 7, good,
      () => throw new Exception("component")) && writes == t.Writes, "object approval only");
Refuse("missing", null, handle);
Refuse("wrong source", new(VisualSource.LeftAim, 7, pose, true), handle);
Refuse("stale frame", new(good.Source, 6, pose, true), handle);
Refuse("untrusted", new(good.Source, 7, pose, false), handle);
Refuse("zero quaternion", new(good.Source, 7, default, true), handle);
foreach (double x in new[] { double.NaN, double.PositiveInfinity, double.MaxValue })
    Refuse("invalid position", new(good.Source, 7, new(new(x, 0, 0), Orientation.Identity), true), handle);
Task.Run(() => Refuse("wrong thread", good, handle)).GetAwaiter().GetResult();
foreach (var unsafeComponent in new Component[] { new Collider(), new Rigidbody(), new Gameplay() })
{
    foreach (var obj in new[] { leaf, root })
    {
        obj.Attached.Add(unsafeComponent);
        Refuse("unsafe component", good, handle);
        obj.Attached.Remove(unsafeComponent);
    }
}
new GameObject("Child", leaf);
Refuse("subtree", good, handle);
t.Children.Clear();
leaf.Attached.RemoveAt(1);
Refuse("no renderer", good, handle);
leaf.Attached.Add(new MeshRenderer());

foreach (bool failApply in new[] { false, true })
{
    t.FailRotation = failApply;
    try
    {
        rule.TryRender(browser, roots, handle, 7, good, () => throw new InvalidOperationException("draw"));
        throw new Exception("expected failure");
    }
    catch (InvalidOperationException e) { Check(e.Message == (failApply ? "apply" : "draw"), "propagate"); }
    Restored();
}
t.FailRotation = false;
foreach (bool combined in new[] { false, true })
{
    try
    {
        rule.TryRender(browser, roots, handle, 7, good, () => {
            t.RejectPosition = true;
            t.RejectRotation = t.RejectFlag = combined;
            if (combined) throw new InvalidOperationException("draw");
        });
        throw new Exception("expected cleanup failure");
    }
    catch (VisualRestorationException failure)
    {
        Check(failure.Position.Message == "position" && t.hasChanged, "dirty position");
        if (combined)
            Check(failure.Operation.Message == "draw" && failure.Rotation.Message == "rotation" &&
                  failure.ChangedFlag.Message == "flag", "preserve all errors");
        else
            Check(failure.Operation == null && failure.Rotation == null && failure.ChangedFlag == null &&
                  t.localRotation == saved.localRotation, "partial recovery");
    }
    t.RejectPosition = t.RejectRotation = t.RejectFlag = false;
    (t.localPosition, t.localRotation, t.hasChanged) = saved;
    Restored();
}
root.scene = new("Map", 2);
Refuse("new scene", good, handle);
root.scene = new("Map", 1);
var replacement = new GameObject("Mesh", root);
replacement.Attached.Add(new MeshRenderer());
Refuse("ambiguous", good, handle);
root.transform.Children.Remove(t);
Refuse("replaced", good, handle);
leaf.Dead = true;
Refuse("destroyed", good, handle);
Check(replacement.transform.Writes == 0, "no implicit retarget");
Check(browser.Resolve(roots, selector, out var fresh) == AuthoringStatus.Unique, "rediscover");
var next = new VisualAttachment(fresh, good.Source, offset);
Check(next.TryRender(browser, roots, fresh, 7, good, () => replacement.transform.Dead = true),
      "destroyed during draw");
Check(replacement.transform.Writes == 2, "no dead wrapper writes");
Restored();
Console.WriteLine("Visual attachment checks passed");
ReattachmentChecks.Run();
OwnershipProbeChecks.Run();
NearbyAttachmentChecks.Run();
VisualAttachmentResetChecks.Run();
if (args.Length == 2 && args[0] is "--profile-startup" or "--profile-startup-relaunch")
    ProfileHmdAttachmentChecks.Run(args[1], args[0]);
else if (args.Length == 2 && args[0] == "--profile-host") ProfileHmdAttachmentChecks.Run(args[1]);
else ProfileHmdAttachmentChecks.Run();
if (args.Length == 1) StoredAttachmentChecks.Run(args[0]);
