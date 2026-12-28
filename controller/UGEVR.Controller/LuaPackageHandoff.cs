using System.Security.Cryptography;
using System.Text;

namespace UGEVR.Controller;

/// <summary>Consumes a local manual approval for one controlled host attempt.</summary>
public static class LuaPackageHandoff
{
    internal const int AgentSourceLimit = ProfilePackages.LuaHandoffLimit;
    internal static readonly UTF8Encoding AgentUtf8 = new(false, true);

    internal static string AgentSourcePath(ProfileStore store, string filename)
    {
        if (filename.Length is < 5 or > 80 || !filename.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
            !char.IsAsciiLetterOrDigit(filename[0]) ||
            !filename.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_') ||
            filename.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Use a bare Lua filename containing letters, digits, underscores or hyphens.");
        var stem = filename.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            char.IsAsciiDigit(stem[3]))
            throw new ArgumentException("Use a filename that is not reserved by Windows.");
        var path = Path.Combine(store.GameDirectory, "authoring", "lua", filename);
        ProfileStore.CheckPath(path);
        return path;
    }

    internal static string AgentSourceDigest(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || AgentUtf8.GetByteCount(source) > AgentSourceLimit || source.Contains('\0'))
            throw new ArgumentException("Use nonempty UTF-8 Lua source up to 16 KiB.");
        return Convert.ToHexStringLower(SHA256.HashData(AgentUtf8.GetBytes(source)));
    }

    /// <summary>Reads the exact reviewed bytes for a cooperative host's acknowledged Lua command.</summary>
    public static byte[] ReadAgentSource(string sessionDirectory, string runId, string storageRoot, string gameId, string approvedSha256)
    {
        if (!ProfileStore.ValidHash(approvedSha256) || !Guid.TryParseExact(runId, "D", out _))
            throw new ArgumentException("Use the session run ID and approved lowercase SHA-256.");
        var files = new AgentSessionFiles(sessionDirectory);
        var approval = AgentSessionFiles.ReadJson(files.ContextPath("lua-approval.json"));
        if (AgentTools.Text(approval, "run_id") != runId || AgentTools.Text(approval, "game_id") != gameId ||
            AgentTools.Text(approval, "sha256") != approvedSha256 || AgentTools.Text(approval, "filename") is not { } filename)
            throw new InvalidOperationException("The Lua approval is missing or belongs to another session or script.");
        var path = AgentSourcePath(new ProfileStore(storageRoot, gameId), filename);
        if (!string.Equals(path, AgentTools.Text(approval, "source_path"), StringComparison.Ordinal))
            throw new InvalidOperationException("The Lua approval belongs to another authoring workspace.");
        var bytes = AgentSessionFiles.ReadBytes(path, AgentSourceLimit);
        if (bytes == null || Convert.ToHexStringLower(SHA256.HashData(bytes)) != approvedSha256)
            throw new InvalidOperationException("The reviewed Lua source changed.");
        return bytes;
    }

    /// <summary>
    /// Retires the request before passing exact Lua bytes and lowercase SHA-256 to the caller.
    /// The callback runs synchronously under the package lease and must not reenter package commands.
    /// The caller owns host identity and independent script approval.
    /// </summary>
    public static void Consume(string storageRoot, string archive, string gameId, string buildSha256,
        string profileId, string hostId, string requestId, Action<byte[], string> consume)
    {
        using var receipt = ConsumeTracked(storageRoot, archive, gameId, buildSha256, profileId, hostId, requestId, consume);
    }

    /// <summary>As Consume, returning a guard for subsequent synchronous owner operations.</summary>
    public static Receipt ConsumeTracked(string storageRoot, string archive, string gameId, string buildSha256,
        string profileId, string hostId, string requestId, Action<byte[], string> consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        return ProfilePackages.ConsumeLuaRequest(storageRoot, archive, gameId, buildSha256, profileId, hostId, requestId, consume);
    }

    /// <summary>Owner-thread only. Failure or disposal permanently retires this guard.</summary>
    public sealed class Receipt : IDisposable
    {
        readonly Thread owner = Thread.CurrentThread;
        Action<Action>? run;
        bool busy;

        internal Receipt(Action<Action> run) => this.run = run;

        void CheckOwner()
        {
            if (Thread.CurrentThread != owner || busy)
                throw new InvalidOperationException("Expected the idle Lua handoff owner.");
        }

        /// <summary>Performs disk I/O before entering deliver under the package lease.
        /// Do not reenter package operations or defer work. The caller owns client teardown.</summary>
        public void RunIfCurrent(Action deliver)
        {
            CheckOwner();
            ArgumentNullException.ThrowIfNull(deliver);
            ObjectDisposedException.ThrowIf(run == null, this);
            busy = true;
            try { run(deliver); }
            catch { run = null; throw; }
            finally { busy = false; }
        }

        public void Dispose()
        {
            CheckOwner();
            run = null;
        }
    }
}

internal static partial class ProfilePackages
{
    // Same ceiling as LuaPose.TriggerTrusted. The package container has its own higher limit.
    internal const int LuaHandoffLimit = 16 * 1024;

    static string LuaRequestPath(ProfileStore store, string hostId)
    {
        if (!ProfileStore.ValidHash(hostId)) throw new ArgumentException("Use the controlled host's lowercase SHA-256 ID.");
        var path = Path.Combine(store.GameDirectory, "lua-requests", hostId + ".yaml");
        ProfileStore.CheckPath(path);
        return path;
    }

    static string LuaArchivePath(string archive)
    {
        if (!Path.IsPathFullyQualified(archive)) throw new ArgumentException("Use an absolute archive path.");
        return ArchivePath(archive);
    }

    static (Dictionary<string, string> Plan, Component Script) ReviewLuaRequest(
        ProfileStore store, string archive, string build, string profileId, string hostId)
    {
        var package = Load(store, archive, build);
        if (package.Metadata["profile_id"] != profileId)
            throw new FormatException("Lua request profile ID differs from the package.");
        var script = package.Components?.SingleOrDefault(component => component.Kind == "lua")
            ?? throw new FormatException("The package contains no Lua component.");
        if (script.Bytes.Length > LuaHandoffLimit)
            throw new FormatException("The Lua component exceeds the controlled host's 16 KiB limit.");

        var saved = ReadSelection(SelectionPath(store, archive, script.Kind));
        var record = saved == null ? null : FlatYaml.Parse(saved);
        var selection = Selection(store, package, archive, script, SelectionGeneration(record));
        if (saved == null || !SelectionMatches(saved, record, selection))
            throw new FormatException("Lua selection is absent, stale or revoked. Review this exact package version first.");

        var plan = new Dictionary<string, string>(package.Metadata)
        {
            ["operation"] = "controlled-lua-request-v1",
            ["store_game_directory"] = store.GameDirectory,
            ["archive_path"] = archive,
            ["package_sha256"] = package.ArchiveDigest!,
            ["lua_path"] = ComponentPaths[script.Kind],
            ["lua_sha256"] = script.Digest,
            ["selection_sha256"] = Hash(saved),
            ["host_id"] = hostId
        };
        plan["plan_sha256"] = Hash(FlatYaml.Encode(plan));
        return (plan, script);
    }

    public static void RunLuaRequest(ProfileStore store, string action, Options options, Dictionary<string, string> output)
    {
        var archive = LuaArchivePath(options.Required("archive"));
        var build = options.Required("build-sha256");
        var profile = options.Required("profile-id");
        var host = options.Required("host-id");
        var path = LuaRequestPath(store, host);
        bool issue = action == "issue-lua-request";
        using var lease = issue ? LockShared(store) : null;
        var (plan, script) = ReviewLuaRequest(store, archive, build, profile, host);
        foreach (var name in new[] { "profile_id", "build_sha256", "archive_path", "package_sha256",
            "lua_path", "lua_sha256", "host_id", "plan_sha256" })
            output[name] = plan[name];
        output["lua_bytes"] = script.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        output["publisher_trust"] = "unverified";
        if (!issue) return;

        if (options.Required("expected-plan") != plan["plan_sha256"])
            throw new FormatException("Lua request review changed. Inspect the controlled-host request again.");
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        plan["request_id"] = id;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FlatYaml.Write(path, plan);
        output["request_id"] = id;
    }

    internal static LuaPackageHandoff.Receipt ConsumeLuaRequest(string storageRoot, string archive, string gameId, string buildSha256,
        string profileId, string hostId, string requestId, Action<byte[], string> consume)
    {
        if (!Path.IsPathFullyQualified(storageRoot)) throw new ArgumentException("Use an absolute store path.");
        if (!ProfileStore.ValidHash(requestId)) throw new ArgumentException("Invalid Lua request ID.");
        var store = new ProfileStore(storageRoot, gameId);
        var path = LuaRequestPath(store, hostId);
        using var lease = LockShared(store);
        var saved = ReadSelection(path);
        if (saved == null || FlatYaml.Parse(saved).GetValueOrDefault("request_id") != requestId)
            throw new FormatException("Lua request is absent, replaced or already consumed.");

        // A matching request is spent even when its revalidation or callback fails.
        File.Delete(path);
        var (plan, script) = ReviewLuaRequest(store, LuaArchivePath(archive), buildSha256, profileId, hostId);
        plan["request_id"] = requestId;
        if (saved != FlatYaml.Encode(plan))
            throw new FormatException("Lua request scope or selected version changed. Review and issue a new request.");

        var expected = plan["plan_sha256"];
        consume(script.Bytes, script.Digest);
        return new LuaPackageHandoff.Receipt(deliver =>
        {
            var current = new ProfileStore(storageRoot, gameId);
            using var deliveryLease = LockShared(current);
            var review = ReviewLuaRequest(current, LuaArchivePath(archive), buildSha256, profileId, hostId);
            if (review.Plan["plan_sha256"] != expected)
                throw new FormatException("Active Lua selection changed. A new approval is required.");
            deliver();
        });
    }
}
