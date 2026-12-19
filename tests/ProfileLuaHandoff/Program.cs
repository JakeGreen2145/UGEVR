using System.Security.Cryptography;
using UGEVR.Controller;

// A synthetic byte receiver. Neither this program nor the tests run Lua.
if (args.Length != 8) return 3;
try
{
    LuaPackageHandoff.Consume(args[0], args[1], args[2], args[3], args[4], args[5], args[6], (bytes, digest) =>
    {
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidOperationException("Callback received inconsistent bytes.");
        Console.WriteLine($"received {digest} {Convert.ToBase64String(bytes)}");
        if (args[7] == "hold") Console.ReadLine();
        if (args[7] == "fail") throw new InvalidOperationException("Synthetic callback refused.");
    });
    return 0;
}
catch (Exception error) when (error is ArgumentException or FormatException or IOException or InvalidOperationException)
{
    Console.WriteLine(error.Message);
    return 2;
}
