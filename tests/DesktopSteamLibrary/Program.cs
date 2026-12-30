using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using UGEVR.Frontend;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}

static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

static void Manifest(string library, uint id, string installed, string name, uint? embedded = null)
{
    var apps = Path.Combine(library, "steamapps");
    Directory.CreateDirectory(apps);
    File.WriteAllText(Path.Combine(apps, $"appmanifest_{id}.acf"),
        $"\"AppState\" {{ \"appid\" \"{embedded ?? id}\" \"name\" {Quote(name)} \"installdir\" {Quote(installed)} \"StateFlags\" \"4\" }}");
}

static string Player(string library, string installed, string executable, bool unity = true, string? nested = null) =>
    PlayerAt(Path.Combine(library, "steamapps", "common", installed, nested ?? ""), executable, unity);

static string PlayerAt(string path, string executable, bool unity = true)
{
    Directory.CreateDirectory(Path.Combine(path, executable + "_Data"));
    if (unity) File.WriteAllText(Path.Combine(path, "UnityPlayer.dll"), "");
    var player = Path.Combine(path, executable + ".exe");
    File.WriteAllText(player, "");
    return player;
}

static void Junction(string link, string target)
{
    using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true
    })!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException(output);
}

static Dictionary<string, string> Snapshot(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
    .ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

var temp = Directory.CreateTempSubdirectory("ugevr-steam-library-");
try
{
    var epic = Path.Combine(temp.FullName, "Epic");
    Directory.CreateDirectory(epic);
    var epicExe = Player(temp.FullName, "Epic game", "Player", nested: "Win64");
    _ = Player(temp.FullName, "Epic game", "Legacy", nested: "Win64");
    var epicInstall = Path.GetDirectoryName(Path.GetDirectoryName(epicExe)!)!;
    void EpicItem(string app, string executable, bool incomplete) =>
        File.WriteAllText(Path.Combine(epic, app + ".item"), System.Text.Json.JsonSerializer.Serialize(new
        {
            AppName = app, DisplayName = "Epic player", InstallLocation = epicInstall,
            LaunchExecutable = executable, bIsIncompleteInstall = incomplete
        }));
    EpicItem("player", "Win64/Player.exe", false);
    EpicItem("incomplete", "Win64/Player.exe", true);
    EpicItem("outside", "../Player.exe", false);
    File.WriteAllText(Path.Combine(epic, "corrupt.item"), "{");
    var installations = Path.Combine(temp.FullName, "installations.jsonl");
    var modernExe = Player(temp.FullName, "Modern", "ModernPlayer");
    var modernInstall = Path.GetDirectoryName(modernExe)!;
    File.WriteAllLines(Path.Combine(modernInstall, "ModernPlayer_Data", "app.info"), ["Studio", "Modern Title"]);
    string Installation(string id, string dir, string launch, bool complete = true, string platform = "Windows") =>
        System.Text.Json.JsonSerializer.Serialize(new { artifactId = id, dir, launchExecutable = launch, complete, platform });
    var records = new[]
    {
        "{", Installation("incomplete", modernInstall, "ModernPlayer.exe", false),
        Installation("other", modernInstall, "ModernPlayer.exe", platform: "Mac"),
        Installation("outside", modernInstall, "../ModernPlayer.exe"),
        Installation("player", epicInstall, "Win64/Player.exe"),
        Installation("modern", modernInstall, "ModernPlayer.exe")
    };
    File.WriteAllLines(installations, [System.Text.Json.JsonSerializer.Serialize(new { version = 1, entries = records.Length }), .. records]);
    var gogExe = Player(temp.FullName, "GOG game", "GogPlayer");
    var gog = Path.GetDirectoryName(gogExe)!;
    File.WriteAllText(Path.Combine(gog, "goggame-12345678901.info"),
        """{"gameId":"12345678901","name":"GOG player"}""");
    var nonUnity = Path.GetDirectoryName(Player(temp.FullName, "GOG native", "Native", unity: false))!;
    File.WriteAllText(Path.Combine(nonUnity, "goggame-123.info"), """{"gameId":"123","name":"Native"}""");
    var legacyGog = Path.GetDirectoryName(Player(temp.FullName, "GOG offline", "Offline"))!;
    var beforeDiscovery = Snapshot(temp.FullName);
    var epicGame = StoreGameDiscovery.DiscoverEpic(epic).Single();
    var modern = StoreGameDiscovery.DiscoverEpic(Path.Combine(temp.FullName, "absent"), installations);
    var combined = StoreGameDiscovery.DiscoverEpic(epic, installations);
    Check(modern.Length == 2 && modern[0].Executable == epicExe && modern[0].GameId == epicGame.GameId &&
        modern[1].Executable == modernExe && modern[1].Name == "Modern Title" &&
        combined.SequenceEqual(new[] { epicGame, modern[1] }),
        "Epic JSONL discovery supports nested players, stable IDs, readable names and mixed launcher versions");
    var invalid = Path.Combine(temp.FullName, "invalid.jsonl");
    File.WriteAllLines(invalid, ["""{"version":1,"entries":4}""", .. records.Take(4)]);
    Check(StoreGameDiscovery.DiscoverEpic(epic, invalid).SequenceEqual(new[] { epicGame }),
        "malformed, incomplete, non-Windows and traversal records cannot add games");
    File.Delete(invalid);
    var gogGame = StoreGameDiscovery.DiscoverGog([new(gog), new(nonUnity), new(gog)]).Single();
    Check(StoreGameDiscovery.DiscoverGog([new(legacyGog, "123", "GOG offline")]).Single().Name == "GOG offline",
        "GOG registry metadata can identify an offline install without a Galaxy manifest");
    Check(epicGame.Executable == epicExe && epicGame.Store == "Epic Games Store" && gogGame.Executable == gogExe &&
        gogGame.Store == "GOG Galaxy" && epicGame.GameId != gogGame.GameId &&
        beforeDiscovery.OrderBy(x => x.Key).SequenceEqual(Snapshot(temp.FullName).OrderBy(x => x.Key)),
        "Epic and GOG discover only installed Unity players without writing store files");
    var storeLibrary = new DesktopLibraryStore(Path.Combine(temp.FullName, "other-library.json"));
    foreach (var entry in new[] { epicGame, gogGame })
        storeLibrary.Select(entry.Executable, true, entry.GameId, entry.Store);
    Check(storeLibrary.Read().Games.Select(g => g.Store).SequenceEqual(new[] { epicGame.Store, gogGame.Store }),
        "store labels survive saving and reopening the library");

    if (OperatingSystem.IsWindows())
    {
        var drive = Path.Combine(temp.FullName, "Xbox drive");
        var customRoot = Path.Combine(drive, "Games", "Custom Xbox");
        var fallbackRoot = Path.Combine(drive, "XboxGames");
        var gdk = Path.Combine(customRoot, "GDK folder", "Content");
        var gdkExe = PlayerAt(Path.Combine(gdk, "Win64"), "Game");
        _ = PlayerAt(gdk, "Launcher");
        File.WriteAllText(Path.Combine(gdk, "MicrosoftGame.config"), """
            <Game>
              <Identity Name="Studio.Gdk" Publisher="CN=Studio" />
              <ExecutableList><Executable Name="Win64\Game.exe" /></ExecutableList>
              <ShellVisuals DefaultDisplayName="GDK &amp; Unity" />
            </Game>
            """);
        var appx = Path.Combine(fallbackRoot, "Appx folder");
        var appxExe = PlayerAt(appx, "Appx");
        const string appxXml = """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
              <Identity Name="Studio.Appx" Publisher="CN=Studio" />
              <Properties><DisplayName>Appx Unity</DisplayName></Properties>
            </Package>
            """;
        File.WriteAllText(Path.Combine(appx, "AppxManifest.xml"), appxXml);
        var localized = Path.Combine(fallbackRoot, "Localized folder");
        var localizedExe = PlayerAt(localized, "Localized");
        File.WriteAllText(Path.Combine(localized, "AppxManifest.xml"),
            "<Package><Properties><DisplayName>ms-resource:Game</DisplayName></Properties></Package>");
        File.WriteAllLines(Path.Combine(localized, "Localized_Data", "app.info"), ["Studio", "Unity Product"]);
        var folderOnly = PlayerAt(Path.Combine(fallbackRoot, "Folder Title", "Content"), "Untitled");
        _ = PlayerAt(Path.Combine(fallbackRoot, "Native", "Content"), "Native", unity: false);
        _ = PlayerAt(Path.Combine(fallbackRoot, "Unmarked"), "Unmarked");
        var movedRoot = Path.Combine(temp.FullName, "Moved Xbox");
        var moved = Path.Combine(movedRoot, "Renamed");
        _ = PlayerAt(moved, "Appx");
        File.WriteAllText(Path.Combine(moved, "AppxManifest.xml"), appxXml);

        var marker = Path.Combine(drive, ".GamingRoot");
        byte[] headerBytes = [0x52, 0x47, 0x42, 0x58, 1, 0, 0, 0];
        File.WriteAllBytes(marker, [.. headerBytes, .. Encoding.Unicode.GetBytes("\\Games\\Custom Xbox\0..\\Outside\0C:\\Outside\0")]);
        var xboxRoots = StoreGameDiscovery.XboxRoots([drive]).ToArray();
        Check(xboxRoots.SequenceEqual(new[] { customRoot, fallbackRoot }),
            "Xbox reads the drive-relative .GamingRoot path and retains the fixed-drive fallback");
        File.WriteAllBytes(marker, [0xff, .. headerBytes]);
        Check(StoreGameDiscovery.XboxRoots([drive]).SequenceEqual(new[] { fallbackRoot }),
            "invalid .GamingRoot metadata leaves the XboxGames fallback available");

        var xboxBefore = Snapshot(drive);
        var xbox = StoreGameDiscovery.DiscoverXbox([.. xboxRoots, fallbackRoot + "\\", movedRoot])
            .ToDictionary(game => game.Executable);
        Check(xbox.Count == 4 && xbox[gdkExe].Name == "GDK & Unity" && xbox[appxExe].Name == "Appx Unity" &&
            xbox[localizedExe].Name == "Unity Product" && xbox[folderOnly].Name == "Folder Title" &&
            xbox.Values.All(game => game.Store == "Xbox" && game.GameId.StartsWith("assigned:", StringComparison.Ordinal) &&
                Guid.TryParseExact(game.GameId["assigned:".Length..], "D", out _)),
            "Xbox verifies Unity players in both layouts and uses configuration, manifest, Unity and folder titles");
        Check(StoreGameDiscovery.DiscoverXbox([movedRoot]).Single().GameId == xbox[appxExe].GameId &&
            xboxBefore.OrderBy(x => x.Key).SequenceEqual(Snapshot(drive).OrderBy(x => x.Key)),
            "Xbox deduplicates repeated roots and package identities, with stable IDs and read-only discovery");

    }
    var steam = Path.Combine(temp.FullName, "Steam");
    var largePath = Path.Combine(temp.FullName, "large-library.json");
    var largeLibrary = new DesktopLibraryStore(largePath);
    var many = Enumerable.Range(1, DesktopLibraryStore.MaxGames - 1)
        .Select(id => new LibraryGame(Path.Combine(temp.FullName, $"Game{id}.exe"), $"steam:{id}")).ToArray();
    File.WriteAllText(largePath, System.Text.Json.JsonSerializer.Serialize(new DesktopLibraryState(many, null)));
    var last = largeLibrary.Select(Path.Combine(temp.FullName, "Last.exe"), true, $"steam:{many.Length + 1}");
    Check(many.Length > 256 && largeLibrary.Read().Games.Last() == last,
        "a large library can be extended and reopened up to the shared limit");
    bool rejected = false;
    try { largeLibrary.Select(Path.Combine(temp.FullName, "Excess.exe"), true); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected && largeLibrary.Read().Selected == last.Executable,
        "exceeding the library limit preserves the last saved selection");
    var secondary = Path.Combine(temp.FullName, "Library with spaces");
    var legacy = Path.Combine(temp.FullName, "Legacy");
    var embedded = Player(temp.FullName, "Embedded", "Player", unity: false, nested: "Win32");
    var embeddedRoot = Directory.GetParent(Path.GetDirectoryName(embedded)!)!.FullName;
    var data = Path.Combine(Path.GetDirectoryName(embedded)!, "Player_Data");
    Directory.CreateDirectory(Path.Combine(data, "Managed"));
    File.WriteAllText(Path.Combine(data, "Managed", "UnityEngine.dll"), "");
    Check(SteamGameDiscovery.FindPlayer(embeddedRoot) == null,
        "a managed assembly alone does not identify an embedded player");
    Directory.CreateDirectory(Path.Combine(data, "Mono"));
    File.WriteAllText(Path.Combine(data, "Mono", "mono.dll"), "");
    Check(SteamGameDiscovery.FindPlayer(embeddedRoot) == embedded,
        "nested Mono players without UnityPlayer.dll are discoverable");
    var alternative = PlayerAt(embeddedRoot, "Alternative");
    Check(SteamGameDiscovery.FindPlayer(embeddedRoot) == null &&
        SteamGameDiscovery.FindPlayer(embeddedRoot, "Win32/Player.exe") == embedded &&
        SteamGameDiscovery.FindPlayer(embeddedRoot, "Alternative.exe") == alternative,
        "mixed player layouts remain ambiguous unless the store identifies a player");
    Check(SteamGameDiscovery.Discover(null).Length == 0 && SteamGameDiscovery.Discover(steam).Length == 0,
        "absent Steam falls back to an empty discovery");
    Manifest(steam, 100, "Puzzle", "Puzzle \"Quoted\" Game");
    var first = Player(steam, "Puzzle", "Puzzle");
    Manifest(secondary, 200, "Maze", "Maze");
    var second = Player(secondary, "Maze", "MazePlayer", nested: "Win64");
    Manifest(legacy, 300, "Dock", "Dock");
    var third = Player(legacy, "Dock", "Dock");
    Manifest(legacy, 100, "Duplicate", "Duplicate");
    _ = Player(legacy, "Duplicate", "Duplicate");
    Manifest(steam, 400, "Native", "Native missing Unity");
    _ = Player(steam, "Native", "Native", unity: false);
    Manifest(steam, 500, "Ambiguous", "Two players");
    _ = Player(steam, "Ambiguous", "First");
    _ = Player(steam, "Ambiguous", "Second");
    Manifest(steam, 600, "WrongID", "Wrong ID", embedded: 601);
    _ = Player(steam, "WrongID", "WrongID");
    Manifest(steam, 700, "../Legacy", "Outside");
    File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_800.acf"), "\"AppState\" { \"appid\"");
    var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
    var vdf = $"\"libraryfolders\" {{ // libraries\n \"0\" {{ \"path\" {Quote(steam)} }} " +
        $"\"1\" {{ \"path\" {Quote(secondary)} \"apps\" {{ \"200\" \"123\" }} }} \"2\" {Quote(legacy)} }}";
    File.WriteAllText(libraries, vdf);
    var streamed = new List<SteamUnityGame>();
    var discovery = SteamGameDiscovery.Discover(steam, onDetected: streamed.Add).ToDictionary(game => game.AppId);
    Check(discovery.Count == 3 && discovery[100].Executable == first && discovery[200].Executable == second &&
        discovery[300].Executable == third && discovery[100].Name == "Puzzle \"Quoted\" Game",
        "modern and legacy libraries discover only unambiguous Unity players and deduplicate Steam IDs");
    Check(streamed.SequenceEqual(discovery.Values), "each accepted game is reported exactly once");
    using (var stop = new CancellationTokenSource())
    {
        var reported = new List<uint>();
        try
        {
            SteamGameDiscovery.Discover(steam, onDetected: game =>
            {
                reported.Add(game.AppId);
                stop.Cancel();
            }, token: stop.Token);
            throw new InvalidOperationException("Discovery ignored cancellation.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        Check(reported.SequenceEqual(new uint[] { 100 }),
            "the first game can be shown and discovery cancelled before scanning secondary libraries");
    }
    File.WriteAllText(libraries, "\"libraryfolders\" {");
    Check(SteamGameDiscovery.Discover(steam).Select(game => game.AppId).SequenceEqual(new uint[] { 100 }),
        "malformed library list retains default Steam library");
    File.WriteAllText(libraries, vdf);

    if (OperatingSystem.IsWindows())
    {
        const string unc = @"\\TRUENAS\games\SteamLibrary";
        Check(SteamGameDiscovery.IsDiscoveryPath(unc) && SteamGameDiscovery.IsDiscoveryPath(@"\\TRUENAS\games") &&
            new[] { @"\\?\C:\foo", @"\\.\pipe\x", @"\\server", @"\\server\..\evil", @"C:\Games\..\Outside",
                "C:\\Games\\bad\tname", @"C:Steam", @"Steam\Library" }.All(path => !SteamGameDiscovery.IsDiscoveryPath(path)),
            "discovery accepts standard UNC shares and rejects device, incomplete, relative and traversal paths");
        var nas = Path.Combine(temp.FullName, "NAS fixture");
        Manifest(nas, 900, "Linked Game", "NAS Unity");
        var linkedInstall = Path.Combine(nas, "steamapps", "common", "Linked Game");
        Directory.CreateDirectory(linkedInstall);
        var target = Path.Combine(temp.FullName, "Junction target");
        _ = PlayerAt(target, "NasPlayer");
        var linkedPlayer = Path.Combine(linkedInstall, "Win64");
        Junction(linkedPlayer, target);
        try
        {
            File.WriteAllText(libraries, $"\"libraryfolders\" {{ \"1\" {{ \"path\" {Quote(unc)} }} }}");
            var nasGame = SteamGameDiscovery.Discover(steam, path => path == unc ? nas :
                throw new InvalidOperationException($"Unexpected library path {path}")).Single(game => game.AppId == 900);
            Check(nasGame.Name == "NAS Unity" && nasGame.Executable == Path.Combine(linkedPlayer, "NasPlayer.exe"),
                "Steam parses an escaped UNC root and discovers the fixture player through a directory junction");
        }
        finally { Directory.Delete(linkedPlayer); }
        File.WriteAllText(libraries, vdf);

    }
    var store = new DesktopLibraryStore(Path.Combine(temp.FullName, "Desktop", "library.json"));
    var manual = store.Select(first, add: true);
    Check(store.Select(discovery[100].Executable, add: true, discoveredGameId: discovery[100].GameId) == manual,
        "same executable keeps its manual entry and assigned profile");
    var detected = store.Select(second, add: true, discoveredGameId: discovery[200].GameId);
    Check(detected.GameId == "steam:200" && store.Read().Games.Length == 2 &&
        store.Read().Selected == second, "selected Steam tile persists with the canonical Steam profile ID");

    var movedPath = Path.Combine(temp.FullName, "Moved.exe");
    store.Select(movedPath, add: true, discoveredGameId: detected.GameId, relocatedSteamGame: true);
    Check(store.Read().Games.Single(g => g.GameId == detected.GameId).Executable == movedPath &&
        store.Read().Games.Length == 2, "moved Steam executable retains the saved profile");

    var game = discovery[100];
    Directory.CreateDirectory(game.ArtworkRoot);
    string? Find() => SteamTileArtwork.Find(game.ArtworkRoot, game.AppId);
    Check(Find() == null, "missing artwork uses fallback");
    var poster = Path.Combine(game.ArtworkRoot, "100_library_600x900.jpg");
    File.WriteAllText(poster, "corrupt");
    Check(Find() == null, "corrupt artwork uses fallback");
    var header = Path.Combine(game.ArtworkRoot, "100_header.jpg");
    static byte[] Jpeg(int width) => [0xff, 0xd8, 0xff, 0xc0, 0, 8, 8, 0, 70, (byte)(width >> 8), (byte)width, 1, 0xff, 0xda];
    File.WriteAllBytes(header, Jpeg(120));
    Check(Find() == header, "corrupt poster falls through to header");
    File.WriteAllBytes(poster, Jpeg(2049));
    Check(Find() == header, "oversized poster rejected before decoding");
    File.WriteAllBytes(poster, Jpeg(60));
    Check(Find() == poster, "bounded local poster takes precedence");
    var version = Directory.CreateDirectory(Path.Combine(game.ArtworkRoot, "100", new string('a', 40)));
    var hero = Path.Combine(version.FullName, "library_hero.jpg");
    var cover = Path.Combine(version.FullName, "library_600x900.jpg");
    File.WriteAllBytes(hero, Jpeg(1920));
    File.WriteAllBytes(cover, Jpeg(300));
    File.Delete(poster);
    Check(Find() == cover && SteamTileArtwork.Find(game.ArtworkRoot, 100, banner: true) == hero,
        "versioned cover and banner take precedence over the generic header");
    var before = Snapshot(steam);
    _ = SteamGameDiscovery.Discover(steam);
    _ = Find();
    Check(before.OrderBy(pair => pair.Key).SequenceEqual(Snapshot(steam).OrderBy(pair => pair.Key)),
        "discovery and artwork leave all Steam fixture bytes unchanged");
}
finally { temp.Delete(recursive: true); }
