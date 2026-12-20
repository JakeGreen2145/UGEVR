using System;
using System.Threading;
using Ugevr;
using UnityEngine;

static class OwnershipProbeChecks
{
    internal static void Run()
    {
        var thread = Thread.CurrentThread;
        var browser = new AuthoringBrowser(thread, true);
        var root = new GameObject("Ownership");
        var shared = new Material { color = new(1, 0, 0, 1) };
        var replacement = new Material { color = new(0, 1, 0, 1) };
        var foreign = new Material { color = new(0, 0, 1, 1) };
        var meshes = new MeshRenderer[3];
        var owners = new RebindingVisualAttachment[3];
        const string game = "steam:383870";
        string build = new('a', 64);
        for (int i = 0; i < meshes.Length; i++)
        {
            string name = "Selected" + i;
            var node = new GameObject(name, root);
            node.transform.localPosition = new(i, 0, 0);
            var mesh = new MeshRenderer { gameObject = node, sharedMaterials = new[] { shared, shared } };
            node.Attached.Add(mesh);
            meshes[i] = mesh;
            var selector = new AuthoringSelector("Map", new[] { "Ownership", name });
            var reviewed = $"""
                schema_version: "1"
                game_id: "{game}"
                build_sha256: "{build}"
                scene_name: "Map"
                path_count: "2"
                path_0: "Ownership"
                path_1: "{name}"
                component_type: ""
                kind: "visual_attachment_snapshot"
                selector_revision: "1"
                selector_sha256: "{build}"
                rule_revision: "1"
                calibration_revision: "1"
                source: "Hmd"
                offset_world: "0,0,0"
                rotation_xyzw: "0,0,0,1"
                """;
            owners[i] = new RebindingVisualAttachment(thread, reviewed, game, build, selector,
                1, 1, 1, VisualSource.Hmd, () => reviewed);
        }
        AttachmentOwnershipProbe.Run(browser, new[] { root }, meshes, owners, shared, replacement, foreign, node =>
        {
            if (!ReferenceEquals(node, meshes[1].gameObject)) throw new InvalidOperationException("wrong destruction target");
            root.transform.Children.Remove(node.transform);
            node.Dead = meshes[1].Dead = true;
        }, Console.WriteLine);
        if (root.transform.Writes != 0) throw new InvalidOperationException("fixture root was modified");
    }
}
