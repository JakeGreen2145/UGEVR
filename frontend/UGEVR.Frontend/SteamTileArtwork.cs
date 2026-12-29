using System.Globalization;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class SteamTileArtwork
{
    const int MaximumBytes = 4 * 1024 * 1024, MaximumDimension = 2048;

    internal static string? Find(string cache, uint appId, bool banner = false)
    {
        string id = appId.ToString(CultureInfo.InvariantCulture);
        string folder = Path.Combine(cache, id);
        // Steam stores some assets one level deeper in a content-addressed directory.
        // Search only the current app and prefer the intended artwork over header fallbacks.
        string[] versions = [];
        try
        {
            if (Directory.Exists(folder))
            {
                ProfileStore.CheckPath(folder);
                versions = Directory.EnumerateDirectories(folder).Take(64)
                    .Where(path => Path.GetFileName(path) is { Length: 40 } hash && hash.All(Uri.IsHexDigit))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray();
            }
        }
        catch (Exception error) when (SteamGameDiscovery.Unavailable(error)) { }

        string[] names = banner
            ? ["library_hero.jpg", "library_header.jpg", "header.jpg"]
            : ["library_600x900.jpg", "library_capsule.jpg", "library_600x900.png", "library_header.jpg", "header.jpg"];
        foreach (var name in names)
        foreach (var path in new[] { Path.Combine(cache, id + "_" + name), Path.Combine(folder, name) }
            .Concat(versions.Select(dir => Path.Combine(dir, name))))
        {
            try
            {
                if (File.Exists(path) && Read(path) != null) return path;
            }
            catch (Exception error) when (SteamGameDiscovery.Unavailable(error)) { }
        }
        return null;
    }

    internal static byte[]? Read(string path)
    {
        ProfileStore.CheckPath(path);
        using var file = File.OpenRead(path);
        if (file.Length is < 4 or > MaximumBytes) return null;
        byte[] data = new byte[(int)file.Length];
        file.ReadExactly(data);
        if (file.ReadByte() != -1) return null;
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            if (data.Length < 24 || !data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
            return width is >= 1 and <= MaximumDimension && height is >= 1 and <= MaximumDimension ? data : null;
        }
        return BoundedJpeg(data) ? data : null;
    }

    // Check dimensions before sending local artwork to the desktop.
    static bool BoundedJpeg(byte[] bytes)
    {
        if (bytes[0] != 0xff || bytes[1] != 0xd8) return false;
        int index = 2;
        bool frame = false;
        while (index < bytes.Length)
        {
            if (bytes[index++] != 0xff) return false;
            while (index < bytes.Length && bytes[index] == 0xff) index++;
            if (index >= bytes.Length) return false;
            int marker = bytes[index++];
            if (marker == 0xda) return frame; // First scan.
            if (index + 2 > bytes.Length) return false;
            int size = bytes[index] * 256 + bytes[index + 1];
            if (size < 2 || size > bytes.Length - index) return false;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (frame || size < 8) return false;
                int height = bytes[index + 3] * 256 + bytes[index + 4];
                int width = bytes[index + 5] * 256 + bytes[index + 6];
                if (height is < 1 or > MaximumDimension || width is < 1 or > MaximumDimension) return false;
                frame = true;
            }
            index += size;
        }
        return false;
    }
}
