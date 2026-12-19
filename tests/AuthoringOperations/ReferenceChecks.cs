using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ugevr;
using UnityEngine;
using S = Ugevr.AuthoringReferenceStatus;

static class ReferenceChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        const string game = "steam:383870";
        var build = new string('a', 64);
        var fields = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["kind"] = "mesh_probe_anchor", ["game_id"] = game,
            ["build_sha256"] = build, ["revision"] = "1", ["scene_name"] = "Map",
            ["renderer_path_count"] = "2", ["renderer_path_0"] = "Rig", ["renderer_path_1"] = "Mesh",
            ["anchor_path_count"] = "2", ["anchor_path_0"] = "Rig", ["anchor_path_1"] = "Light/Anchor"
        };
        var reviewed = AuthoringReferenceRecord.Read(fields);
        var root = new GameObject("Rig");
        var mesh = new GameObject("Mesh");
        var anchor = new GameObject("Light/Anchor");
        root.transform.Children.Add(mesh);
        root.transform.Children.Add(anchor);
        var renderer = new MeshRenderer { gameObject = mesh };
        mesh.Attached.Add(new Player());
        var roots = new[] { root };
        var thread = Thread.CurrentThread;
        var browser = new AuthoringBrowser(thread, true);
        AuthoringReferenceRecord current = reviewed;
        int storeReads = 0;
        Action duringLoad = null;
        var edit = new AuthoringReferenceEdit(browser, thread, game, build,
            () => { ++storeReads; duringLoad?.Invoke(); return current; }, explicitlyEnabled: true);

        Check(edit.Preview(roots, reviewed, out _) == S.WrongType, "wrong renderer type");
        mesh.Attached.Add(renderer);
        anchor.name = "Missing";
        Check(edit.Preview(roots, reviewed, out _) == S.Missing, "missing anchor");
        anchor.name = "Light/Anchor";
        var other = new GameObject(anchor.name);
        root.transform.Children.Add(other);
        Check(edit.Preview(roots, reviewed, out _) == S.Ambiguous, "ambiguous anchor path");
        root.transform.Children.RemoveAt(2);
        var duplicateRenderer = new MeshRenderer { gameObject = mesh };
        mesh.Attached.Add(duplicateRenderer);
        Check(edit.Preview(roots, reviewed, out _) == S.Ambiguous, "ambiguous renderer component");
        mesh.Attached.RemoveAt(3);
        var wrongBuild = AuthoringReferenceRecord.Read(new Dictionary<string, string>(fields)
            { ["build_sha256"] = new string('b', 64) });
        Check(edit.Preview(roots, wrongBuild, out _) == S.StaleIdentity, "wrong build");
        var off = new AuthoringReferenceEdit(browser, thread, game, build, () => reviewed);
        Check(off.Preview(roots, reviewed, out _) == S.Disabled, "opt-in required");

        AuthoringReferencePreview Preview()
        {
            Check(edit.Preview(roots, reviewed, out var preview) == S.Previewed, "preview typed reference");
            return preview;
        }

        var command = Preview();
        Check(renderer.AnchorReads == 0 && renderer.Writes == 0 && storeReads == 0, "preview is read-only");
        Check(Task.Run(() => edit.Apply(roots, command)).GetAwaiter().GetResult() == S.WrongThread,
              "apply on Unity thread only");
        anchor.transform.Dead = true;
        Check(edit.Apply(roots, command) == S.Destroyed && renderer.Writes == 0, "destroyed after preview");
        anchor.transform.Dead = false;
        Check(edit.Apply(roots, command) == S.StaleIdentity, "consumed destroyed command");

        command = Preview();
        root.scene = new("Map", 2);
        Check(edit.Apply(roots, command) == S.StaleIdentity && renderer.Writes == 0, "scene lifetime changed");
        root.scene = new("Map", 1);
        var untypedDuplicate = new GameObject("Mesh");
        command = Preview();
        root.transform.Children.Add(untypedDuplicate);
        int readsBeforeDuplicate = storeReads;
        Check(edit.Apply(roots, command) == S.Ambiguous && renderer.Writes == 0 &&
              storeReads == readsBeforeDuplicate, "duplicate object without the selected component");
        root.transform.Children.RemoveAt(2);
        command = Preview();
        duringLoad = () => root.transform.Children.Add(untypedDuplicate);
        Check(edit.Apply(roots, command) == S.Ambiguous && renderer.Writes == 0 &&
              storeReads == readsBeforeDuplicate + 1, "duplicate introduced during current record read");
        duringLoad = null;
        root.transform.Children.RemoveAt(2);

        command = Preview();
        current = AuthoringReferenceRecord.Read(new Dictionary<string, string>(fields)
            { ["anchor_path_1"] = "Other" });
        Check(edit.Apply(roots, command) == S.StaleIdentity && renderer.Writes == 0, "changed saved path");

        current = reviewed;
        command = Preview();
        Check(edit.Apply(roots, command) == S.Applied && ReferenceEquals(renderer.Anchor, anchor.transform) &&
              renderer.Writes == 1, "typed reference applied once");
        Check(edit.Apply(roots, command) == S.StaleIdentity && renderer.Writes == 1, "cannot replay approval");
        current = AuthoringReferenceRecord.Read(new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["kind"] = "mesh_probe_anchor", ["game_id"] = game,
            ["build_sha256"] = build, ["revision"] = "2", ["removed"] = "true"
        });
        Check(current.Removed && ReferenceEquals(renderer.Anchor, anchor.transform), "unsave leaves live value");
        Check(edit.Restore(roots, command) == S.Restored && renderer.Anchor == null && renderer.Writes == 2,
              "explicit restore after unsave");
        command = Preview();
        Check(edit.Apply(roots, command) == S.StaleIdentity && renderer.Writes == 2, "refuse removed snapshot");

        current = reviewed;
        command = Preview();
        Check(edit.Apply(roots, command) == S.Applied, "apply after new approval");
        renderer.Anchor = other.transform;
        Check(edit.Restore(roots, command) == S.ExternalChange && ReferenceEquals(renderer.Anchor, other.transform) &&
              renderer.Writes == 3, "preserve another writer's reference");
        Console.WriteLine("Typed authoring reference checks passed");
    }
}
