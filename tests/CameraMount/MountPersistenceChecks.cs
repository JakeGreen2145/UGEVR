using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Ugevr;
using UGEVR.Controller;
using UnityEngine;
using Vec = System.Numerics.Vector3;

static class MountPersistenceChecks
{
    const string Game = "assigned:faf90c9b-76c7-4168-8aaf-7d8015971f4c";
    static readonly string AssemblyPath = typeof(CameraMount).Assembly.Location;
    static readonly string Build = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(AssemblyPath)));
    static readonly RigidPose Head = new(new Position(2, 0, 1), Orientation.Identity);
    static readonly RigidPose Left = new(new Position(-.125, 0, 0), Orientation.Identity);
    static readonly RigidPose Right = new(new Position(.125, 0, 0), Orientation.Identity);

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    internal static string RunDotnet(int expectedExit, params string[] args)
    {
        var (exit, stdout) = InvokeDotnet(args);
        Check(exit == expectedExit, "Camera mount command failed: " + stdout);
        return stdout;
    }

    internal static (int Exit, string Output) InvokeDotnet(params string[] args)
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            process.Kill();
            process.WaitForExit();
            throw new TimeoutException("Camera mount offline subprocess timed out.");
        }
        return (process.ExitCode, stdout.GetAwaiter().GetResult());
    }

    sealed class Store(string cli, string directory)
    {
        internal Dictionary<string, string> Select(params string[] args) => Call(0, args);

        internal Dictionary<string, string> Call(int exit, params string[] args)
        {
            return FlatYaml.Parse(RunDotnet(exit, [
                cli, "selector", ..args, "--storage-root", directory, "--game-id", Game, "--build-sha256", Build
            ]));
        }

        internal Dictionary<string, string> Save(long selector, long expected, int exit = 0,
                                                string rotation = "0,0,0,1") =>
            Call(exit, "mount", "save", "--selector-revision", Number(selector), "--expected-revision", Number(expected),
                 "--offset-world", "0.5,0.25,0.125", "--rotation-xyzw", rotation);

        internal Dictionary<string, string> ReadMount()
        {
            var record = Select("mount", "load");
            return record.ContainsKey("removed") ? null : record;
        }

        internal CameraMount Open()
        {
            var mount = ReadMount();
            if (mount == null) return null;
            var selector = Select("load");
            return new CameraMount(Thread.CurrentThread, Game, Build, selector, Parse(selector["revision"]),
                mount, Parse(mount["revision"]), () => Select("load"), ReadMount);
        }

        static long Parse(string value) => long.Parse(value, CultureInfo.InvariantCulture);
        static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    }

    static (GameObject Root, GameObject Bone) Spawn(int lifetime, float rootX)
    {
        var scene = new UnityEngine.SceneManagement.Scene("MountRoom", lifetime);
        var root = new GameObject("Rig") { scene = scene };
        var bone = new GameObject("Camera/Bone", root) { scene = scene };
        root.transform.LocalPosition = new Vec(rootX, 20, 30);
        bone.transform.LocalPosition = new Vec(1, 2, 3);
        return (root, bone);
    }

    static bool Compose(CameraMount mount, GameObject[] roots, long frame, out RigidPose left, out RigidPose right)
    {
        return mount.TryComposeStereo(roots, frame, frame, true, Head, Left, Right,
            new TrackingOrigin(), 2, true, out left, out right);
    }

    static void CheckStereo(CameraMount mount, GameObject[] roots, long frame, double rootX)
    {
        Check(Compose(mount, roots, frame, out var left, out var right), "approved persisted mount did not compose");
        Check(left.Position.Equals(new Position(rootX + 5.25, 22.25, 35.125)) &&
              right.Position.Equals(new Position(rootX + 5.75, 22.25, 35.125)),
              "persisted local offset and eye separation must match independent expected positions");
    }

    internal static void Reload(string cli, string directory)
    {
        var store = new Store(cli, directory);
        var mount = store.Open();
        Check(mount != null, "relaunch loads the actual persisted camera mount record");
        // A fresh process and wrappers begin without a live approval.
        var scene = Spawn(10, 10);
        var roots = new[] { scene.Root };
        Check(!Compose(mount, roots, 1, out _, out _), "relaunch does not restore an approval");
        Check(mount.ResolveTarget(roots, out var target) == AuthoringStatus.Unique &&
              target.Selector.Path[1] == "Camera/Bone" && mount.TryAttach(roots, target), "relaunch resolves exact bone");
        CheckStereo(mount, roots, 1, 10);

        var replacement = Spawn(11, 20);
        var nextRoots = new[] { replacement.Root };
        Check(!Compose(mount, nextRoots, 2, out _, out _) && !mount.TryAttach(nextRoots, target) &&
              replacement.Bone.transform.PositionReads == 0, "old live approval does not follow the respawn");
        replacement.Root.transform.Children.Remove(replacement.Bone.transform);
        Check(mount.ResolveTarget(nextRoots, out _) == AuthoringStatus.Missing, "missing respawn target");
        replacement.Root.transform.Children.Add(replacement.Bone.transform);
        var duplicate = new GameObject("Camera/Bone", replacement.Root) { scene = replacement.Root.scene };
        Check(mount.ResolveTarget(nextRoots, out _) == AuthoringStatus.Ambiguous &&
              !Compose(mount, nextRoots, 2, out _, out _), "ambiguous respawn target");
        duplicate.name = "Other";
        Check(!Compose(mount, nextRoots, 2, out _, out _) &&
              mount.ResolveTarget(nextRoots, out var renewed) == AuthoringStatus.Unique &&
              mount.TryAttach(nextRoots, renewed), "respawn requires renewed approval");
        CheckStereo(mount, nextRoots, 2, 20);
        Check(scene.Bone.transform.PoseWrites == 0 && replacement.Bone.transform.PoseWrites == 0,
              "neither gameplay anchor was mutated");
        Console.WriteLine("Persisted mount relaunched and rebound through a fresh offline host.");
    }

    internal static void Run(string cli, string directory)
    {
        string profiles = Path.Combine(directory, "persistent-mount-profiles");
        var store = new Store(cli, profiles);
        string proposal = Path.Combine(directory, "persistent-mount-selector.yaml");
        var fields = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["game_id"] = Game, ["build_sha256"] = Build, ["revision"] = "0",
            ["scene_name"] = "MountRoom", ["path_count"] = "2", ["path_0"] = "Rig", ["path_1"] = "Camera/Bone",
            ["component_type"] = typeof(Transform).AssemblyQualifiedName
        };
        FlatYaml.Write(proposal, fields);
        Check(store.Select("save", "--input", proposal)["revision"] == "1", "persist exact bone selector");
        store.Save(2, 0, exit: 2);
        store.Save(1, 0, exit: 2, rotation: "0,1,0,1");
        var saved = store.Save(1, 0);
        Check(saved["revision"] == "1" && store.Select("mount", "load").SequenceEqual(saved), "persist mount");
        store.Save(1, 0, exit: 2);
        string relaunched = RunDotnet(0, AssemblyPath, "--reload-saved-mount", cli, profiles);
        Check(relaunched.Contains("Persisted mount relaunched and rebound"), "fresh-process acceptance marker");

        var live = store.Open();
        var scene = Spawn(12, 30);
        var roots = new[] { scene.Root };
        Check(live.ResolveTarget(roots, out var target) == AuthoringStatus.Unique && live.TryAttach(roots, target),
              "approve before unsave");
        var tombstone = store.Select("mount", "unsave", "--expected-revision", "1");
        Check(tombstone["revision"] == "2" && tombstone["removed"] == "true" && store.Open() == null &&
              !Compose(live, roots, 1, out _, out _) && store.Select("load")["revision"] == "1",
              "unsave revokes live mount without removing selector");
        store.Save(1, 1, exit: 2);
        Check(store.Save(1, 2)["revision"] == "3", "explicit save after tombstone advances the revision");
        var revised = store.Open();
        Check(revised.ResolveTarget(roots, out target) == AuthoringStatus.Unique && revised.TryAttach(roots, target),
              "approve the restored mount before changing the primary selector");
        FlatYaml.Write(proposal, new(fields) { ["revision"] = "1", ["component_type"] = typeof(Gameplay).AssemblyQualifiedName });
        Check(store.Select("save", "--input", proposal)["revision"] == "2" &&
              !Compose(revised, roots, 1, out _, out _), "selector edits retire the old binding");
        store.Save(2, 3, exit: 2);
        Check(store.Select("mount", "load")["revision"] == "3", "wrong type leaves old stored revision");
        FlatYaml.Write(proposal, new(fields) { ["revision"] = "2", ["component_type"] = "" });
        Check(store.Select("save", "--input", proposal)["revision"] == "3" &&
              store.Save(3, 3)["component_type"] == "", "explicit GameObject selection and save");
        Console.WriteLine(relaunched.TrimEnd());
    }
}
