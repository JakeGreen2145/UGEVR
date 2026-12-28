using System.Security.Cryptography;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

// Resolve only the distribution containing the running frontend. The game and
// the current working directory are never sources for deployment files.
internal sealed class DesktopDeployment
{
    readonly string root;
    readonly byte[] manifest;
    readonly string payloadName;
    internal string Payload => Path.Combine(root, payloadName);
    const string Incomplete = "Open UGEVR.Frontend.exe from the controller folder of a complete, extracted UGEVR package to set up this game.";

    DesktopDeployment(string root, string payloadName)
    {
        this.root = root;
        this.payloadName = payloadName;
        var path = Path.Combine(root, "distribution.yaml");
        ProfileStore.CheckPath(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException(Incomplete);
        manifest = File.ReadAllBytes(path);
    }

    internal static DesktopDeployment? Resolve(AdapterLaunch launch, string frontendDirectory)
    {
        if (launch.Pin == null) throw new IOException(launch.Refusal);
        if (launch.LoaderState == AdapterLaunch.MonoPinned) return null;
        var folder = new DirectoryInfo(frontendDirectory);
        if (!folder.Name.Equals("controller", StringComparison.OrdinalIgnoreCase) || folder.Parent == null)
            throw new IOException(Incomplete);
        return new DesktopDeployment(folder.Parent.FullName, launch.IsIl2Cpp ? "payload-il2cpp" : "payload");
    }

    internal string[] Arguments(string executable)
    {
        string[] deployment = ["--game-root", Path.GetDirectoryName(executable)!, "--distribution-root", Payload];
        return payloadName == "payload-il2cpp" ? [.. deployment, "--game-arg", "-force-d3d11"] : deployment;
    }

    // The trusted package's manifest records the exact shipped files. Check the
    // entire payload because the controller copies files from that directory.
    internal void Verify()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(System.Text.Encoding.UTF8.GetString(manifest));
        string? line;
        do { line = reader.ReadLine(); } while (line != null && line != "files:");
        if (line == null) throw new IOException(Incomplete);
        const string filePrefix = "  - path: ", hashPrefix = "    sha256: ";
        while (reader.ReadLine() is { } entry)
        {
            if (!entry.StartsWith(filePrefix, StringComparison.Ordinal) ||
                reader.ReadLine() is not { } digest || !digest.StartsWith(hashPrefix, StringComparison.Ordinal) ||
                JsonSerializer.Deserialize<string>(entry[filePrefix.Length..]) is not { } name ||
                JsonSerializer.Deserialize<string>(digest[hashPrefix.Length..]) is not { } hash)
                throw new IOException(Incomplete);
            if (name.StartsWith("payload/", StringComparison.Ordinal) ||
                name.StartsWith("payload-il2cpp/", StringComparison.Ordinal) ||
                name is "scripts/Deploy-Session.ps1" or "scripts/Deployment-Receipt.ps1")
            {
                if (!expected.TryAdd(name, hash)) throw new IOException(Incomplete);
            }
        }
        string[] required = payloadName == "payload-il2cpp"
            ? ["version.dll", "UGEVR/UgevrIl2CppPlayer.dll", "UGEVR/UgevrIl2CppStereoRuntime.dll", "UGEVR/openvr_api.dll"]
            : ["BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", "UnityVRRenderBridge.dll", "openvr_api.dll"];
        if (required.Any(file => !expected.ContainsKey(payloadName + "/" + file))) throw new IOException(Incomplete);
        foreach (var script in new[] { "scripts/Deploy-Session.ps1", "scripts/Deployment-Receipt.ps1" })
            if (expected.ContainsKey(script)) CheckFile(Path.Combine(root, script));

        foreach (var folder in new[] { "payload", "payload-il2cpp" })
        {
            var payload = Path.Combine(root, folder);
            ProfileStore.CheckPath(payload);
            if (!Directory.Exists(payload)) continue;
            var directories = new Stack<string>();
            directories.Push(payload);
            while (directories.TryPop(out var directory))
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(Incomplete);
                    if ((attributes & FileAttributes.Directory) != 0) directories.Push(path);
                    else CheckFile(path);
                }
            }
        }
        if (expected.Count != 0) throw new IOException(Incomplete);

        void CheckFile(string path)
        {
            ProfileStore.CheckPath(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!expected.Remove(relative, out var digest)) throw new IOException($"Unexpected package file {relative}. Extract a fresh copy.");
            using var stream = File.OpenRead(path);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Package file changed ({relative}). Extract a fresh copy.");
        }
    }
}
