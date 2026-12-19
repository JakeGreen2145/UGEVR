using System.Diagnostics;
using System.Text.Json;

if (args.Length is not (0 or 2)) throw new ArgumentException("Expected [CAMERA_EXE GRAPHICS_EXE]");
var temp = Directory.CreateTempSubdirectory("hosted-capabilities-");
try
{
    // A native apphost supplies the selected PE header. Nothing inside the
    // mock player directory is executed or added to the assembly search path.
    string exe = Path.Combine(temp.FullName, "Sample.exe");
    File.Copy(Environment.ProcessPath!, exe);
    string interop = temp.CreateSubdirectory("BepInEx/interop").FullName;
    string core = Path.Combine(interop, "UnityEngine.CoreModule.dll");
    File.Copy(Path.Combine(AppContext.BaseDirectory, "fixture.bin"), core);
    var synthetic = await Inspect(exe);
    var targets = Check(synthetic, "render_targets", "unavailable", "required_wrapper_gap", 20);
    Body(targets, ".ctor", "throwing_stub");
    Body(targets, "Create", "other_il");
    Body(targets, "IsCreated", "throwing_stub");
    Body(targets, "Release", "not_observed");
    Body(targets, "get_active", "other_il");
    Body(targets, "set_active", "not_observed");
    Body(targets, "get_targetTexture", "no_il_body");
    Body(targets, "set_targetTexture", "not_observed");
    Body(targets, "set_antiAliasing", "not_observed");
    Check(synthetic, "object_lifetime", "unverified", "invocation_not_established", 2);
    Check(synthetic, "render_scheduler", "unavailable", "required_wrapper_gap", 5);
    Check(synthetic, "scene_callbacks", "unavailable", "required_wrapper_gap", 6);
    File.WriteAllBytes(core, [0, 1, 2]);
    Body(Check(await Inspect(exe), "render_targets", "unavailable", "core_wrapper_unavailable", 20),
         "Create", "unknown");
    if (args.Length == 2)
    {
        var camera = await Inspect(Path.GetFullPath(args[0]));
        var graphics = await Inspect(Path.GetFullPath(args[1]));
        Check(camera, "render_scheduler", "unavailable", "required_wrapper_gap", 5);
        Check(camera, "scene_callbacks", "unavailable", "required_wrapper_gap", 6);
        Check(graphics, "render_scheduler", "supported", "wrapper_markers_observed", 5);
        Check(graphics, "scene_callbacks", "supported", "wrapper_markers_observed", 6);
        var rows = Check(graphics, "render_targets", "unverified", "invocation_not_established", 20);
        Body(rows, ".ctor", "runtime_invoke_marker");
        Body(rows, "Release", "runtime_invoke_marker");
        Body(rows, "get_maxTextureSize", "other_il");
        Check(graphics, "object_lifetime", "unverified", "invocation_not_established", 2);
        Console.WriteLine("Retained camera and graphics wrapper reports passed.");
    }
    if (File.Exists(Path.Combine(temp.FullName, "unexpected-execution"))) throw new Exception("Fixture executed.");
    Console.WriteLine("Hosted capability inspection controls passed.");
}
finally { temp.Delete(true); }

async Task<JsonElement> Inspect(string exe)
{
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = temp.FullName, UseShellExecute = false, RedirectStandardOutput = true,
        ArgumentList = { Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"),
                         "inspect", "--game-exe", exe, "--format", "json" }
    };
    using var child = Process.Start(start)!;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    string output = await child.StandardOutput.ReadToEndAsync(timeout.Token);
    await child.WaitForExitAsync(timeout.Token);
    if (child.ExitCode != 0) throw new Exception($"Inspection exited {child.ExitCode}: {output}");
    using var doc = JsonDocument.Parse(output);
    var adapter = doc.RootElement.GetProperty("engine_adapter");
    var facts = adapter.GetProperty("il2_cpp");
    if (facts.GetProperty("launch_supported").GetBoolean() ||
        adapter.GetProperty("native_callability").GetString() != "unobserved" ||
        facts.GetProperty("interop_methods").GetArrayLength() != 21)
        throw new Exception("Unexpected inspection contract.");
    return facts.GetProperty("hosted_capabilities").Clone();
}

static JsonElement Check(JsonElement report, string group, string status, string reason, int count)
{
    var capability = report.GetProperty(group);
    var rows = capability.GetProperty("required_methods");
    if (capability.GetProperty("wrapper_status").GetString() != status ||
        capability.GetProperty("reason").GetString() != reason ||
        capability.GetProperty("native_callability").GetString() != "unobserved" ||
        rows.GetArrayLength() != count) throw new Exception(capability.ToString());
    return rows;
}

static void Body(JsonElement rows, string method, string expected)
{
    var row = rows.EnumerateArray().Single(r =>
        r.GetProperty("signature").GetString()!.Contains("::" + method + "(", StringComparison.Ordinal));
    if (row.GetProperty("body").GetString() != expected) throw new Exception(row.ToString());
}
