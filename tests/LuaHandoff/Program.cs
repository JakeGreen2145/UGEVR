using System.Security.Cryptography;
using System.Text;
using UGEVR.Controller;
using UGEVR.Examples;
using UGEVR.Pose;

// Controlled test process. Never derive expected identity from a package or request.
sealed class Program
{
    const string Game = "steam:383870";
    const string Profile = "f683aa26-63e1-42ee-bc27-d6c3b41bc61d";
    static readonly string Build = new('a', 64);
    const string HeightLf = "eab28413b4927c33ceaccb6275bd95a09787fb5365decc0c24132914acca10f9";
    const string HeightCrLf = "20297c44629ff61e68348fac044f1e65d0f8812d640da876b6b780764f4d8228";

    readonly FrameOwner owner = new();
    readonly string root, archive;
    readonly string assembly = Hash(File.ReadAllBytes(typeof(Program).Assembly.Location));
    string hostId;
    LuaPose active;
    ulong frame;

    Program(string root, string archive)
    {
        this.root = Path.GetFullPath(root);
        this.archive = Path.GetFullPath(archive);
    }

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    void Challenge()
    {
        hostId = Hash(Encoding.ASCII.GetBytes("UGEVR.LuaHandoff.v1" + assembly +
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))));
        Console.WriteLine("host " + hostId);
    }

    void Stop()
    {
        if (active != null && active.Disable() != PoseStatus.Ok)
            throw new InvalidOperationException("Owner could not detach");
        active = null;
        // Invalid descriptors are refused before registration. Busy means a leaked client.
        if (owner.Host.Start(default, out var ticket) != (int)PoseStatus.Invalid || ticket != 0)
            throw new InvalidOperationException("Expected an empty host");
    }

    string Attempt(string request)
    {
        bool delivered = false, registered = false, accepted = false;
        try
        {
            LuaPackageHandoff.Consume(root, archive, Game, Build, Profile, hostId, request, (bytes, digest) =>
            {
                if (delivered) throw new InvalidOperationException("Duplicate handoff");
                delivered = true;
                if (bytes.Length is < 1 or > 16384 || digest is not (HeightLf or HeightCrLf) ||
                    Hash(bytes) != digest) return;

                // Remain under the selection lease through synchronous registration.
                LuaPose next;
                string error;
                var status = active == null
                    ? LuaPose.TriggerTrusted(owner.Host, Profile, "script.lua", bytes, digest, out next, out error)
                    : active.ReloadTrusted(bytes, digest, out next, out error);
                if (status != PoseStatus.Ok)
                    throw new InvalidOperationException($"Trusted activation failed: {status} {error}");
                active = next;
                registered = true;
            });
            if (!registered) return "refused script";
            accepted = true;
            return "activated " + active.Sha256.ToLowerInvariant();
        }
        catch (Exception ex) when (!delivered && ex is FormatException or ArgumentException or
                                   InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "refused request";
        }
        finally
        {
            if (!accepted) Stop();
        }
    }

    string Sample()
    {
        if (active == null) return "disabled";
        ++frame;
        if (owner.Publish(1, frame, 1 + frame * 0.25) != 0 || owner.Code != 0 ||
            active.Read(out var generation, out var observed, out var value, out _) != PoseStatus.Ok ||
            generation != 1 || observed != frame)
            throw new InvalidOperationException("Unexpected bridge result");
        return FormattableString.Invariant($"sample {generation} {observed} {value:R}");
    }

    void Run()
    {
        try
        {
            Challenge();
            while (Console.ReadLine() is string line)
            {
                if (line == "quit") break;
                if (line == "sample")
                {
                    Console.WriteLine(Sample());
                    continue;
                }
                if (line == "stop")
                {
                    Stop();
                    Console.WriteLine("stopped");
                }
                else
                {
                    string verb = active == null ? "approve " : "reload ";
                    if (line.StartsWith(verb, StringComparison.Ordinal))
                        Console.WriteLine(Attempt(line[verb.Length..]));
                    else
                    {
                        Stop();
                        Console.WriteLine("refused command");
                    }
                }
                Challenge();
            }
        }
        finally
        {
            try { Stop(); }
            finally { owner.Close(); }
        }
        Console.WriteLine("closed");
    }

    static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Expected fixture store root and archive");
        new Program(args[0], args[1]).Run();
    }
}
