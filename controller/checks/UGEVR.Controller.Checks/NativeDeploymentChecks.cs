using System.Security.Cryptography;
using System.Text.Json;
using UGEVR.Controller;

internal static class NativeDeploymentChecks
{
    internal static int Run()
    {
        var work = Path.Combine(Path.GetTempPath(), "ugevr-deployment-" + Guid.NewGuid().ToString("N"));
        var game = Directory.CreateDirectory(Path.Combine(work, "game")).FullName;
        var payload = Directory.CreateDirectory(Path.Combine(work, "payload")).FullName;
        var session = Path.Combine(work, "session");
        const string replaced = "replaced.bin";
        const string added = "BepInEx/plugins/added.bin";
        const string reused = "same.txt";
        byte[] original = [0, 255, 13, 10, 128, 0];
        byte[] deployed = [128, 5, 3, 2, 0];
        byte[] extra = [123, 222, 0];
        byte[] unchanged = [0, 1, 2];
        byte[] external = [44, 99];

        try
        {
            Check(NativeSessionDeployment.UsesNativeBackend(new Options([])), "implicit native deployment");
            Check(NativeSessionDeployment.UsesNativeBackend(new Options(["--deployment-script", "native"])), "explicit native deployment");
            Check(!NativeSessionDeployment.UsesNativeBackend(new Options(["--deployment-script", Path.Combine(work, "legacy.ps1")])), "legacy PowerShell path");
            Write(game, replaced, original);
            Write(game, reused, unchanged);
            Write(payload, replaced, deployed);
            Write(payload, added, extra);
            Write(payload, reused, unchanged);

            Refuse(() => NativeSessionDeployment.Deploy(game, session, payload, []), "Explicit conflict selection required");
            Check(!Directory.Exists(session) && !Directory.Exists(Path.Combine(game, "BepInEx")), "preflight conflict leaves no partial deployment");
            CheckBytes(game, replaced, original);
            Refuse(() => NativeSessionDeployment.Deploy(game, session, payload, ["../outside"]), "Invalid relative deployment path");
            Refuse(() => NativeSessionDeployment.Deploy(game, session, payload, [replaced], Environment.ProcessId), "still running");

            NativeSessionDeployment.Deploy(game, session, payload, [replaced]);
            CheckBytes(game, replaced, deployed);
            CheckBytes(game, added, extra);
            CheckBytes(session, "backups/" + replaced, original);
            Check(!File.Exists(Path.Combine(session, "backups", reused)), "identical file is reused");
            var receiptPath = Path.Combine(session, NativeSessionDeployment.ReceiptName);
            var receipt = File.ReadAllLines(receiptPath);
            Check(receipt.Contains("schema_version: 1") && receipt.Contains("state: \"active\""), "active schema 1 receipt");
            CheckReceiptFile(receipt, replaced, Hash(deployed), Hash(original), owned: true);
            CheckReceiptFile(receipt, added, Hash(extra), null, owned: true);
            CheckReceiptFile(receipt, reused, Hash(unchanged), Hash(unchanged), owned: false);
            Refuse(() => NativeSessionDeployment.Deploy(game, session, payload, [replaced]), "already has a deployment receipt");
            Refuse(() => NativeSessionDeployment.Restore(game, session, Environment.ProcessId), "still running");

            Write(game, added, external);
            Write(session, "backups/" + replaced, external);
            Refuse(() => NativeSessionDeployment.Restore(game, session), "Restoration preserved changed files");
            CheckBytes(game, replaced, deployed);
            CheckBytes(game, added, external);
            Check(File.ReadAllLines(receiptPath).Contains("state: \"conflict\""), "restore records conflicts");
            Check(File.ReadAllLines(receiptPath).Contains("    restore_state: \"backup_conflict\""), "restore verifies original SHA-256");

            Write(game, added, extra);
            Write(session, "backups/" + replaced, original);
            NativeSessionDeployment.Restore(game, session);
            NativeSessionDeployment.Restore(game, session);
            CheckBytes(game, replaced, original);
            CheckBytes(game, reused, unchanged);
            Check(!Directory.Exists(Path.Combine(game, "BepInEx")), "restoration removes ownership-marked empty directories");
            Check(File.ReadAllLines(receiptPath).Contains("state: \"restored\""), "restore records completion");
            CheckRollback(work);
            CheckLoaderConfig(work);
            CheckUnityPreInit(Path.Combine(work, "win64"), "x86_64");
            CheckUnityPreInit(Path.Combine(work, "win32"), "x86");
            if (OperatingSystem.IsWindows()) CheckRestoreWithTransientLocks(work);
            Console.WriteLine("Native deployment checks passed (selector, preflight, SHA-256 receipt, backup, conflicts, rollback and byte-exact restore).");
            return 0;
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void CheckLoaderConfig(string work)
    {
        const string config = "BepInEx/config/BepInEx.cfg";
        var game = Directory.CreateDirectory(Path.Combine(work, "mono")).FullName;
        var payload = Path.Combine(work, "loader");
        var session = Path.Combine(work, "mono-session");
        Write(payload, "BepInEx/core/BepInEx.dll", [1]);
        var defaults = "[Chainloader]\nHideManagerGameObject = true\n"u8.ToArray();
        NativeSessionDeployment.Deploy(game, session, payload, []);
        CheckBytes(game, config, defaults);
        CheckReceiptFile(File.ReadAllLines(Path.Combine(session, NativeSessionDeployment.ReceiptName)),
            config, Hash(defaults), null, owned: true);
        NativeSessionDeployment.Restore(game, session);
        Check(!Directory.Exists(Path.Combine(game, "BepInEx")), "generated config and directories restored");

        session += "-expanded";
        NativeSessionDeployment.Deploy(game, session, payload, []);
        var expanded = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "BepInEx-5.4.23.5.cfg"));
        byte[] edited = [.. expanded, 10];
        Write(game, config, edited);
        Refuse(() => NativeSessionDeployment.Restore(game, session), "Restoration preserved changed files");
        CheckBytes(game, config, edited);
        Write(game, config, expanded);
        NativeSessionDeployment.Restore(game, session);
        Check(!File.Exists(Path.Combine(game, config)), "pinned loader expansion restored");

        var user = "[Chainloader]\r\nHideManagerGameObject = false\r\n"u8.ToArray();
        Write(game, config, user);
        Write(payload, config, defaults);
        session += "-existing";
        NativeSessionDeployment.Deploy(game, session, payload, [config]);
        CheckBytes(game, config, user);
        NativeSessionDeployment.Restore(game, session);
        CheckBytes(game, config, user);
    }

    private static void CheckUnityPreInit(string work, string architecture)
    {
        const string boot = "Player_Data/boot.config";
        var game = Directory.CreateDirectory(Path.Combine(work, "il2cpp")).FullName;
        var payload = Path.Combine(work, "native");
        var session = Path.Combine(work, "native-session");
        Write(payload, "UGEVR/UgevrIl2CppPlayer.dll", [1]);
        NativeSessionDeployment.Deploy(game, session, payload, []);
        Check(!File.Exists(Path.Combine(game, boot)), "no boot changes without the plugin");
        NativeSessionDeployment.Restore(game, session);

        var plugin = $"Player_Data/Plugins/{architecture}/UgevrUnityD3D12.dll";
        Write(payload, plugin, [2]);
        var setting = "xrsdk-pre-init-library=UgevrUnityD3D12\n"u8.ToArray();
        session += "-new";
        NativeSessionDeployment.Deploy(game, session, payload, []);
        CheckBytes(game, boot, setting);
        CheckBytes(game, plugin, [2]);
        Check(!Directory.Exists(Path.Combine(game, "BepInEx")), "native payload has no Mono config");
        NativeSessionDeployment.Restore(game, session);
        Check(!Directory.Exists(Path.Combine(game, "Player_Data")), "generated boot file restored");

        var original = "\uFEFFgfx-enable-gfx-jobs=1\r\nother=2"u8.ToArray();
        Write(game, boot, original);
        session += "-backup";
        NativeSessionDeployment.Deploy(game, session, payload, []);
        byte[] deployed = [.. original, 10, .. setting];
        CheckBytes(game, boot, deployed);
        CheckBytes(session, "backups/" + boot, original);
        CheckReceiptFile(File.ReadAllLines(Path.Combine(session, NativeSessionDeployment.ReceiptName)),
            boot, Hash(deployed), Hash(original), owned: true);
        Write(game, boot, [42]);
        Refuse(() => NativeSessionDeployment.Restore(game, session), "Restoration preserved changed files");
        CheckBytes(game, boot, [42]);
        Write(game, boot, deployed);
        NativeSessionDeployment.Restore(game, session);
        CheckBytes(game, boot, original);
        Check(!File.Exists(Path.Combine(game, plugin)), "restored " + plugin);

        foreach (var existing in new[] { setting, "xrsdk-pre-init-library=ExistingProvider\r\n"u8.ToArray() })
        {
            Write(game, boot, existing);
            session += "-existing";
            NativeSessionDeployment.Deploy(game, session, payload, []);
            CheckBytes(game, boot, existing);
            NativeSessionDeployment.Restore(game, session);
            CheckBytes(game, boot, existing);
        }
    }

    private static void CheckRestoreWithTransientLocks(string work)
    {
        const string plugin = "Player_Data/Plugins/x86_64/UgevrUnityD3D12.dll";
        const string boot = "Player_Data/boot.config";
        var game = Directory.CreateDirectory(Path.Combine(work, "locked-game")).FullName;
        var payload = Path.Combine(work, "locked-payload");
        Write(payload, "UGEVR/UgevrIl2CppPlayer.dll", [1]);
        Write(payload, plugin, [2]);
        var original = "gfx-enable-gfx-jobs=1\r\n"u8.ToArray();
        Write(game, boot, original);

        foreach (var lockedFile in new[] { plugin, boot })
        {
            var session = Path.Combine(work, Path.GetFileName(lockedFile) + "-session");
            NativeSessionDeployment.Deploy(game, session, payload, []);
            using var handle = File.Open(Path.Combine(game, lockedFile), FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = new Thread(() =>
            {
                Thread.Sleep(200);
                handle.Dispose();
            });
            release.Start();
            try { NativeSessionDeployment.Restore(game, session); }
            finally { release.Join(); }

            Check(!File.Exists(Path.Combine(game, plugin)), "restoration removes the DLL after a transient lock");
            CheckBytes(game, boot, original);
            Check(File.ReadAllLines(Path.Combine(session, NativeSessionDeployment.ReceiptName)).Contains("state: \"restored\""),
                "restore records completion after a transient lock on " + lockedFile);
        }
    }

    private static void CheckRollback(string work)
    {
        var game = Path.Combine(work, "rollback-game");
        var payload = Path.Combine(work, "rollback-payload");
        var session = Path.Combine(work, "rollback-session");
        byte[] original = [0, 128, 255];
        byte[] existingBackup = [128, 15];
        Write(game, "z.bin", original);
        Write(payload, "a/new.bin", [3, 4]);
        Write(payload, "z.bin", [1, 2]);
        Write(session, "backups/z.bin", existingBackup);
        Refuse(() => NativeSessionDeployment.Deploy(game, session, payload, ["z.bin"]), "owned files were restored");
        CheckBytes(game, "z.bin", original);
        CheckBytes(session, "backups/z.bin", existingBackup);
        Check(!Directory.Exists(Path.Combine(game, "a")), "failed deployment rolls back earlier files and directories");
        Check(File.ReadAllLines(Path.Combine(session, NativeSessionDeployment.ReceiptName)).Contains("state: \"restored\""),
            "rollback records completion");
    }

    private static void CheckReceiptFile(string[] receipt, string relative, string deployed, string original, bool owned)
    {
        var name = Path.GetRelativePath(".", relative);
        var index = Array.IndexOf(receipt, "  - relative_path: " + JsonSerializer.Serialize(name));
        Check(index >= 0, "receipt file " + relative);
        Check(receipt[index + 1] == "    deployed_sha256: " + JsonSerializer.Serialize(deployed), "receipt deployed digest " + relative);
        Check(receipt[index + 2] == "    original_sha256: " + JsonSerializer.Serialize(original), "receipt original digest " + relative);
        Check(receipt[index + 5] == "    owned: " + JsonSerializer.Serialize(owned), "receipt ownership " + relative);
    }

    private static void Write(string root, string relative, byte[] bytes)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void CheckBytes(string root, string relative, byte[] expected) =>
        Check(File.ReadAllBytes(Path.Combine(root, relative)).SequenceEqual(expected), "exact bytes for " + relative);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (IOException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected refusal: " + message);
    }
}
