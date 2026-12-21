using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static int EditProfile(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("storage-root", "game-id", "scope", "setting", "value", "reset");
        var root = options.Required("storage-root");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Use an absolute profile store path.");
        var store = new ProfileStore(root, options.Required("game-id"));
        var scope = options.Required("scope");
        preferences.Field("Game ID", store.GameId);
        preferences.Field("Settings file", Display(store.ScopeFile(scope)));
        if (scope == "global") Console.WriteLine("Global changes affect every game in this store.");
        Console.WriteLine("Values exclude launch presets and temporary session overrides.");
        if (!options.Has("setting"))
        {
            if (options.Has("value")) throw new ArgumentException("Select one --setting to save a value.");
            if (options.Has("reset"))
            {
                if (options.Required("reset") != "true") throw new ArgumentException("Use --reset true to review a scope reset.");
                return ResetProfileScope(store, scope);
            }
            var resolved = store.Resolve(null, null);
            foreach (var requirement in new[] { ApplyRequirement.Live, ApplyRequirement.Restart })
            {
                Console.WriteLine(requirement == ApplyRequirement.Live ? "Live" : "Requires game restart");
                foreach (var (key, descriptor) in ProfileModel.Settings.Where(entry => entry.Value.Apply == requirement))
                {
                    var saved = resolved.Values[key];
                    preferences.Field(key, $"Saved {saved.Value} ({saved.Source}) | {descriptor.Type}, default {descriptor.DefaultValue}");
                }
            }
            Console.WriteLine("Eye near clip limit in meters: plugin, 0 to preserve the game plane, or 0.01 through 1. Game presets disable the cap.");
            Console.WriteLine("To edit one setting, add --setting KEY and either --value VALUE or --reset true.");
            Console.WriteLine("To review resetting every override in this scope, use --reset true without --setting.");
            return 0;
        }
        var name = options.Required("setting");
        bool reset = options.Has("reset");
        if (reset == options.Has("value") || (reset && options.Required("reset") != "true"))
            throw new ArgumentException("Choose exactly one of --value VALUE or --reset true.");
        var value = reset ? null : ProfileModel.Validate(name, options.Required("value"));
        var preview = store.PreviewEdit(scope, name, value);
        preferences.Field("Setting", name);
        preferences.Field("Edit", $"{scope} revision {preview.Revision}, {preview.Previous ?? "unset"} to {value ?? "unset"}");
        preferences.Field("Effective", $"{preview.Before.Value} ({preview.Before.Source}) to {preview.After.Value} ({preview.After.Source})");
        preferences.Field("Application", ProfileModel.Settings[name].Apply == ApplyRequirement.Restart
            ? "Restart required for a changed value" : "A running session must acknowledge a separate live apply");
        if (preview.Previous == value)
        {
            Console.WriteLine("No change. Nothing written.");
            return 0;
        }
        string confirm = $"{(reset ? "RESET" : "SAVE")} {scope} {preview.Revision}";
        Console.WriteLine($"Type {confirm} to change this file. Enter cancels.");
        if (Console.ReadLine() != confirm)
        {
            Console.WriteLine("Cancelled. Nothing written.");
            return 2;
        }
        if (store.PreviewEdit(scope, name, value) != preview)
            throw new IOException("Profile changed during review. Review again.");
        var revision = store.Edit(scope, preview.Revision, name, value, reset);
        Console.WriteLine($"Saved {scope} revision {revision}. No running session was changed.");
        return 0;
    }

    static int ResetProfileScope(ProfileStore store, string scope)
    {
        var preview = store.PreviewReset(scope);
        if (preview.Entries.Length == 0)
        {
            Console.WriteLine("This scope has no overrides. Nothing written.");
            return 0;
        }
        Console.WriteLine($"Reset all {preview.Entries.Length} overrides in {scope} revision {preview.Revision}. Effective values shown for {store.GameId}.");
        foreach (var entry in preview.Entries)
            preferences.Field(entry.Key, $"remove {entry.Stored} | {entry.Before.Value} ({entry.Before.Source}) to {entry.After.Value} ({entry.After.Source})");
        var confirmation = $"RESET ALL {scope} {preview.Revision}";
        Console.WriteLine($"Type {confirmation} to reset this scope. Enter cancels.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Cancelled. Nothing written.");
            return 2;
        }
        var revision = store.ResetReviewedScope(scope, preview.Revision, preview.Entries);
        Console.WriteLine($"Reset {scope} revision {revision}. No running session was changed.");
        return 0;
    }
}
