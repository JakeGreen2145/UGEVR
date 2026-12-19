using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static async Task<int> ImportProfile(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("archive", "game-id", "storage-root", "build-sha256", "keep-shared");
        foreach (var key in new[] { "archive", "storage-root" })
            if (!Path.IsPathFullyQualified(options.Required(key)))
                throw new ArgumentException($"Use an absolute path for --{key}.");

        var (code, text) = await Query(["profile", "inspect-package", .. arguments]);
        var plan = FlatYaml.Parse(text);
        if (code != 0) throw new IOException(plan.GetValueOrDefault("error", "Inspection failed."));
        if (plan["schema_version"] != "1" || plan["package_schema_version"] is not ("1" or "2") ||
            plan["change"] is not ("replace" or "install" or "unchanged"))
            throw new FormatException("Unsupported package plan.");
        bool componentPackage = plan["package_schema_version"] == "2";
        preferences.Field("Destination", componentPackage ? ComponentScopePath(options, "storage-root") : Display(options.Required("storage-root")));
        preferences.Field("Game", Display(plan["game_id"]));
        preferences.Field("Build", plan["build_sha256"]);
        preferences.Field("Shared profile", Display(plan["shared_profile"]));
        preferences.Field("Operation", plan["change"]);
        if (!componentPackage && plan["executable_components"] != "none")
            throw new FormatException("Unsupported executable contents in a v1 package.");
        if (componentPackage)
        {
            preferences.Field("Archive path", ComponentScopePath(options, "archive"));
            ShowExecutableComponents(plan, showSelections: false);
            Console.WriteLine("Publisher trust is unverified. Import saves only settings and cannot authorize execution. Use review-components separately.");
        }
        bool keeping = plan.TryGetValue("keep_shared", out var kept);
        if (!keeping && plan["change"] == "unchanged") return 0;
        if (keeping) preferences.Field("Keep installed values", Display(kept!));

        Console.WriteLine("Shared settings only. Personal overrides remain in effect. No running session changes.");
        var fields = plan.Keys.Where(k => k.StartsWith("incoming_", StringComparison.Ordinal)).Order().ToArray();
        foreach (var key in fields)
        {
            var name = key["incoming_".Length..];
            string change = keeping
                ? $"current {plan["current_" + name]}, package {plan[key]}, result {plan["result_" + name]}"
                : $"{plan["current_" + name]} -> {plan[key]}";
            preferences.Field(name.Replace('_', '.'), Display($"{change} ({plan[name + "_apply"]})"));
        }
        if (plan["change"] == "unchanged") return 0;
        if (fields.Length == 0) Console.WriteLine("No setting values differ. The shared file or its formatting will change.");
        var confirmation = (componentPackage ? "IMPORT SETTINGS " : "IMPORT ") + plan["game_id"];
        Console.WriteLine($"Type {confirmation} to continue.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Import cancelled.");
            return 0;
        }
        var (exit, result) = await Query(["profile", "import", .. arguments, "--expected-plan", plan["plan_sha256"]]);
        var receipt = FlatYaml.Parse(result);
        if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "Import failed."));
        if (receipt["config_sha256"] != plan["config_sha256"] || receipt["shared_profile"] != plan["shared_profile"] ||
            (componentPackage && (receipt["package_sha256"] != plan["package_sha256"] || receipt["execution_authorized"] != "false")))
            throw new IOException("Unexpected import receipt. Inspect shared settings before retrying.");
        Console.WriteLine("Shared settings imported.");
        if (receipt.TryGetValue("rollback_id", out var id)) preferences.Field("Rollback ID", id);
        return 0;
    }
}
