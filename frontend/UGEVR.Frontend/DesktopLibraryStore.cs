using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record LibraryGame(string Executable, string GameId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Store { get; init; }
}
internal sealed record DesktopLibraryState(LibraryGame[] Games, string? Selected);

internal sealed class DesktopLibraryStore(string path)
{
    internal const int MaxGames = 1024;
    const int MaxBytes = 1024 * 1024;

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
        if (input.Length > MaxBytes) throw new IOException("The saved library is too large.");
        var state = JsonSerializer.Deserialize<DesktopLibraryState>(input);
        if (state?.Games is null || state.Games.Length > MaxGames)
            throw new FormatException("The saved library is invalid.");
        var seenExecutables = new HashSet<string>(state.Games.Length, StringComparer.OrdinalIgnoreCase);
        var seenGameIds = new HashSet<string>(state.Games.Length, StringComparer.Ordinal);
        bool selectedFound = state.Selected == null;
        for (int i = 0; i < state.Games.Length; i++)
        {
            var game = state.Games[i];
            if (game is null || string.IsNullOrEmpty(game.Executable) ||
                !Path.IsPathFullyQualified(game.Executable) || Path.GetFullPath(game.Executable) != game.Executable ||
                !game.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !ValidIdentity(game.GameId) ||
                game.Store is not (null or "Epic Games Store" or "GOG Galaxy" or "Xbox") ||
                !seenExecutables.Add(game.Executable) ||
                !seenGameIds.Add(game.GameId))
                throw new FormatException("The saved library is invalid.");
            if (!selectedFound && game.Executable == state.Selected)
                selectedFound = true;
        }
        if (!selectedFound)
            throw new FormatException("The saved library is invalid.");
        return state;
    }

    static bool ValidIdentity(string? value)
    {
        if (value == null) return false;
        if (value.StartsWith("steam:", StringComparison.Ordinal))
            return SteamGameDiscovery.TryAppId(value["steam:".Length..], out _);
        if (!value.StartsWith("assigned:", StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> guidPart = value.AsSpan("assigned:".Length);
        if (!Guid.TryParseExact(guidPart, "D", out var id)) return false;
        Span<char> formatted = stackalloc char[36];
        return id.TryFormat(formatted, out int written, "D") && guidPart.SequenceEqual(formatted[..written]);
    }

    internal LibraryGame Select(string executable, bool add, string? discoveredGameId = null, string? store = null, bool relocatedSteamGame = false)
    {
        if (!Path.IsPathFullyQualified(executable) || Path.GetFullPath(executable) != executable ||
            !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an absolute game executable path.");
        ProfileStore.CheckPath(path);
        ProfileStore.CheckPath(path + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var state = Read();
        LibraryGame? game = null;
        for (int i = 0; i < state.Games.Length; i++)
        {
            if (string.Equals(state.Games[i].Executable, executable, StringComparison.OrdinalIgnoreCase))
            {
                game = state.Games[i];
                break;
            }
        }
        if (game == null && relocatedSteamGame && discoveredGameId?.StartsWith("steam:", StringComparison.Ordinal) == true)
        {
            int index = Array.FindIndex(state.Games, g => g.GameId == discoveredGameId);
            if (index >= 0) game = state.Games[index] = state.Games[index] with { Executable = executable };
        }
        if (game == null)
        {
            if (!add || state.Games.Length >= MaxGames) throw new InvalidOperationException("The game cannot be added to this library.");
            string identity = discoveredGameId ?? "assigned:" + Guid.NewGuid().ToString("D");
            bool duplicateIdentity = false;
            for (int i = 0; i < state.Games.Length; i++)
            {
                if (state.Games[i].GameId == identity) { duplicateIdentity = true; break; }
            }
            if (!ValidIdentity(identity) || duplicateIdentity)
                throw new InvalidOperationException(identity.StartsWith("steam:", StringComparison.Ordinal)
                    ? "This Steam game is already linked to another saved executable."
                    : "This game is already linked to another saved executable.");
            game = new(executable, identity) { Store = store };
            state = state with { Games = [.. state.Games, game] };
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, state with { Selected = game.Executable });
                if (output.Length > MaxBytes) throw new IOException("The saved library is too large.");
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return game;
    }
}
