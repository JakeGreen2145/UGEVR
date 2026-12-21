using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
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

static string Player(string library, string installed, string executable, bool unity = true, string? nested = null)
{
    var path = Path.Combine(library, "steamapps", "common", installed, nested ?? "");
    Directory.CreateDirectory(Path.Combine(path, executable + "_Data"));
    if (unity) File.WriteAllText(Path.Combine(path, "UnityPlayer.dll"), "");
    var player = Path.Combine(path, executable + ".exe");
    File.WriteAllText(player, "");
    return player;
}

static Dictionary<string, string> Snapshot(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
    .ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

var temp = Directory.CreateTempSubdirectory("ugevr-steam-library-");
try
{
    var steam = Path.Combine(temp.FullName, "Steam");
    var secondary = Path.Combine(temp.FullName, "Library with spaces");
    var legacy = Path.Combine(temp.FullName, "Legacy");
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
    var discovery = SteamGameDiscovery.Discover(steam).ToDictionary(game => game.AppId);
    Check(discovery.Count == 3 && discovery[100].Executable == first && discovery[200].Executable == second &&
        discovery[300].Executable == third && discovery[100].Name == "Puzzle \"Quoted\" Game",
        "modern and legacy libraries discover only unambiguous Unity players and deduplicate Steam IDs");
    File.WriteAllText(libraries, "\"libraryfolders\" {");
    Check(SteamGameDiscovery.Discover(steam).Select(game => game.AppId).SequenceEqual(new uint[] { 100 }),
        "malformed library list retains default Steam library");
    File.WriteAllText(libraries, vdf);

    var store = new DesktopLibraryStore(Path.Combine(temp.FullName, "Desktop", "library.json"));
    var manual = store.Select(first, add: true);
    Check(store.Select(discovery[100].Executable, add: true, discoveredGameId: discovery[100].GameId) == manual,
        "same executable keeps its manual entry and assigned profile");
    var detected = store.Select(second, add: true, discoveredGameId: discovery[200].GameId);
    Check(detected.GameId == "steam:200" && store.Read().Games.Length == 2 &&
        store.Read().Selected == second, "selected Steam tile persists with the canonical Steam profile ID");

    using var source = new Bitmap(120, 70);
    var game = discovery[100];
    Directory.CreateDirectory(game.ArtworkRoot);
    Check(SteamTileArtwork.Load(game) == null, "no cached artwork uses charcoal fallback");
    var poster = Path.Combine(game.ArtworkRoot, "100_library_600x900.jpg");
    File.WriteAllText(poster, "corrupt");
    Check(SteamTileArtwork.Load(game) == null, "corrupt artwork uses charcoal fallback");
    var header = Path.Combine(game.ArtworkRoot, "100_header.jpg");
    source.Save(header, ImageFormat.Jpeg);
    using (var fallback = SteamTileArtwork.Load(game))
        Check(fallback is { Width: 72, Height: 42 }, "a corrupt poster falls through to a valid bounded header");
    using (var oversized = new Bitmap(2049, 8))
        oversized.Save(poster, ImageFormat.Jpeg);
    using (var bounded = SteamTileArtwork.Load(game))
        Check(bounded is { Width: 72, Height: 42 }, "oversized JPEG is refused before decoding and falls back");
    File.Delete(poster);
    using var portrait = new Bitmap(60, 90);
    portrait.Save(poster, ImageFormat.Jpeg);
    using (var preferred = SteamTileArtwork.Load(game))
        Check(preferred is { Width: 52, Height: 78 }, "valid local poster takes precedence over header");
    var before = Snapshot(steam);
    _ = SteamGameDiscovery.Discover(steam);
    using var image = SteamTileArtwork.Load(game);
    Check(before.OrderBy(pair => pair.Key).SequenceEqual(Snapshot(steam).OrderBy(pair => pair.Key)),
        "discovery and artwork leave all Steam fixture bytes unchanged");
}
finally { temp.Delete(recursive: true); }
