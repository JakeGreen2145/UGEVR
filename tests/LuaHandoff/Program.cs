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
    LuaPackageHandoff.Receipt receipt;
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
        // ReloadTrusted can already have detached the old client before a settings refusal.
        if (active != null && active.Disable() is not (PoseStatus.Ok or PoseStatus.Stopped))
            throw new InvalidOperationException("Owner could not detach");
        RetireReceipt();
        if (active != null) AssertRetired(active);
        active = null;
        // Invalid descriptors are refused before registration. Busy means a leaked client.
        if (owner.Host.Start(default, out var ticket) != (int)PoseStatus.Invalid || ticket != 0)
            throw new InvalidOperationException("Expected an empty host");
    }

    void RetireReceipt()
    {
        if (receipt == null) return;
        receipt.Dispose();
        try
        {
            receipt.RunIfCurrent(() => throw new InvalidOperationException("Stale receipt admitted"));
            throw new InvalidOperationException("Expected a retired receipt");
        }
        catch (ObjectDisposedException) { receipt = null; }
    }

    static void AssertRetired(LuaPose previous)
    {
        if (previous.Settings != null ||
            previous.Read(out _, out _, out _, out _) != PoseStatus.Stopped ||
            previous.SaveSettings(new LuaSettings(true, 300, 0), out _) != PoseStatus.Stopped)
            throw new InvalidOperationException("Retired client still accessible");
    }

    string Attempt(string request)
    {
        bool delivered = false, registered = false, accepted = false;
        string refusal = "refused script";
        try
        {
            RetireReceipt();
            receipt = LuaPackageHandoff.ConsumeTracked(root, archive, Game, Build, Profile, hostId, request, (bytes, digest) =>
            {
                if (delivered) throw new InvalidOperationException("Duplicate handoff");
                delivered = true;
                if (bytes.Length is < 1 or > 16384 || digest is not (HeightLf or HeightCrLf) ||
                    Hash(bytes) != digest) return;

                // Remain under the selection lease through synchronous registration.
                LuaPose next;
                string error;
                var previous = active;
                var status = active == null
                    ? LuaPose.TriggerWithSettings(owner.Host, Profile, "script.lua", bytes, digest,
                        Path.Combine(root, "lua-settings", Hash(Encoding.UTF8.GetBytes(archive))), out next, out error)
                    : active.ReloadTrusted(bytes, digest, out next, out error);
                if (status == PoseStatus.Invalid)
                {
                    refusal = "refused activation";
                    return;
                }
                if (status != PoseStatus.Ok)
                    throw new InvalidOperationException($"Trusted activation failed: {status} {error}");
                active = next;
                if (previous != null) AssertRetired(previous);
                registered = true;
            });
            if (!registered) return refusal;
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

    string Dispatch(string command)
    {
        if (active == null) return "disabled";
        bool entered = false, completed = false;
        string result = null;
        try
        {
            receipt.RunIfCurrent(() =>
            {
                entered = true;
                if (command == "save")
                {
                    var next = new LuaSettings(!active.Settings.Invert, 100, 0);
                    if (active.SaveSettings(next, out var error) != PoseStatus.Ok)
                        throw new InvalidOperationException(error);
                    result = "saved";
                }
                else
                {
                    if (command == "hold")
                    {
                        Console.WriteLine("admitted");
                        if (Console.ReadLine() != "resume") throw new InvalidOperationException("Expected resume");
                    }
                    result = Sample();
                }
            });
            completed = true;
            return result;
        }
        catch (Exception ex) when (!entered && ex is FormatException or ArgumentException or
                                   InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "retired";
        }
        finally
        {
            if (!completed) Stop();
        }
    }

    string Sample()
    {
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
                if (line is "sample" or "save" or "hold")
                {
                    var result = Dispatch(line);
                    Console.WriteLine(result);
                    if (result == "retired") Challenge();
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
