using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopLaunchReview
{
    internal static string[] Arguments(LibraryGame game, string directory, string root) =>
        ["--exe", game.Executable, "--session-dir", directory, "--prepared", "true",
         "--game-id", game.GameId, "--storage-root", root, "--wait-for-render", "true"];

    internal static ProfileResolution Resolve(string root, LibraryGame game, string build)
    {
        if (!ProfileStore.ValidHash(build)) throw new IOException("Game build could not be verified.");
        return new ProfileStore(root, game.GameId).Resolve(null, build);
    }

    internal static bool Matches(ProfileResolution reviewed, ProfileResolution current) =>
        reviewed.GlobalRevision == current.GlobalRevision && reviewed.PersonalRevision == current.PersonalRevision &&
        reviewed.Values.OrderBy(pair => pair.Key).SequenceEqual(current.Values.OrderBy(pair => pair.Key)) &&
        reviewed.Metadata.OrderBy(pair => pair.Key).SequenceEqual(current.Metadata.OrderBy(pair => pair.Key));
}
