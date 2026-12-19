using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Ugevr;
using UGEVR.Controller;
using UnityEngine;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

if (args.Length == 3 && args[0] == "--reload-saved-mount")
{
    MountPersistenceChecks.Reload(args[1], args[2]);
    return;
}
if (args.Length == 3 && args[0] == "--reload-selector-roles")
{
    SelectorRoleChecks.Reload(args[1], args[2]);
    return;
}
if (args.Length == 3 && args[0] == "--selector-roles-only")
{
    SelectorRoleChecks.Run(args[1], args[2]);
    return;
}

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}

static void Near(Vector3 actual, Vector3 expected, string reason)
{
    Check(Vector3.Distance(actual, expected) < .0001f, $"{reason}: {actual}, expected {expected}");
}

static Vector3 WorldPosition(RigidPose pose) =>
    new((float)pose.Position.X, (float)pose.Position.Y, (float)pose.Position.Z);

static Vector3 Forward(RigidPose pose) =>
    Vector3.Transform(Vector3.UnitZ, new Quaternion((float)pose.Rotation.X, (float)pose.Rotation.Y,
                                                   (float)pose.Rotation.Z, (float)pose.Rotation.W));

static Quaternion QuarterTurn(Vector3 axis) => Quaternion.CreateFromAxisAngle(axis, MathF.PI / 2);

var cli = args[0];
var directory = args[1];
var store = Path.Combine(directory, "profiles");
var proposal = Path.Combine(directory, "proposal.yaml");
var mountFile = Path.Combine(directory, "mount.yaml");
var game = "assigned:802937e8-c98a-41cc-a06a-5cc65504e60d";
var build = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(CameraMount).Assembly.Location)));
MountPersistenceChecks.Run(cli, directory);
SelectorRoleChecks.Run(cli, directory);
TransformInspectionChecks.Run();
PhaseTransformChecks.Run();

Dictionary<string, string> Select(string action, bool wrongBuild = false)
{
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (string arg in new[] { cli, "selector", action, "--storage-root", store, "--game-id", game,
                                   "--build-sha256", wrongBuild ? new string('0', 64) : build })
        info.ArgumentList.Add(arg);
    if (action == "save")
    {
        info.ArgumentList.Add("--input");
        info.ArgumentList.Add(proposal);
    }
    using var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEndAsync();
    if (!process.WaitForExit(10000))
    {
        process.Kill();
        process.WaitForExit();
        throw new TimeoutException("selector controller timed out");
    }
    var result = FlatYaml.Parse(output.GetAwaiter().GetResult());
    Check(process.ExitCode == (wrongBuild ? 2 : 0), "selector controller " + FlatYaml.Encode(result));
    return result;
}

var thread = Thread.CurrentThread;
var browser = new AuthoringBrowser(thread, true);
var root = new GameObject("Rig");
var bone = new GameObject("Camera/Bone", root);
bone.Attached.Add(new Gameplay { gameObject = bone });
var roots = new[] { root };
Check(browser.Snapshot(roots, game, build, out var inventory) == AuthoringStatus.Complete, "browse");
using var rows = JsonDocument.Parse(inventory);
string[] ReadRow(JsonElement row) => row.EnumerateArray().Select(value => value.GetString()!).ToArray();
Check(ReadRow(rows.RootElement[0]).SequenceEqual(new[] { "ugevr-objects-v1", game, build }), "inventory identity");
var selection = rows.RootElement.EnumerateArray().Skip(1).Select(ReadRow).Single(row =>
    row.SequenceEqual(new[] { "MountRoom", typeof(Transform).AssemblyQualifiedName, "Rig", "Camera/Bone" }));
var fields = new Dictionary<string, string>
{
    ["schema_version"] = "1", ["game_id"] = game, ["build_sha256"] = build, ["revision"] = "0",
    ["scene_name"] = selection[0], ["component_type"] = selection[1], ["path_count"] = "2",
    ["path_0"] = selection[2], ["path_1"] = selection[3]
};
FlatYaml.Write(proposal, fields);
Check(Select("save")["revision"] == "1", "save real selector");
Check(Select("load", wrongBuild: true).ContainsKey("error"), "reject other build store lookup");
var reviewed = Select("load");
var rule = new Dictionary<string, string>(reviewed)
{
    ["kind"] = "camera_mount", ["selector_revision"] = "1", ["revision"] = "5",
    ["offset_world"] = "1,2,3", ["rotation_xyzw"] = "0,0.7071067811865476,0,0.7071067811865476"
};
FlatYaml.Write(mountFile, rule);
Dictionary<string, string> ReadSavedMount() => File.Exists(mountFile) ? FlatYaml.Read(mountFile) : null;
CameraMount Enable() => new(thread, game, build, reviewed, 1, ReadSavedMount(), 5,
    () => Select("load"), ReadSavedMount);
void RefuseApproval(string expectedGame, string expectedBuild, Dictionary<string, string> mount)
{
    try { _ = new CameraMount(thread, expectedGame, expectedBuild, reviewed, 1, mount, 5, () => reviewed, ReadSavedMount); }
    catch (FormatException) { return; }
    throw new InvalidOperationException("accepted mismatched mount approval");
}
RefuseApproval("steam:1", build, rule);
RefuseApproval(game, new string('0', 64), rule);
RefuseApproval(game, build, new(rule) { ["rotation_xyzw"] = "0,1,0,1" });
RefuseApproval(game, build, new(rule) { ["selector_revision"] = "2" });
RefuseApproval(game, build, new(rule) { ["component_type"] = typeof(Gameplay).AssemblyQualifiedName });

var mount = Enable();
Check(mount.ResolveTarget(roots, out var target) == AuthoringStatus.Unique, "resolve bone");
Check(browser.Resolve(roots, target.Selector, out var elsewhere) == AuthoringStatus.Unique &&
      !mount.TryAttach(roots, elsewhere), "unapproved browser handle");
Check(!mount.TryAttach(new[] { new GameObject("Outside") }, target), "outside scope");
Check(mount.TryAttach(roots, target), "explicitly approved target");
var origin = new TrackingOrigin { Center = new(.25, .5, .75), Offset = CameraOffset.Parse("2:100,200,-300") };
var head = new RigidPose(new(.75, 1, 1.25), Orientation.Identity);
var leftEye = new RigidPose(new(-.125, 0, 0), Orientation.Identity);
var rightEye = new RigidPose(new(.125, 0, 0), new Orientation(1, 0, 0, 1));
bool Compose(long frame, long trackingFrame, bool trusted, out RigidPose left, out RigidPose right) =>
    mount.TryComposeStereo(roots, frame, trackingFrame, trusted, head, leftEye, rightEye, origin, 2, true,
                           out left, out right);
bool Refused(long frame) => !Compose(frame, frame, true, out var left, out var right) &&
                           left.Rotation.W == 0 && right.Rotation.W == 0;
root.transform.LocalPosition = new(10, 20, 30);
root.transform.LocalRotation = QuarterTurn(Vector3.UnitZ);
bone.transform.LocalPosition = new(1, 2, 3);
bone.transform.LocalRotation = QuarterTurn(Vector3.UnitX);
Check(!Compose(1, 0, true, out _, out _) && !Compose(1, 1, false, out _, out _), "tracking admission");
Check(Compose(1, 1, true, out var l, out var r), "stereo with rotating parent around Z");
Near(WorldPosition(l), new(10.05f, 22.4f, 36.4f), "Z parent, left");
Near(WorldPosition(r), new(9.55f, 22.4f, 36.4f), "Z parent, right");
Near(Forward(l), Vector3.UnitY, "Z parent, left axes");
Near(Forward(r), -Vector3.UnitZ, "Z parent, right axes");
Check(bone.transform.PositionReads == 1 && bone.transform.RotationReads == 1 && Refused(1), "one sample for both eyes");
var boneRender = Enable();
Check(boneRender.ResolveTarget(roots, out var boneApproval) == AuthoringStatus.Unique &&
      boneRender.TryAttach(roots, boneApproval), "confirm bone for scoped render");
MountedStereoChecks.CheckBone(boneRender, roots, head, leftEye, rightEye, origin);

root.transform.LocalPosition = new(20, 30, 40);
root.transform.LocalRotation = QuarterTurn(Vector3.UnitY);
Check(Compose(2, 2, true, out l, out r), "stereo with moving parent around Y");
Near(WorldPosition(l), new(26.4f, 29.95f, 37.6f), "Y parent, left");
Near(WorldPosition(r), new(26.4f, 30.45f, 37.6f), "Y parent, right");
Near(Forward(l), -Vector3.UnitZ, "Y parent, left axes");
Near(Forward(r), -Vector3.UnitX, "Y parent, right axes");
Check(!mount.TryComposeStereo(roots, 3, 3, true, head, leftEye, default, origin, 2, true, out l, out r) &&
      l.Rotation.W == 0 && r.Rotation.W == 0 && Refused(3), "bad right eye publishes neither pose");

var originalRule = File.ReadAllBytes(mountFile);
mount.Detach();
Check(Refused(4) && File.ReadAllBytes(mountFile).SequenceEqual(originalRule), "detach retains saved mount");
Check(mount.TryAttach(roots, target), "reattach with reviewed rule");
var duplicate = new GameObject("Camera/Bone", root);
Check(Refused(4), "ambiguous live anchor");
duplicate.name = "Renamed";
Check(Refused(4), "ambiguity invalidates approval");
Check(mount.TryAttach(roots, target), "renew approval after ambiguity");
root.scene = bone.scene = duplicate.scene = new("MountRoom", 2);
Check(Refused(4) && !mount.TryAttach(roots, target), "scene lifetime invalidates old handle");
Check(mount.ResolveTarget(roots, out var changedScene) == AuthoringStatus.Unique &&
      mount.TryAttach(roots, changedScene), "fresh scene approval");
bone.transform.Dead = true;
Check(Refused(4), "destroyed transform");
root.transform.Children.Remove(bone.transform);
var replacement = new GameObject("Camera/Bone", root);
Check(Refused(4) && replacement.transform.PositionReads == 0, "no automatic replacement");
Check(mount.ResolveTarget(roots, out var fresh) == AuthoringStatus.Unique && mount.TryAttach(roots, fresh) &&
      Compose(4, 4, true, out _, out _), "approved replacement");
File.Delete(mountFile);
Check(Refused(5) && Select("load")["revision"] == "1", "offline saved removal preserves selector");
FlatYaml.Write(mountFile, rule);
Check(!mount.TryAttach(roots, fresh), "removed mount requires a newly reviewed host");

mount = Enable();
Check(mount.ResolveTarget(roots, out fresh) == AuthoringStatus.Unique && mount.TryAttach(roots, fresh), "new review");
FlatYaml.Write(mountFile, new(rule) { ["offset_world"] = "2,3,4" });
Check(Refused(5), "edited calibration invalidates mount even under reused revision");
FlatYaml.Write(mountFile, rule);
mount = Enable();
Check(mount.ResolveTarget(roots, out fresh) == AuthoringStatus.Unique && mount.TryAttach(roots, fresh), "before selector edit");
FlatYaml.Write(proposal, new(reviewed) { ["component_type"] = "" });
var objectSelection = Select("save");
Check(objectSelection["revision"] == "2" && Refused(5), "current selector revision invalidation");

rule["component_type"] = "";
rule["selector_revision"] = "2";
rule["revision"] = "6";
FlatYaml.Write(mountFile, rule);
mount = new CameraMount(thread, game, build, Select("load"), 2, ReadSavedMount(), 6,
    () => Select("load"), ReadSavedMount);
Check(mount.ResolveTarget(roots, out var objectHandle) == AuthoringStatus.Unique &&
      mount.TryAttach(roots, objectHandle) && Compose(6, 6, true, out _, out _), "real GameObject selection");
replacement.transform.LocalPosition = new(1, 2, 3);
replacement.transform.LocalRotation = QuarterTurn(Vector3.UnitX);
var savedMount = File.ReadAllBytes(mountFile);
MountedStereoChecks.CheckObject(mount, roots, head, leftEye, rightEye, origin);
Check(File.ReadAllBytes(mountFile).SequenceEqual(savedMount), "scoped render and faults preserve the saved mount");
Console.WriteLine("Camera mount checks passed using browser snapshots, the selector controller and independent stereo expectations.");
