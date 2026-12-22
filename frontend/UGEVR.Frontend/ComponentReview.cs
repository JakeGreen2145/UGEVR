using System.Globalization;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static string ComponentScopePath(Options options, string option)
    {
        var path = options.Required(option);
        if (!Path.IsPathFullyQualified(path) ||
            path.Any(c => c == '"' || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new ArgumentException($"Use an absolute, displayable path for --{option}.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows() &&
            (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
             path[Path.GetPathRoot(path)!.Length..].Split('\\').Any(part => part.EndsWith('.') || part.EndsWith(' '))))
            throw new ArgumentException($"Use a standard Windows path without device syntax or trailing dots or spaces for --{option}.");
        return path;
    }

    static string[] ShowExecutableComponents(Dictionary<string, string> review, bool showSelections)
    {
        if (review["publisher_trust"] != "unverified" || review["execution_authorized"] != "false" ||
            !ProfileStore.ValidHash(review["package_sha256"]))
            throw new FormatException("Unsupported executable component review.");
        preferences.Field("Package SHA-256", review["package_sha256"]);
        var kinds = review["executable_components"].Split(',');
        foreach (var kind in kinds)
        {
            if (kind is not ("native" or "managed" or "lua") || !ProfileStore.ValidHash(review[kind + "_sha256"]))
                throw new FormatException("Unsupported executable component.");
            preferences.Field("Executable " + kind, Display($"{review[kind + "_path"]} ({review[kind + "_bytes"]} bytes, SHA-256 {review[kind + "_sha256"]})"));
            if (!showSelections) continue;
            var state = review[kind + "_selection"] switch
            {
                "unselected" when review.GetValueOrDefault(kind + "_selection_reason") == "revoked" =>
                    "revoked. Review and confirm this version to select it again.",
                "unselected" => "unselected at this path.",
                "selected" => "selected for these exact bytes at this path.",
                "stale" => "stale. Review and confirm the current bytes separately.",
                _ => throw new FormatException("Unsupported component selection state.")
            };
            preferences.Field(kind + " selection", state);
        }
        return kinds;
    }

    static async Task<int> ReviewComponents(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("archive", "game-id", "storage-root", "build-sha256", "select");
        var archive = ComponentScopePath(options, "archive");
        var store = ComponentScopePath(options, "storage-root");
        var game = options.Required("game-id");
        var build = options.Required("build-sha256");
        string? kind = options.Has("select") ? options.Required("select") : null;
        if (kind is not (null or "native" or "managed" or "lua"))
            throw new ArgumentException("Use native, managed or lua for --select.");
        string[] scope = ["--archive", archive, "--storage-root", store, "--game-id", game, "--build-sha256", build];
        var (code, text) = await Query(["profile", "inspect-components", .. scope]);
        var review = FlatYaml.Parse(text);
        if (code != 0) throw new IOException(review.GetValueOrDefault("error", "Component review failed."));
        if (review["schema_version"] != "1" || review["archive_path"] != archive ||
            review["game_id"] != game || review["build_sha256"] != build)
            throw new FormatException("Component review scope changed.");

        ShowComponentScope(archive, store, game);
        preferences.Field("Build", build);
        preferences.Field("Shared profile", review["shared_profile"]);
        if (review["package_schema_version"] == "1" && review["executable_components"] == "none")
        {
            if (kind != null) throw new ArgumentException("This package contains settings only.");
            Console.WriteLine("This package contains settings only.");
            return 0;
        }
        if (review["package_schema_version"] != "2") throw new FormatException("Unsupported component package version.");
        var kinds = ShowExecutableComponents(review, showSelections: true);
        Console.WriteLine("Publisher trust is unverified. A selection records an offline choice and cannot authorize execution.");
        if (kind == null) return 0;
        if (!kinds.Contains(kind, StringComparer.Ordinal)) throw new ArgumentException("The requested component is absent from this ZIP.");
        if (review[kind + "_selection"] == "selected") return 0;
        var plan = review[kind + "_plan_sha256"];
        if (!ProfileStore.ValidHash(plan)) throw new FormatException("Invalid component selection plan.");

        var confirmation = "SELECT " + kind;
        Console.WriteLine($"Type {confirmation} to record this exact version at the displayed path.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Component selection cancelled.");
            return 0;
        }
        var (exit, result) = await Query(["profile", "select-component", .. scope,
            "--component", kind, "--expected-plan", plan]);
        var receipt = FlatYaml.Parse(result);
        if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "Component selection failed."));
        if (receipt["selection"] != "selected" || receipt["execution_authorized"] != "false" ||
            receipt["archive_path"] != archive || receipt["component"] != kind || receipt["plan_sha256"] != plan ||
            receipt["package_sha256"] != review["package_sha256"] || receipt[kind + "_sha256"] != review[kind + "_sha256"])
            throw new IOException("Unexpected selection receipt. Review this archive path before retrying.");
        Console.WriteLine("Offline component selection recorded.");
        return 0;
    }

    static async Task<int> RevokeComponent(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("archive", "game-id", "storage-root", "component");
        var archive = ComponentScopePath(options, "archive");
        var store = ComponentScopePath(options, "storage-root");
        var game = options.Required("game-id");
        var kind = options.Required("component");
        if (kind is not ("native" or "managed" or "lua")) throw new ArgumentException("Use native, managed or lua for --component.");
        ShowComponentScope(archive, store, game);
        preferences.Field("Component to revoke", kind);
        Console.WriteLine("Revocation clears the selection and invalidates earlier reviews for this scope, even with the ZIP missing.");
        var confirmation = "REVOKE " + kind;
        Console.WriteLine($"Type {confirmation} to revoke at the displayed path.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Component revocation cancelled.");
            return 0;
        }
        var (exit, result) = await Query("profile", "revoke-component", "--archive", archive, "--storage-root", store,
            "--game-id", game, "--component", kind);
        var receipt = FlatYaml.Parse(result);
        if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "Component revocation failed."));
        if (receipt["selection"] != "unselected" || receipt["archive_path"] != archive ||
            receipt["game_id"] != game || receipt["component"] != kind || receipt["execution_authorized"] != "false")
            throw new IOException("Unexpected revocation receipt. Review this archive path before retrying.");
        Console.WriteLine("Offline component selection revoked.");
        return 0;
    }

    static async Task<int> RequestLuaComponent(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("archive", "game-id", "storage-root", "build-sha256", "profile-id", "host-id");
        var archive = ComponentScopePath(options, "archive");
        var store = ComponentScopePath(options, "storage-root");
        var game = options.Required("game-id");
        var build = options.Required("build-sha256");
        var profile = options.Required("profile-id");
        var host = options.Required("host-id");
        string[] scope = ["--archive", archive, "--storage-root", store, "--game-id", game,
            "--build-sha256", build, "--profile-id", profile, "--host-id", host];
        var (code, text) = await Query(["profile", "inspect-lua-request", .. scope]);
        var review = FlatYaml.Parse(text);
        if (code != 0) throw new IOException(review.GetValueOrDefault("error", "Lua request review failed."));
        if (review["schema_version"] != "1" || review["operation"] != "inspect-lua-request" ||
            review["runtime_applied"] != "false" || review["publisher_trust"] != "unverified" ||
            review["archive_path"] != archive || review["game_id"] != game || review["build_sha256"] != build ||
            review["profile_id"] != profile || review["host_id"] != host || review.ContainsKey("request_id") ||
            !ProfileStore.ValidHash(review["package_sha256"]) || !ProfileStore.ValidHash(review["lua_sha256"]) ||
            !ProfileStore.ValidHash(review["plan_sha256"]))
            throw new FormatException("Unexpected Lua request review.");

        preferences.Field("Archive", archive);
        preferences.Field("Store", store);
        preferences.Field("Game", Display(game));
        preferences.Field("Build", build);
        preferences.Field("Shared profile", profile);
        preferences.Field("Host ID", host);
        preferences.Field("Package SHA-256", review["package_sha256"]);
        preferences.Field("Lua component", Display($"{review["lua_path"]} ({review["lua_bytes"]} bytes, SHA-256 {review["lua_sha256"]})"));
        Console.WriteLine("Publisher trust is unverified. The approved host must separately accept the exact Lua bytes.");
        Console.WriteLine("Issuing a request replaces any outstanding request for this host in this game store.");
        const string confirmation = "ISSUE LUA REQUEST";
        Console.WriteLine($"Type {confirmation} to issue one request for the displayed host.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Lua request cancelled.");
            return 0;
        }
        var (exit, result) = await Query(["profile", "issue-lua-request", .. scope,
            "--expected-plan", review["plan_sha256"]]);
        var receipt = FlatYaml.Parse(result);
        if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "Lua request issuance failed."));
        if (receipt["operation"] != "issue-lua-request" ||
            review.Any(pair => pair.Key != "operation" && receipt.GetValueOrDefault(pair.Key) != pair.Value) ||
            !ProfileStore.ValidHash(receipt["request_id"]))
            throw new IOException("Unexpected Lua request receipt.");
        Console.WriteLine("Give the request ID to the approved host through its manual approval prompt.");
        Console.WriteLine($"Request ID: {receipt["request_id"]}");
        return 0;
    }

    static void ShowComponentScope(string archive, string store, string game)
    {
        preferences.Field("Archive path", "\"" + archive + "\"");
        preferences.Field("Store", "\"" + store + "\"");
        preferences.Field("Game", Display(game));
        Console.WriteLine("Selection is scoped to this store, game, exact normalized archive path spelling and component kind. A different path has a separate scope even if it opens the same file.");
    }
}
