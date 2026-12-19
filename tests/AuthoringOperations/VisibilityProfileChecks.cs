using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using Result = Ugevr.AuthoringRendererResult;

static class VisibilityProfileChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static void Run(string recordFile)
    {
        var fields = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["kind"] = AuthoringVisibilityRecord.Kind,
            ["game_id"] = "steam:383870", ["build_sha256"] = new string('a', 64),
            ["revision"] = "1", ["selector_revision"] = "1", ["mode"] = "hide_eye_color",
            ["scene_name"] = "Map", ["path_count"] = "2", ["path_0"] = "Rig", ["path_1"] = "Body/Inner",
            ["component_type"] = typeof(MeshRenderer).AssemblyQualifiedName
        };
        AuthoringVisibilityRecord Load()
        {
            if (recordFile == null) return AuthoringVisibilityRecord.Read(fields);
            var loaded = new Dictionary<string, string>();
            foreach (string line in File.ReadLines(recordFile))
            {
                int separator = line.IndexOf(':');
                loaded.Add(line[..separator], JsonSerializer.Deserialize<string>(line[(separator + 1)..]));
            }
            return AuthoringVisibilityRecord.Read(loaded);
        }
        var record = Load();
        bool revoked = false;
        int reads = 0;
        AuthoringVisibilityRecord Current() { ++reads; return revoked ? null : Load(); }

        var material = new Material { Id = 41 };
        (GameObject Root, MeshRenderer Body, MeshRenderer Accessory) Scene(int lifetime)
        {
            var root = new GameObject("Rig") { scene = new("Map", lifetime) };
            var body = new GameObject("Body/Inner") { scene = root.scene };
            var accessory = new GameObject("Accessory") { scene = root.scene };
            root.transform.Children.Add(body);
            root.transform.Children.Add(accessory);
            var mesh = new MeshRenderer { Id = 42, gameObject = body, Shadow = ShadowCastingMode.TwoSided,
                Shared = new[] { material, material } };
            var extra = new MeshRenderer { Id = 43, gameObject = accessory, Shared = new[] { material } };
            body.Attached.Add(mesh);
            accessory.Attached.Add(extra);
            return (root, mesh, extra);
        }

        var old = Scene(1);
        var oldRoots = new[] { old.Root };
        var disabled = new AuthoringProfileVisibility(record, record.Game, record.Build, Current);
        Check(disabled.Inspect(oldRoots, out _) == AuthoringStatus.Disabled && reads == 0,
              "default-off does not read the store or mint a handle");
        var host = new AuthoringProfileVisibility(record, record.Game, record.Build, Current, true);
        Action forbidden = () => throw new InvalidOperationException("unexpected draw");
        Check(host.Inspect(oldRoots, out var oldOffer) == AuthoringStatus.Unique &&
              host.Render(oldRoots, AuthoringVisibilityPass.EyeColor, forbidden) == Result.Disabled,
              "reviewing a saved selection is not live approval");
        Check(host.Confirm(oldRoots, oldOffer) == AuthoringStatus.Unique &&
              host.Confirm(oldRoots, oldOffer) == AuthoringStatus.Stale, "live offer consumed once");

        void CheckPasses(GameObject[] roots, MeshRenderer body, MeshRenderer accessory)
        {
            int before = reads, colorDraws = 0, ordinaryDraws = 0;
            void AssertOrdinary()
            {
                Check(!body.Hidden && !accessory.Hidden && body.enabled && body.Shadow == ShadowCastingMode.TwoSided,
                      "ordinary passes observe their original renderer state");
                ++ordinaryDraws;
            }
            foreach (var pass in new[] { AuthoringVisibilityPass.Shadow, AuthoringVisibilityPass.Additional })
            {
                Check(host.Render(roots, pass, forbidden) == Result.Disabled, "scope excludes the ordinary pass");
                AssertOrdinary();
            }
            Check(reads == before && host.Render(roots, AuthoringVisibilityPass.EyeColor, () =>
            {
                Check(body.Hidden && body.enabled && !accessory.Hidden &&
                      body.Shadow == ShadowCastingMode.TwoSided &&
                      ReferenceEquals(body.Shared[0], material) && ReferenceEquals(body.Shared[1], material),
                      "only selected renderer visibility changes inside color draw");
                Check(host.Render(roots, AuthoringVisibilityPass.Shadow, forbidden) == Result.Overlap,
                      "a nested shadow pass must wait for the color scope to end");
                ++colorDraws;
            }) == Result.Rendered, "authorized color draw");
            AssertOrdinary();
            Check(colorDraws == 1 && ordinaryDraws == 3 && body.VisibilityWrites == 2 &&
                  accessory.VisibilityWrites == 0 && body.ShadowWrites == 0 && accessory.ShadowWrites == 0 &&
                  body.MaterialWrites == 0 && accessory.MaterialWrites == 0, "only owned property was borrowed");
        }
        CheckPasses(oldRoots, old.Body, old.Accessory);

        var next = Scene(2);
        var nextRoots = new[] { next.Root };
        Check(host.Render(nextRoots, AuthoringVisibilityPass.EyeColor, forbidden) == Result.InvalidSelection &&
              next.Body.VisibilityWrites == 0, "scene replacement cannot reuse prior approval");
        Check(host.Disable() == AuthoringStatus.Complete, "close the original session");
        var reloaded = Load();
        host = new AuthoringProfileVisibility(reloaded, record.Game, record.Build, Current, true);
        Check(host.Inspect(nextRoots, out var newOffer) == AuthoringStatus.Unique &&
              newOffer.Selector.Path[1] == "Body/Inner" &&
              host.Confirm(nextRoots, oldOffer) == AuthoringStatus.Stale && next.Body.VisibilityWrites == 0 &&
              host.Confirm(nextRoots, newOffer) == AuthoringStatus.Unique, "reload resolves literal path and needs renewal");
        CheckPasses(nextRoots, next.Body, next.Accessory);
        revoked = true;
        Check(host.Render(nextRoots, AuthoringVisibilityPass.EyeColor, forbidden) == Result.Disabled &&
              host.Inspect(nextRoots, out _) == AuthoringStatus.Disabled && next.Body.VisibilityWrites == 2,
              "removed rule is refused without any added writes");
        Console.WriteLine("Saved renderer visibility checks passed.");
    }
}
