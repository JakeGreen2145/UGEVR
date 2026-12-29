#if WINDOWS
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class SteamTileArtwork
{
    const int MaximumBytes = 4 * 1024 * 1024, MaximumDimension = 2048;
    internal static Bitmap? Load(SteamUnityGame game) =>
        Load(game, 300, 450, ["library_600x900.jpg", "library_capsule.jpg", "library_header.jpg", "header.jpg"]);

    internal static Bitmap? LoadBanner(SteamUnityGame game) =>
        Load(game, 1920, 720, ["library_hero.jpg", "library_header.jpg", "header.jpg"]);

    static IEnumerable<string> Candidates(SteamUnityGame game, string[] names)
    {
        var id = game.AppId.ToString(CultureInfo.InvariantCulture);
        var folder = Path.Combine(game.ArtworkRoot, id);
        string[]? hashes = null;
        foreach (var name in names)
        {
            yield return Path.Combine(folder, name);
            yield return Path.Combine(game.ArtworkRoot, id + "_" + name);
            // Recent Steam clients keep each asset under a separate content hash.
            hashes ??= AssetFolders(folder);
            foreach (var hash in hashes) yield return Path.Combine(hash, name);
        }
    }

    static string[] AssetFolders(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            ProfileStore.CheckPath(folder);
            return new DirectoryInfo(folder).EnumerateDirectories().Take(32)
                .Where(dir => dir.Name.Length == 40 && dir.Name.All(char.IsAsciiHexDigit) &&
                    !dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(dir => dir.FullName).ToArray();
        }
        catch (Exception error) when (SteamGameDiscovery.Unavailable(error)) { return []; }
    }

    static Bitmap? Load(SteamUnityGame game, int maxWidth, int maxHeight, string[] names)
    {
        foreach (var path in Candidates(game, names))
        {
            try
            {
                if (!File.Exists(path)) continue;
                ProfileStore.CheckPath(path);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length is < 4 or > MaximumBytes) continue;
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                if (file.ReadByte() != -1 || !BoundedJpeg(bytes)) continue;
                using var input = new MemoryStream(bytes, writable: false);
                using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
                if (image.Width > MaximumDimension || image.Height > MaximumDimension) continue;
                double scale = Math.Min(1, Math.Min((double)maxWidth / image.Width, (double)maxHeight / image.Height));
                var result = new Bitmap(Math.Max(1, (int)Math.Round(image.Width * scale)),
                    Math.Max(1, (int)Math.Round(image.Height * scale)));
                try
                {
                    using var graphics = Graphics.FromImage(result);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(image, 0, 0, result.Width, result.Height);
                    return result;
                }
                catch
                {
                    result.Dispose();
                    throw;
                }
            }
            catch (Exception error) when (SteamGameDiscovery.Unavailable(error) ||
                                          error is ExternalException or OutOfMemoryException) { }
        }
        return null;
    }

    // Check compressed dimensions before GDI+ loads or allocates the image.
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
#endif
