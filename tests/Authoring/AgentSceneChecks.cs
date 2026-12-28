using System;
using System.Linq;
using System.Text.Json;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

static class AgentSceneChecks
{
    internal static void Run()
    {
        var root = new GameObject("Rig");
        var item = new GameObject("Gun/A") { tag = "Weapon", layer = 7 };
        var duplicate = new GameObject("Gun/A") { activeInHierarchy = false };
        root.transform.Children.AddRange([duplicate, item]);
        duplicate.transform.parent = item.transform.parent = root.transform;
        item.transform.position = new Vector3(0, 0, 4);
        var renderer = new MeshRenderer { gameObject = item, Shared = [
            new Material { name = "Paint", shader = new Shader { name = "Lit" } }] };
        item.Attached.AddRange([renderer, new Canvas { gameObject = item }, new Camera { gameObject = item },
            new Player { gameObject = item }]);
        SceneManager.Scenes = [root.scene, new Scene("Unloaded", 2, false), new Scene("Extra", 3)];
        SceneManager.Roots[1] = [root];
        SceneManager.Roots[3] = [new GameObject("Extra Gun") { scene = SceneManager.Scenes[2] }];
        var filter = new AgentSceneQuery(AgentJson.Parse("""
            {"component_contains":"renderer", "name_contains":"gun", "radius_meters":2, "layer":7, "tag":"Weapon"}
            """));
        var results = new AuthoringBrowser.AgentScan(filter, Vector3.zero, 2, item, "RightHand").Run();
        if (results.Count != 1 || filter.Scanned != 4 || filter.Truncated ||
            (string)results[0]["mounted_anchor"] != "RightHand") throw new Exception("Loaded scene scan");
        var selector = (AgentJson)results[0]["selector"];
        var inspect = new AgentSceneQuery(AgentJson.Parse(new AgentJson { { "inspect_selector", selector } }.ToString()));
        Player.SideEffects = 0;
        var detail = new AuthoringBrowser.AgentScan(inspect, Vector3.zero, 1, null, null).Run().Single();
        using var json = JsonDocument.Parse(detail.ToString());
        var components = json.RootElement.GetProperty("components");
        if (components[1].GetProperty("renderer").GetProperty("materials")[0].GetProperty("shader").GetString() != "Lit" ||
            components[2].GetProperty("canvas").GetProperty("sorting_order").GetInt32() != 0 ||
            components[3].GetProperty("camera").GetProperty("fov").GetDouble() != 60 ||
            Player.SideEffects != 0 || renderer.MaterialWrites != 0) throw new Exception("Unsafe or incomplete deep inspection");

        SceneManager.Scenes = [root.scene];
        SceneManager.Roots[1] = Enumerable.Range(1, 4200).Select(i => {
            var obj = new GameObject("Object " + i);
            obj.transform.position = new Vector3(0, 0, (4096 - i) / 100f);
            return obj;
        }).ToArray();
        var query = new AgentSceneQuery(new AgentJson());
        var nearby = new AuthoringBrowser.AgentScan(query, Vector3.zero, 1, null, null) { Nearby = true }.Run();
        if (nearby.Count != 48 || query.Scanned != 4096 || !query.Truncated ||
            (string)nearby[0]["name"] != "Object 4096" || (double)nearby[47]["distance"] > .48)
            throw new Exception("Nearest 48 must be chosen within the visit budget");
        query = new AgentSceneQuery(new AgentJson());
        if (new AuthoringBrowser.AgentScan(query, Vector3.zero, 1, null, null).Run().Count != 100 || !query.Truncated)
            throw new Exception("Result limit");
        SceneManager.Roots.Clear();
        SceneManager.Scenes = [];
        Console.WriteLine("Agent scene inspection, filters and budgets passed");
    }
}
