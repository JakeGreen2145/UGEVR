using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using UGEVR.Frontend;

static class DesktopSmoke
{
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
        Console.WriteLine("PASS " + reason);
    }

    static async Task Main()
    {
        var root = Directory.CreateTempSubdirectory("UGEVR desktop ");
        Environment.SetEnvironmentVariable("UGEVR_FRONTEND_HOME", Path.Combine(root.FullName, "preferences"));
        Environment.SetEnvironmentVariable("UGEVR_EPIC_MANIFESTS", null);
        try
        {
            var steam = root.CreateSubdirectory("Steam");
            var apps = steam.CreateSubdirectory("steamapps");
            var game = apps.CreateSubdirectory("common/Example");
            game.CreateSubdirectory("Example_Data");
            File.WriteAllText(Path.Combine(game.FullName, "Example.exe"), "");
            File.WriteAllText(Path.Combine(game.FullName, "UnityPlayer.dll"), "");
            File.WriteAllText(Path.Combine(apps.FullName, "appmanifest_100.acf"),
                """ "AppState" { "appid" "100" "name" "Example" "installdir" "Example" "StateFlags" "4" } """);
            using var agent = new DesktopAgent();
            var target = new DesktopAgent.Target(root.CreateSubdirectory("agent").FullName,
                Guid.NewGuid().ToString("N"), root.FullName, "steam:100");
            agent.Action(target, "send", null, "Offline message", false);
            var snapshot = JsonSerializer.SerializeToElement(agent.Snapshot(target));
            Check(snapshot.GetProperty("rows")[0].GetProperty("text").GetString() == "Offline message" &&
                !snapshot.GetProperty("running").GetBoolean(), "Agent Studio chat without starting a provider");
            string? previous = null;
            foreach (bool windows in new[] { true, false })
            {
                var data = root.CreateSubdirectory(windows ? "windows" : "linux");
                var manager = new DesktopGameManager(data.FullName, root.FullName, steam.FullName, windows: windows);
                using var app = new DesktopApp(manager);
                app.Start();
                using var http = new HttpClient { BaseAddress = new Uri(app.Url) };
                Check((await http.GetAsync("/api/library")).StatusCode == HttpStatusCode.Forbidden, "session token required");
                string html = (await http.GetStringAsync(app.Url)).Replace(app.Token, "TOKEN");
                Check(html.Contains("UGEVR — VR Launcher") && (previous == null || previous == html), "one shared desktop document");
                Check(html.Contains("id=\"view-library\" class=\"view active\"") && html.Contains("Back to Library") &&
                    html.Contains("kind=banner") && html.Contains("Movement reference"), "library first and game details");
                previous = html;
                http.DefaultRequestHeaders.Add("X-UGEVR-Token", app.Token);
                Task<HttpResponseMessage> Post(string url, object body) => http.PostAsync(url, new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"));
                var library = await http.GetFromJsonAsync<JsonElement>("/api/library");
                Check(library.GetProperty("platform").GetString() == (windows ? "windows" : "linux"), "platform capabilities");
                Check(library.GetProperty("games")[0].GetProperty("game_id").GetString() == "steam:100", "fixture game discovery");
                var manifest = Path.Combine(apps.FullName, "appmanifest_100.acf");
                var original = File.ReadAllText(manifest);
                File.WriteAllText(manifest, original.Replace("Example", "Moved"));
                Check(manager.FindGame("steam:100") != null, "selection reuses the discovery snapshot");
                var refreshed = await http.GetFromJsonAsync<JsonElement>("/api/library?refresh=1");
                Check(refreshed.GetProperty("games").GetArrayLength() == 0, "refresh invalidates stale discovery");
                File.WriteAllText(manifest, original);
                await http.GetFromJsonAsync<JsonElement>("/api/library?stream=1&refresh=1");
                await http.GetFromJsonAsync<JsonElement>("/api/library");
                var selected = new { game_id = "steam:100" };
                (await Post("/api/library/select", selected)).EnsureSuccessStatusCode();
                var profile = await http.GetFromJsonAsync<JsonElement>("/api/profile/steam:100");
                Check(profile.GetProperty("settings").GetArrayLength() > 0, "shared profile schema");
                (await Post("/api/profile/steam:100", new { setting = "Tracking.UnitsPerMeter", value = "2" })).EnsureSuccessStatusCode();
                async Task Save(string key, string value) =>
                    (await Post("/api/profile/steam:100", new { setting = key, value })).EnsureSuccessStatusCode();
                await Save("Tracking.CameraSlot", "1");
                await Save("Motion.Turn", "smooth");
                await Save("Motion.Movement", "head");
                var store = new UGEVR.Controller.ProfileStore(manager.ProfilesRoot, "steam:100");
                var fields = new Dictionary<string, string>();
                UGEVR.Controller.SteamOsBridge.ApplyDesktopProfile(fields, store, Path.Combine(game.FullName, "Example.exe"));
                Check(fields["requested_camera_offset"] == "1:0,150,0" &&
                    fields["requested_Motion_Turn"] == "smooth" && fields["requested_Motion_Movement"] == "head",
                    "launch uses camera and comfort choices");
                await Save("Tracking.CameraPreset1", "0,90,0");
                await Save("Tracking.CameraSlot", "2");
                await Save("Tracking.CameraSlot", "1");
                var values = store.Resolve(null, null).Values;
                Check(values["Tracking.CameraPreset1"].Value == "0,90,0" &&
                    values["Tracking.CameraPreset2"].Value == "0,-50,0", "preserve personalized heights");
                Check(html.Contains("Stereo portal") && values["Rendering.PortalMode"].Value == "false",
                    "stereo portal is an opt-in launch profile");
                await Save("LaunchProfile", "stereo-portal");
                values = store.Resolve(null, null).Values;
                Check(values["Rendering.PortalMode"].Value == "true" &&
                    values["Rendering.PortalWidthMeters"].Value == "1.8" &&
                    values["Rendering.PortalHeightMeters"].Value == "1.0125" &&
                    values["Rendering.PortalDistanceMeters"].Value == "2" &&
                    values["Rendering.PortalLockMode"].Value == "world-locked", "default stereo portal geometry");
                await Save("Rendering.PortalDistanceMeters", "3");
                await Save("LaunchProfile", "0");
                Check(store.Resolve(null, null).Values["Rendering.PortalMode"].Value == "false",
                    "switching to a camera profile disables the portal");
                await Save("LaunchProfile", "stereo-portal");
                values = store.Resolve(null, null).Values;
                Check(values["Rendering.PortalDistanceMeters"].Value == "3" &&
                    values["Tracking.CameraPreset1"].Value == "0,90,0" && values["Motion.Turn"].Value == "smooth",
                    "portal selection preserves geometry, camera presets and comfort");
                var inspect = await http.GetFromJsonAsync<JsonElement>("/api/game/steam:100/inspect");
                Check(!inspect.GetProperty("preflight_ready").GetBoolean(), "invalid player cannot launch");
                Check(inspect.GetProperty("preflight").TryGetProperty("proton", out _) != windows, "platform-specific inspection");
                if (windows)
                {
                    Check((await http.GetAsync("/api/agent?run_id=stale")).StatusCode == HttpStatusCode.BadRequest &&
                        (await Post("/api/agent", new { run_id = "stale", operation = "start" })).StatusCode == HttpStatusCode.BadRequest,
                        "reject agent requests without an active matching session");
                    foreach (string path in new[] { "/api/steam/register-app", "/api/steam/enable", "/api/steam/disable", "/api/launch" })
                        Check((await Post(path, selected)).StatusCode == HttpStatusCode.BadRequest, "reject " + path);
                }
                Check(!Directory.Exists(manager.SessionsRoot), "inspection and refused operations create no sessions");
            }
        }
        finally { root.Delete(true); }
    }
}
