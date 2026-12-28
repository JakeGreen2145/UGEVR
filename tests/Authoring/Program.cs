using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!ok) throw new Exception("Failed at line " + line);
}

var main = Thread.CurrentThread;
var browser = new AuthoringBrowser(main, true);
var root = new GameObject("World");
var child = new GameObject("A/B");
var player = new Player { Id = 7, gameObject = child };
child.Attached.Add(player);
root.transform.Children.Add(child);
var roots = new[] { root };
var selector = new AuthoringSelector("Map", new[] { "World", "A/B" }, typeof(Player).AssemblyQualifiedName);
Check(new AuthoringBrowser(main).Browse(roots, out _) == Disabled);
var worker = new Thread(() =>
{
    Check(browser.Browse(roots, out _) == WrongThread);
    Check(browser.Resolve(roots, selector, out _) == WrongThread);
    Check(browser.Validate(roots, null) == WrongThread);
});
worker.Start();
worker.Join();
Check(UnityEngine.Object.Reads == 0);
Check(new AuthoringBrowser(main).SnapshotPointedObject(roots, child, out var disabledDetails) == Disabled && disabledDetails == null);
var detailsWorker = new Thread(() =>
{
    Check(browser.SnapshotPointedObject(roots, child, out var wrongThread) == WrongThread && wrongThread == null);
});
detailsWorker.Start();
detailsWorker.Join();
Check(UnityEngine.Object.Reads == 0);
Check(browser.SnapshotPointedObject(roots, child, out var details) == Unique);
Check(details.SnapshotRevision == 1 && details.Selector.SceneName == "Map" &&
      details.Selector.Path.SequenceEqual(new[] { "World", "A/B" }) &&
      details.ComponentTypes.Contains(typeof(Player).AssemblyQualifiedName));
var escapedComponents = details.ComponentTypes;
escapedComponents[0] = "changed";
Check(details.ComponentTypes[0] != "changed");
var outside = new GameObject("A/B") { Id = child.Id };
Check(browser.SnapshotPointedObject(roots, outside, out var foreign) == Missing && foreign == null);
root.transform.Children.Add(outside);
Check(browser.SnapshotPointedObject(roots, child, out var ambiguousDetails) == Ambiguous && ambiguousDetails == null);
root.transform.Children.RemoveAt(1);
Check(browser.SnapshotPointedObject(new[] { root, child }, child, out var overlapping) == Ambiguous && overlapping == null);
Check(browser.SnapshotPointedObject(roots, child, out var secondDetails) == Unique && secondDetails.SnapshotRevision == 2);
Console.WriteLine("PASS scoped exact selection, immutable details, and snapshot revisions");
Check(browser.Browse(roots, out var rows) == Complete && rows.Length == 5);
string build = new string('a', 64);
var mesh = new GameObject("Mesh");
mesh.Attached.Add(new MeshRenderer { gameObject = mesh });
var meshRoots = new[] { mesh };
var meshSelector = new AuthoringSelector("Map", new[] { "Mesh" });
string snapshot = $$"""
    schema_version: "1"
    kind: "visual_attachment_snapshot"
    game_id: "steam:383870"
    build_sha256: "{{build}}"
    scene_name: "Map"
    component_type: ""
    path_count: "1"
    path_0: "Mesh"
    selector_revision: "1"
    rule_revision: "1"
    calibration_revision: "1"
    selector_sha256: "{{build}}"
    source: "Hmd"
    offset_world: "0,0,0"
    rotation_xyzw: "0,0,0,1"
    """;
string currentSnapshot = snapshot;
string reviewedSnapshot = snapshot;
RebindingVisualAttachment Load() => new(main, reviewedSnapshot, "steam:383870", build, meshSelector,
    1, 1, 1, VisualSource.Hmd, () => currentSnapshot);
VisualAttachmentReset saved = null;
var slot = new SessionVisualAttachment(Load, offset => { saved = offset; return Complete; });
Check(slot.Execute("attachment-reload", () => meshRoots) == Unique);
Check(slot.Execute("attachment-save", () => meshRoots) == Disabled && saved == null);
Check(slot.Current.InspectTarget(meshRoots, out var picked) == Unique &&
      slot.Current.ConfirmTarget(meshRoots, picked) == Unique);
var edit = new RigidPose(new Position(1, 2, 3), Orientation.Identity);
Check(slot.Current.SetSessionOffset(meshRoots, picked, edit) == Complete);
Check(slot.Execute("attachment-save", () => meshRoots) == Complete && saved.SessionOffset.Position.Y == 2);
var previousAttachment = slot.Current;
currentSnapshot = snapshot.Replace("0,0,0\"", "1,2,3\"");
Check(slot.Execute("attachment-reload", () => meshRoots) == Disabled && ReferenceEquals(slot.Current, previousAttachment));
reviewedSnapshot = currentSnapshot;
Check(slot.Execute("attachment-reload", () => meshRoots) == Unique && !ReferenceEquals(slot.Current, previousAttachment));
var sample = new VisualAttachmentSample(VisualSource.Hmd, 1, new RigidPose(new Position(), Orientation.Identity), true);
Check(slot.Current.TryRender(meshRoots, 1, sample, () => Check(mesh.transform.position.y == 2), out _));
var respawnedMesh = new GameObject("Mesh") { Id = mesh.Id };
respawnedMesh.Attached.Add(new MeshRenderer { gameObject = respawnedMesh });
var retained = slot.Current;
Check(slot.Execute("attachment-reload", () => new[] { respawnedMesh }) == Stale && ReferenceEquals(retained, slot.Current));
int rootReads = 0;
Check(slot.Execute("attachment-reload", () => ++rootReads == 1 ? meshRoots : new[] { respawnedMesh }) == Stale &&
      ReferenceEquals(retained, slot.Current));
Check(slot.Execute("attachment-detach", () => meshRoots) == Complete && slot.Current == null);
Console.WriteLine("PASS live attachment reload, offset save, stale refusal, and detach");

Check(browser.Snapshot(roots, "steam:383870", build, out var yaml) == Complete);
if (args.Length == 1) System.IO.File.WriteAllText(args[0], yaml);
child.name = "quote\"/\\line\n\u2603";
Check(browser.Snapshot(roots, "steam:383870", build, out yaml) == Complete);
Check(System.Text.Json.JsonSerializer.Deserialize<string[][]>(yaml)[5][3] == child.name);
child.name = "A/B";
Check(rows[4].ComponentType == selector.ComponentType && rows[4].Path[1] == "A/B");
rows[4].Path[1] = "changed";
Check(browser.Resolve(roots, rows[4], out var handle) == Unique);
Check(browser.Validate(roots, handle) == Unique);
Check(new AuthoringBrowser(main, true).Validate(roots, handle) == Stale);
Check(browser.Resolve(roots, new AuthoringSelector("Map", new[] { "World", "A", "B" }), out _) == Missing);
Check(browser.Resolve(new[] { root, root }, selector, out var duplicate) == Ambiguous && duplicate == null);
child.Attached.Add(new Player());
Check(browser.Validate(roots, handle) == Ambiguous);
child.Attached.RemoveAt(2);
root.transform.Children.Add(new GameObject("A/B"));
Check(browser.Resolve(roots, rows[2], out _) == Ambiguous);
root.transform.Children.RemoveAt(1);

child.Attached[1] = new Player { Id = 7, gameObject = child };
Check(browser.Validate(roots, handle) == Stale);
player.Dead = true;
Check(browser.Validate(roots, handle) == Destroyed);
Check(browser.Resolve(roots, selector, out var replacement) == Unique);
root.scene = child.scene = new("Map", 2);
Check(browser.Validate(roots, replacement) == Stale);
var recreated = new GameObject("World") { scene = new("Map", 3) };
var respawn = new GameObject("A/B") { scene = recreated.scene };
respawn.Attached.Add(new Player());
recreated.transform.Children.Add(respawn);
Check(browser.Resolve(new[] { recreated }, selector, out var fresh) == Unique);
Check(browser.Validate(new[] { recreated }, fresh) == Unique);
Check(browser.Resolve(new[] { root, recreated }, selector, out _) == Ambiguous);
Check(browser.Validate(new[] { root }, fresh) == Stale);
respawn.name = "Moved";
Check(browser.Validate(new[] { recreated }, fresh) == Stale);
Check(browser.Resolve(new[] { recreated }, selector, out _) == Missing);

Check(browser.Browse(Array.Empty<GameObject>(), out _) == InvalidScope);
Check(browser.Browse(new GameObject[AuthoringBrowser.MaxRoots + 1], out _) == LimitExceeded);
Check(browser.Browse(new[] { new GameObject("dead") { Dead = true } }, out _) == Destroyed);
Check(browser.Browse(new[] { new GameObject("x") { scene = new("Map", 4, false) } }, out _) == Unavailable);
child.Fail = true;
Check(browser.Browse(roots, out var partial) == Unavailable && partial.Length == 0);
child.Fail = false;
child.Attached.Add(null);
Check(browser.Resolve(roots, selector, out _) == Unavailable);
child.Attached.RemoveAt(2);
var wide = new GameObject("wide");
for (int i = 0; i < AuthoringBrowser.MaxObjects; ++i) wide.transform.Children.Add(child);
Transform.ChildReads = 0;
Check(browser.Browse(new[] { wide }, out _) == LimitExceeded && Transform.ChildReads == 0);
Check(browser.Resolve(new[] { root, wide }, selector, out var incomplete) == LimitExceeded && incomplete == null);
var deep = new GameObject("deep");
var tip = deep;
for (int i = 1; i < AuthoringBrowser.MaxDepth; ++i)
{
    var next = new GameObject("step");
    tip.transform.Children.Add(next);
    tip = next;
}
Check(browser.Browse(new[] { deep }, out _) == Complete);
tip.transform.Children.Add(child);
Check(browser.Browse(new[] { deep }, out _) == LimitExceeded);
while (child.Attached.Count < AuthoringBrowser.MaxComponents) child.Attached.Add(new Player());
Check(browser.Browse(roots, out _) == LimitExceeded);
Check(Player.SideEffects == 0 && root.transform.Children.Count == 1 && child.name == "A/B");
InWorldChecks.Run();
AgentSceneChecks.Run();
Console.WriteLine("Authoring boundary checks passed");
