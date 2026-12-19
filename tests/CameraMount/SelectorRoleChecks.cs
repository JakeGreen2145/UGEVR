using System.Security.Cryptography;
using Ugevr;
using UGEVR.Controller;
using UnityEngine;

static class SelectorRoleChecks
{
    const string Game = "assigned:d61047f5-8729-410c-a223-751269cabced";
    static readonly string Assembly = typeof(CameraMount).Assembly.Location;
    static readonly string Build = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly)));

    static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    sealed class Profile(string cli, string root)
    {
        internal string Text(int exit, params string[] args) => MountPersistenceChecks.RunDotnet(exit,
            [cli, ..args, "--storage-root", root, "--game-id", Game, "--build-sha256", Build]);

        internal Dictionary<string, string> Mapping(params string[] args) => FlatYaml.Parse(Text(0, args));
        internal string Resolve()
        {
            var (exit, output) = MountPersistenceChecks.InvokeDotnet(cli, "attachment", "resolve",
                "--selector-role", "attachment", "--selector-revision", "1", "--rule-revision", "1",
                "--calibration-revision", "1", "--storage-root", root, "--game-id", Game, "--build-sha256", Build);
            if (exit == 2 && FlatYaml.Parse(output).ContainsKey("error")) return null;
            Check(exit == 0, "unexpected attachment resolver failure");
            return output;
        }
        internal Dictionary<string, string> Mount() => Mapping("selector", "mount", "load", "--selector-role", "mount");
        internal Dictionary<string, string> MountSelector() => Mapping("selector", "load", "--selector-role", "mount");

        internal void SaveMount(string revision) => Mapping("selector", "mount", "save", "--selector-role", "mount",
            "--selector-revision", "1", "--expected-revision", revision, "--offset-world", "0.5,0.25,0.125",
            "--rotation-xyzw", "0,0,0,1");
    }

    internal static void Run(string cli, string directory)
    {
        string root = Path.Combine(directory, "role-profile");
        var store = new Profile(cli, root);
        var proposal = Path.Combine(directory, "role-selector.yaml");
        void Select(string rootName, string leafName, string type, string role = null)
        {
            FlatYaml.Write(proposal, new Dictionary<string, string>
            {
                ["schema_version"] = "1", ["game_id"] = Game, ["build_sha256"] = Build, ["revision"] = "0",
                ["scene_name"] = "MountRoom", ["path_count"] = "2", ["path_0"] = rootName, ["path_1"] = leafName,
                ["component_type"] = type
            });
            var args = new List<string> { "selector", "save", "--input", proposal };
            if (role != null) args.AddRange(["--selector-role", role]);
            var selected = store.Mapping(args.ToArray());
            Check(selected["revision"] == "1" && selected.GetValueOrDefault("selector_role") == role,
                  "each role has its own revision and identity");
        }
        Select("Ordinary", "Default", "");
        Select("Held", "Marker", "", "attachment");
        Select("Rig", "Camera/Bone", typeof(Transform).AssemblyQualifiedName, "mount");
        store.Text(2, "selector", "load", "--selector-role", "../mount");
        store.Text(2, "attachment", "load", "--selector-role", "mount", "--selector-revision", "1");
        store.Text(2, "selector", "mount", "load", "--selector-role", "attachment");
        store.Mapping("attachment", "save", "--selector-role", "attachment", "--selector-revision", "1",
                      "--expected-revision", "0", "--source", "Hmd");
        store.Mapping("attachment", "save-calibration", "--selector-role", "attachment", "--selector-revision", "1",
                      "--expected-revision", "0", "--source", "Hmd", "--offset-world", "1,2,3", "--rotation-xyzw", "0,0,0,1");
        store.SaveMount("0");
        Check(store.Mapping("selector", "load")["path_0"] == "Ordinary", "ordinary selector was left intact");
        store.Text(2, "attachment", "load", "--selector-revision", "1");
        store.Text(2, "selector", "mount", "load");
        string output = MountPersistenceChecks.RunDotnet(0, Assembly, "--reload-selector-roles", cli, root);
        Check(output.Contains("Distinct selector roles survived restart"), "fresh process completed both roles");
        Console.Write(output);
    }

    internal static void Reload(string cli, string root)
    {
        var store = new Profile(cli, root);
        var thread = Thread.CurrentThread;
        CameraMount OpenMount(long revision) =>
            new(thread, Game, Build, store.MountSelector(), 1, store.Mount(), revision,
                store.MountSelector, store.Mount, "mount");
        var selected = new AuthoringSelector("MountRoom", new[] { "Held", "Marker" });
        string snapshot = store.Resolve();
        var visual = new RebindingVisualAttachment(thread, snapshot, Game, Build, selected, 1, 1, 1,
            VisualSource.Hmd, store.Resolve, "attachment");
        var mount = OpenMount(1);
        try
        {
            _ = new RebindingVisualAttachment(thread, snapshot, Game, Build, selected, 1, 1, 1,
                VisualSource.Hmd, store.Resolve);
            throw new InvalidOperationException("default host accepted a named attachment");
        }
        catch (FormatException) { }
        try
        {
            _ = new CameraMount(thread, Game, Build, store.MountSelector(), 1, store.Mount(), 1,
                store.MountSelector, store.Mount);
            throw new InvalidOperationException("default host accepted a named mount");
        }
        catch (FormatException) { }

        (GameObject Root, GameObject Bone) Rig(int lifetime, float x)
        {
            var obj = new GameObject("Rig") { scene = new("MountRoom", lifetime) };
            var bone = new GameObject("Camera/Bone", obj);
            obj.transform.LocalPosition = new(x, 20, 30);
            bone.transform.LocalPosition = new(1, 2, 3);
            return (obj, bone);
        }
        (GameObject Root, GameObject Leaf) Held(int lifetime)
        {
            var obj = new GameObject("Held") { scene = new("MountRoom", lifetime) };
            var leaf = new GameObject("Marker", obj);
            leaf.Attached.Add(new MeshRenderer { gameObject = leaf });
            return (obj, leaf);
        }
        var rig = Rig(8, 10);
        var held = Held(8);
        GameObject[] roots = [rig.Root, held.Root];
        var unit = new RigidPose(new Position(), Orientation.Identity);
        var origin = new TrackingOrigin();
        bool Compose(long frame, out RigidPose left) =>
            mount.TryComposeStereo(roots, frame, frame, true, unit, unit, unit, origin, 1, true, out left, out _);
        bool Render(long frame, Action draw) => visual.TryRender(roots, frame,
            new VisualAttachmentSample(VisualSource.Hmd, frame, new RigidPose(new Position(4, 5, 6), Orientation.Identity), true),
            draw, out _);
        void ObserveHeld() => Check(held.Leaf.transform.position == new Vector3(5, 7, 9), "named attachment pose");
        Action forbidden = () => throw new InvalidOperationException("unapproved draw");
        void ApproveMount() => Check(mount.ResolveTarget(roots, out var target) == AuthoringStatus.Unique &&
            mount.TryAttach(roots, target), "approve distinct mount target");
        void ApproveHeld() => Check(visual.InspectTarget(roots, out var target) == AuthoringStatus.Unique &&
            visual.ConfirmTarget(roots, target) == AuthoringStatus.Unique, "approve distinct attachment target");

        Check(!Compose(1, out _) && !Render(1, forbidden), "fresh process inherits neither approval");
        ApproveMount();
        Check(!Render(1, forbidden), "mount approval never approves attachment");
        ApproveHeld();
        Check(Compose(1, out var left) && left.Position.Equals(new Position(11.5, 22.25, 33.125)) && Render(1, ObserveHeld),
              "both distinct saved selectors work in one fresh host");
        Check(held.Leaf.transform.localPosition == new Vector3(0, 0, 0), "visual draw restores the held object");

        rig.Bone.name = "MissingBone";
        Check(!Compose(2, out _) && mount.ResolveTarget(roots, out var missingMount) == AuthoringStatus.Missing &&
              missingMount == null && Render(2, ObserveHeld), "missing mount path leaves attachment active");
        rig.Bone.name = "Camera/Bone";
        var duplicateBone = new GameObject("Camera/Bone", rig.Root);
        Check(mount.ResolveTarget(roots, out var ambiguousMount) == AuthoringStatus.Ambiguous &&
              ambiguousMount == null && !Compose(3, out _), "ambiguous mount cannot produce an eye pose");
        duplicateBone.name = "OtherBone";
        Check(mount.ResolveTarget(roots, out var oldMount) == AuthoringStatus.Unique && !Compose(3, out _),
              "unique mount path alone cannot resume composition");

        rig = Rig(9, 20);
        roots = [rig.Root, held.Root];
        Check(!mount.TryAttach(roots, oldMount) && !Compose(3, out _) && Render(3, ObserveHeld),
              "mount replacement refuses old approval and leaves attachment active");
        ApproveMount();
        Check(Compose(3, out left) && left.Position.Equals(new Position(21.5, 22.25, 33.125)), "new mount approved");

        held.Leaf.name = "MissingMarker";
        Check(!Render(4, forbidden) && visual.InspectTarget(roots, out var missingHeld) == AuthoringStatus.Missing &&
              missingHeld == null && Compose(4, out _), "missing attachment path leaves mount active");
        held.Leaf.name = "Marker";
        var duplicateHeld = new GameObject("Marker", held.Root);
        Check(visual.InspectTarget(roots, out var ambiguousHeld) == AuthoringStatus.Ambiguous &&
              ambiguousHeld == null && !Render(5, forbidden), "ambiguous attachment cannot draw");
        duplicateHeld.name = "OtherMarker";
        Check(visual.InspectTarget(roots, out var oldHeld) == AuthoringStatus.Unique && !Render(5, forbidden),
              "unique attachment path alone cannot resume a draw");

        held = Held(9);
        roots = [rig.Root, held.Root];
        Check(visual.ConfirmTarget(roots, oldHeld) == AuthoringStatus.Stale && !Render(5, forbidden) &&
              Compose(5, out _), "attachment replacement refuses old approval and leaves mount active");
        ApproveHeld();
        Check(Render(5, ObserveHeld), "fresh attachment approved after respawn");

        // Replace the two approved roots together, as a host would after a
        // scene handoff. Keep the old wrappers alive initially to distinguish
        // exact identity refusal from Unity's destroyed-object check.
        Check(mount.ResolveTarget(roots, out var beforeSceneMount) == AuthoringStatus.Unique,
              "preview mount before the shared scene replacement");
        Check(visual.InspectTarget(roots, out var beforeSceneHeld) == AuthoringStatus.Unique,
              "preview attachment before the shared scene replacement");
        var oldRig = rig;
        var oldAttachment = held;
        rig = Rig(10, 30);
        held = Held(10);
        roots = [rig.Root, held.Root];
        Check(!Compose(6, out _) && !Render(6, forbidden) &&
              !mount.TryAttach(roots, beforeSceneMount) &&
              visual.ConfirmTarget(roots, beforeSceneHeld) != AuthoringStatus.Unique &&
              rig.Bone.transform.PoseWrites == 0 && held.Leaf.transform.PoseWrites == 0,
              "simultaneous scene replacement invalidates both live roles and old previews");
        oldRig.Root.Dead = oldAttachment.Root.Dead = true;
        ApproveHeld();
        Check(Render(6, ObserveHeld) && !Compose(6, out _) &&
              held.Leaf.transform.localPosition == new Vector3(0, 0, 0),
              "renewing the replacement attachment does not grant mount approval");
        ApproveMount();
        Check(Compose(6, out left) && left.Position.Equals(new Position(31.5, 22.25, 33.125)) &&
              !Render(6, forbidden) && Render(7, ObserveHeld) &&
              store.Resolve() == snapshot && store.Mount()["revision"] == "1",
              "both roles resume under separate fresh approval without replaying or changing saved records");

        store.Mapping("selector", "mount", "unsave", "--selector-role", "mount", "--expected-revision", "1");
        Check(!Compose(8, out _) && Render(8, ObserveHeld), "mount unsave does not revoke attachment");
        store.SaveMount("2");
        mount = OpenMount(3);
        ApproveMount();
        store.Mapping("attachment", "remove", "--selector-role", "attachment", "--selector-revision", "1", "--expected-revision", "1");
        Check(!Render(9, forbidden) && Compose(9, out _) && store.Mapping("selector", "load")["path_0"] == "Ordinary",
              "attachment removal preserves mount and default selector");
        var attachmentEdit = store.Mapping("selector", "load", "--selector-role", "attachment");
        attachmentEdit["path_1"] = "DifferentMarker";
        string editFile = Path.Combine(root, "attachment-edit.yaml");
        FlatYaml.Write(editFile, attachmentEdit);
        Check(store.Mapping("selector", "save", "--selector-role", "attachment", "--input", editFile)["revision"] == "2" &&
              Compose(10, out _) && store.MountSelector()["revision"] == "1",
              "editing the attachment selector neither revokes nor rewrites the mount");
        Check(rig.Bone.transform.PoseWrites == 0 && held.Leaf.transform.localPosition == new Vector3(0, 0, 0),
              "no lasting writes to either target");
        Console.WriteLine("Distinct selector roles survived restart, independent respawn and removal.");
    }
}
