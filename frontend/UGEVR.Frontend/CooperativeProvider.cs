using System.Globalization;
using System.Security.Cryptography;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    sealed record ProviderSelection(string Path, string Digest)
    {
        public bool Matches(Dictionary<string, string> view) =>
            string.Equals(view.GetValueOrDefault("provider_executable"), Path, StringComparison.OrdinalIgnoreCase) &&
            view.GetValueOrDefault("provider_sha256") == Digest;
    }

    static string ProviderDigest(Stream file) => Convert.ToHexStringLower(SHA256.HashData(file));

    static ProviderSelection ReviewProvider(Options options, string path, string player, bool prepared)
    {
        if (!prepared || new[] { "game-root", "distribution-root", "deployment-script", "replace-path" }.Any(options.Has))
            throw new ArgumentException("Cooperative provider launch requires --prepared true with no deployment options.");
        if (!string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, player, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a cooperative provider executable distinct from the player.");
        using var file = File.OpenRead(path);
        return new(path, ProviderDigest(file));
    }

    static async Task<(int Exit, string Text)> QueryProviderLaunch(ProviderSelection provider, int timeout, string[] arguments)
    {
        // Hold the verified file open with read sharing through the controller request.
        using var file = File.OpenRead(provider.Path);
        if (ProviderDigest(file) != provider.Digest)
            throw new IOException("Provider executable changed during confirmation. Review it again.");
        // The foreground controller receives the console signal and records its own stop request.
        ConsoleCancelEventHandler keepFrontend = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += keepFrontend;
        try { return await Query(timeout + 20, ["launch", .. arguments]); }
        finally { Console.CancelKeyPress -= keepFrontend; }
    }

    static bool HasProviderOwnership(Dictionary<string, string> view)
    {
        if (!view.ContainsKey("provider_executable")) return true;
        return view.GetValueOrDefault("owned_process") == "true" &&
            int.TryParse(view.GetValueOrDefault("provider_process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var providerPid) &&
            int.TryParse(view.GetValueOrDefault("process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var playerPid) &&
            providerPid > 0 && playerPid > 0 && playerPid != providerPid &&
            long.TryParse(view.GetValueOrDefault("provider_start_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var providerTicks) &&
            long.TryParse(view.GetValueOrDefault("process_start_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var playerTicks) &&
            providerTicks > 0 && playerTicks >= providerTicks;
    }

    static void ShowProviderHandoff(Dictionary<string, string> view, string process)
    {
        preferences.Field("Provider executable", Display(view["provider_executable"]), "Cooperative launcher executable");
        preferences.Field("Provider PID", Display(view.GetValueOrDefault("provider_process_id", "unavailable")),
                          "Recorded cooperative launcher process identifier");
        preferences.Field("Provider UTC ticks", Display(view.GetValueOrDefault("provider_start_utc_ticks", "unavailable")),
                          "Cooperative launcher creation time in UTC ticks");
        bool owned = HasProviderOwnership(view);
        string handoff;
        if (owned)
            handoff = process == "matched" ? "verified player owned" : "owned player recorded; current identity unverified";
        else if (view.GetValueOrDefault("failure_kind") == "provider_handoff")
            handoff = "refused; no player owned";
        else
            handoff = view.GetValueOrDefault("owned_process") == "true" ? "unconfirmed player identity" : "pending; no player owned";
        preferences.Field("Provider handoff", handoff);
        if (!owned)
            Console.WriteLine("Player recovery is unavailable until a matching owned player is verified.");
    }
}
