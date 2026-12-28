using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record DesktopLaunchApproval(string ProfileDigest, bool FirewatchQuickSettings);

internal delegate DesktopLaunchApproval? ApproveDesktopLaunch(
    string executable, string build, IReadOnlyList<string> diagnostics, DesktopDeployment? deployment);

internal static class DesktopLaunchReview
{
    internal static IReadOnlyList<(string Name, string Help)> UnavailableComfort { get; } =
    [
        ("Turning mode", "Smooth or snap turning requires a game adapter that owns the local turn input."),
        ("Movement reference", "Head- or hand-relative movement requires a game adapter that owns the local movement input.")
    ];

    internal static string[] Arguments(LibraryGame game, string directory, string root) =>
        ["--exe", game.Executable, "--session-dir", directory,
         "--game-id", game.GameId, "--storage-root", root, "--wait-for-render", "true"];

    internal static bool OffersFirewatchQuickSettings(LibraryGame game, string build, ProfileResolution profile) =>
        (profile.PersonalRevision > 0 || profile.Metadata.GetValueOrDefault("shared_profile") is { } shared && shared != "absent") &&
        FirewatchQuickSettingsTarget.Match(game.Executable, build, game.GameId) != null;

    internal static string[] FirewatchQuickSettingsArguments(string executable, string build, string gameId)
    {
        if (FirewatchQuickSettingsTarget.Match(executable, build, gameId) is not { } firewatch)
            throw new InvalidOperationException("The selected launch is ineligible for Firewatch Quick Settings.");
        return ["--steam-app-id", firewatch.SteamAppId, "--game-preset", firewatch.Preset, "--firewatch-quick-settings", "true"];
    }

    internal static ProfileResolution Resolve(string root, LibraryGame game, string build)
    {
        if (!ProfileStore.ValidHash(build)) throw new IOException("Game build could not be verified.");
        return new ProfileStore(root, game.GameId).Resolve(null, build);
    }

    internal static bool Matches(ProfileResolution reviewed, ProfileResolution current) =>
        reviewed.GlobalRevision == current.GlobalRevision && reviewed.PersonalRevision == current.PersonalRevision &&
        DictionariesEqual(reviewed.Values, current.Values) &&
        DictionariesEqual(reviewed.Metadata, current.Metadata);

    static bool DictionariesEqual<TValue>(IReadOnlyDictionary<string, TValue> left, IReadOnlyDictionary<string, TValue> right)
    {
        if (left.Count != right.Count) return false;
        var comparer = EqualityComparer<TValue>.Default;
        foreach (var pair in left)
            if (!right.TryGetValue(pair.Key, out var other) || !comparer.Equals(pair.Value, other))
                return false;
        return true;
    }
}
