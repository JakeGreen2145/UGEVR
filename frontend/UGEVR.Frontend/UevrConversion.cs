using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static async Task<int> ConvertUevrProfile(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("uevr-config", "archive", "game-id", "build-sha256", "profile-id");
        foreach (var key in new[] { "uevr-config", "archive" })
            if (!Path.IsPathFullyQualified(options.Required(key)))
                throw new ArgumentException($"Use an absolute path for --{key}.");

        const string setting = "OpenXR_ResolutionScale";
        string[] selection = [.. arguments, "--select-setting", setting];
        var (code, text) = await Query(["profile", "inspect-uevr", .. selection]);
        var plan = FlatYaml.Parse(text);
        if (code != 0) throw new IOException(plan.GetValueOrDefault("error", "UEVR inspection failed."));
        if (plan["schema_version"] != "1" || plan["source_setting"] != setting ||
            plan["executable_components"] != "none")
            throw new FormatException("Unsupported UEVR conversion plan.");

        preferences.Field("Source", Display(options.Required("uevr-config")));
        preferences.Field("ZIP destination", Display(plan["archive_path"]));
        preferences.Field("Game", Display(plan["game_id"]));
        preferences.Field("Build", plan["build_sha256"]);
        preferences.Field("Shared profile", plan["shared_profile"]);
        preferences.Field("Available mapping", $"{setting} -> {plan["target_setting"]} = {plan["target_value"]}");
        preferences.Field("Unsupported settings", plan["unsupported_count"]);
        if (plan["unsupported_count"] != "0")
            Console.WriteLine("Excluded from the ZIP: " + Display(plan["unsupported_settings"]));

        const string confirmation = "CONVERT " + setting;
        Console.WriteLine($"Type {confirmation} to select this setting and create the ZIP.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Conversion cancelled.");
            return 0;
        }

        var (exit, result) = await Query(["profile", "convert-uevr", .. selection, "--expected-plan", plan["plan_sha256"]]);
        var receipt = FlatYaml.Parse(result);
        if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "UEVR conversion failed."));
        if (receipt["plan_sha256"] != plan["plan_sha256"] || receipt["config_sha256"] != plan["config_sha256"])
            throw new IOException("Unexpected conversion receipt. Inspect the ZIP before retrying.");
        Console.WriteLine("Settings ZIP created. Use import-profile to review it against your profile store.");
        return 0;
    }
}
