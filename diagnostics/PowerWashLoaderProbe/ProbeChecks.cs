using System;
using System.IO;
using System.Security.Cryptography;
using Ugevr.PowerWash;

internal static class ProbeChecks
{
    const string Flag = "-ugevr-powerwash-loader-probe";
    const string Stereo = "-ugevr-powerwash-stereo";
    const string Nonce = "0123456789abcdef0123456789abcdef";

    public static void Main(string[] args)
    {
        Check(PowerWashIdentity.ReadProbeNonce(new[] { "game" }) == null, "default off");
        Check(PowerWashIdentity.ReadProbeNonce(new[] { "game", Flag, Nonce }) == Nonce, "exact consent");
        Refuses<ArgumentException>(() => PowerWashIdentity.ReadProbeNonce(new[] { "game", Flag }), "missing nonce");
        Refuses<ArgumentException>(() => PowerWashIdentity.ReadProbeNonce(new[] { "game", Flag, Nonce, Flag, Nonce }),
            "duplicate consent");
        Refuses<ArgumentException>(() => PowerWashIdentity.ReadProbeNonce(new[] { "game", Flag, Nonce.ToUpperInvariant() }),
            "noncanonical nonce");
        Check(PowerWashIdentity.ReadNonce(new[] { Stereo, Nonce }, Stereo) == null, "executable position is not an opt-in");
        var native = PowerWashIdentity.ReadProcessArguments();
        Check(Array.IndexOf(native, "quoted path with spaces") >= 1 &&
            PowerWashIdentity.ReadNonce(native, Stereo) == Nonce, "Win32 preserves quoted arguments and stereo opt-in");
        Refuses<InvalidDataException>(() => PowerWashIdentity.RequireStagedImage("WrongGame.exe"), "foreign player");
        string fixture = args[0];
        byte[] bytes = { 1, 2, 3 };
        File.WriteAllBytes(fixture, bytes);
        string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        PowerWashIdentity.RequirePinnedFile(fixture, bytes.Length, digest);
        Check(true, "exact byte match");
        Refuses<InvalidDataException>(() => PowerWashIdentity.RequirePinnedFile(fixture, 2, digest), "wrong length");
        File.WriteAllBytes(fixture, new byte[] { 1, 2, 4 });
        Refuses<InvalidDataException>(() => PowerWashIdentity.RequirePinnedFile(fixture, bytes.Length, digest),
            "changed bytes");
    }

    static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Failed: " + name);
        Console.WriteLine("PASS " + name);
    }

    static void Refuses<T>(Action action, string name) where T : Exception
    {
        bool refused = false;
        try { action(); }
        catch (T) { refused = true; }
        Check(refused, name);
    }
}
