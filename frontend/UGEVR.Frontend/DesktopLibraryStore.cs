using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record LibraryGame(string Executable, string GameId);
internal sealed record DesktopLibraryState(LibraryGame[] Games, string? Selected);

internal sealed class DesktopLibraryStore(string path)
{
    internal static bool IsMissingSessionDirectory(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal DesktopLibraryState Read()
    {
        if (!File.Exists(path)) return new([], null);
        ProfileStore.CheckPath(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > 1024 * 1024) throw new IOException("The saved library is too large.");
        var state = JsonSerializer.Deserialize<DesktopLibraryState>(input);
        if (state?.Games is null || state.Games.Length > 256 ||
            state.Games.Any(game => game is null || string.IsNullOrEmpty(game.Executable) ||
                !Path.IsPathFullyQualified(game.Executable) || Path.GetFullPath(game.Executable) != game.Executable ||
                !Path.GetExtension(game.Executable).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                !ValidIdentity(game.GameId)) ||
            state.Games.Select(game => game.Executable).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Games.Length ||
            state.Games.Select(game => game.GameId).Distinct(StringComparer.Ordinal).Count() != state.Games.Length ||
            state.Selected != null && !state.Games.Any(game => game.Executable == state.Selected))
            throw new FormatException("The saved library is invalid.");
        return state;
    }

    static bool ValidIdentity(string? value)
    {
        if (value == null) return false;
        if (value.StartsWith("steam:", StringComparison.Ordinal))
            return SteamGameDiscovery.TryAppId(value["steam:".Length..], out _);
        return value.StartsWith("assigned:", StringComparison.Ordinal) &&
            Guid.TryParseExact(value["assigned:".Length..], "D", out var id) &&
            value == "assigned:" + id.ToString("D");
    }

    internal LibraryGame Select(string executable, bool add, string? discoveredGameId = null)
    {
        if (!Path.IsPathFullyQualified(executable) || Path.GetFullPath(executable) != executable ||
            !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an absolute game executable path.");
        ProfileStore.CheckPath(path);
        ProfileStore.CheckPath(path + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var state = Read();
        var game = state.Games.SingleOrDefault(game => string.Equals(game.Executable, executable, StringComparison.OrdinalIgnoreCase));
        if (game == null)
        {
            if (!add || state.Games.Length >= 256) throw new InvalidOperationException("The game cannot be added to this library.");
            string identity = discoveredGameId ?? "assigned:" + Guid.NewGuid().ToString("D");
            if (!ValidIdentity(identity) || state.Games.Any(entry => entry.GameId == identity))
                throw new InvalidOperationException("This Steam game is already linked to another saved executable.");
            game = new(Path.GetFullPath(executable), identity);
            state = state with { Games = [.. state.Games, game] };
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, state with { Selected = game.Executable });
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return game;
    }
}
