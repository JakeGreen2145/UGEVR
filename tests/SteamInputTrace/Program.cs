using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UGEVR.SteamInput.Trace;

internal static class Program
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 12,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    static T Read<T>(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 256 * 1024) throw new InvalidDataException("Trace input exceeds 256 KiB.");
        return JsonSerializer.Deserialize<T>(input, Json) ?? throw new InvalidDataException("Expected a JSON object.");
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                Checks.Run(Json);
                return 0;
            }
            if (args.Length != 2) throw new InvalidDataException("Usage: SteamInputTrace [plan.json trace.json]");
            Console.WriteLine(RecipientTrace.Verify(Read<Plan>(args[0]), Read<Trace>(args[1])));
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
