using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace UGEVR.Controller;

internal static partial class ProfilePackages
{
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9 _-]{0,62}[A-Za-z0-9]/\z|\A[A-Za-z0-9]/\z")]
    private static partial Regex SafeZipRootPattern();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])/\z", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedZipRootPattern();

    static readonly uint[] Crc32Table = BuildCrc32Table();

    static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
            table[i] = crc;
        }
        return table;
    }

    static (ZipArchiveEntry Manifest, ZipArchiveEntry Config, string Root) LocateSettings(ZipArchive zip)
    {
        ZipArchiveEntry? manifest = null;
        foreach (var entry in zip.Entries)
        {
            if (entry.Name != Manifest) continue;
            if (manifest != null) throw new FormatException("Expected one profile manifest.");
            manifest = entry;
        }
        if (manifest == null) throw new FormatException("Expected one profile manifest.");
        var root = manifest.FullName[..^Manifest.Length];
        if (root.Length != 0 && (!SafeZipRootPattern().IsMatch(root) || ReservedZipRootPattern().IsMatch(root)))
            throw new FormatException("Expected one safe profile ZIP root folder.");
        var expectedConfig = root + Config;
        ZipArchiveEntry? config = null;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName != expectedConfig) continue;
            if (config != null) throw new FormatException("Expected one config.txt beside the manifest.");
            config = entry;
        }
        if (config == null) throw new FormatException("Expected one config.txt beside the manifest.");
        return (manifest, config, root);
    }

    static void RequireSettingsZip(bool valid)
    {
        if (!valid) throw new FormatException("Unsupported or inconsistent settings ZIP headers or entries.");
    }

    static int ZipWord(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    static uint ZipDword(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    static uint ZipCrc(ReadOnlySpan<byte> payload)
    {
        uint crc = uint.MaxValue;
        var table = Crc32Table;
        foreach (var value in payload)
            crc = (crc >> 8) ^ table[(crc ^ value) & 0xff];
        return ~crc;
    }

    // Retain normal ZIP storage/deflate and entry-order flexibility. Verify both
    // views of each entry and consume the entire container before accepting it.
    static void ValidateSettingsEnvelope(byte[] archive, ZipArchive zip,
        ZipArchiveEntry manifest, byte[] manifestBytes, ZipArchiveEntry config, byte[] configBytes, string root)
    {
        const int endSize = 22, centralSize = 46, localSize = 30;
        ReadOnlySpan<byte> bytes = archive;
        RequireSettingsZip(bytes.Length >= endSize);
        var end = bytes[^endSize..];
        var count = zip.Entries.Count;
        RequireSettingsZip(ZipDword(end, 0) == 0x06054b50 && ZipDword(end, 4) == 0 &&
            ZipWord(end, 8) == count && ZipWord(end, 10) == count && ZipWord(end, 20) == 0);
        uint offset = ZipDword(end, 16);
        RequireSettingsZip(offset <= bytes.Length - endSize &&
            ZipDword(end, 12) == bytes.Length - endSize - offset);
        int directory = (int)offset, cursor = directory;
        var localRanges = new List<(int Start, int End)>(count);
        bool foundFolder = false;
        foreach (var entry in zip.Entries)
        {
            bool isFolder = entry != manifest && entry != config;
            if (isFolder)
            {
                RequireSettingsZip(!foundFolder && root.Length != 0 && entry.FullName == root && entry.Length == 0);
                foundFolder = true;
            }
            uint attributes = unchecked((uint)entry.ExternalAttributes);
            uint type = attributes >> 16 & 0xf000;
            RequireSettingsZip((attributes & 0x400) == 0 &&
                (isFolder ? type is 0 or 0x4000 : (type is 0 or 0x8000) && (attributes & 0x10) == 0));

            RequireSettingsZip(cursor <= bytes.Length - endSize - centralSize);
            var central = bytes[cursor..];
            Span<byte> nameBuffer = stackalloc byte[256];
            ReadOnlySpan<byte> name = entry.FullName.Length <= 85
                ? nameBuffer[..Utf8.GetBytes(entry.FullName.AsSpan(), nameBuffer)]
                : Utf8.GetBytes(entry.FullName);
            int flags = ZipWord(central, 8), method = ZipWord(central, 10);
            uint compressed = ZipDword(central, 20), length = ZipDword(central, 24);
            byte[] payload = entry == manifest ? manifestBytes : entry == config ? configBytes : [];
            RequireSettingsZip(ZipDword(central, 0) == 0x02014b50 &&
                (flags & ~(method == 8 ? 0x806 : 0x800)) == 0 && method is 0 or 8 &&
                ZipDword(central, 16) == ZipCrc(payload) && compressed == entry.CompressedLength &&
                length == payload.Length && (method != 0 || compressed == length) &&
                ZipWord(central, 28) == name.Length && ZipWord(central, 30) == 0 &&
                ZipWord(central, 32) == 0 && ZipWord(central, 34) == 0 &&
                cursor <= bytes.Length - endSize - centralSize - name.Length &&
                central.Slice(centralSize, name.Length).SequenceEqual(name));
            cursor += centralSize + name.Length;

            uint localOffset = ZipDword(central, 42);
            RequireSettingsZip(directory >= localSize + name.Length &&
                localOffset <= directory - localSize - name.Length);
            int start = (int)localOffset, payloadStart = start + localSize + name.Length;
            var local = bytes[start..];
            RequireSettingsZip(compressed <= directory - payloadStart && ZipDword(local, 0) == 0x04034b50 &&
                local.Slice(4, 22).SequenceEqual(central.Slice(6, 22)) &&
                ZipWord(local, 26) == name.Length && ZipWord(local, 28) == 0 &&
                local.Slice(localSize, name.Length).SequenceEqual(name));
            if (method == 0)
                RequireSettingsZip(bytes.Slice(payloadStart, (int)compressed).SequenceEqual(payload));
            else
                ValidateDeflate(archive, payloadStart, (int)compressed, payload);
            localRanges.Add((start, payloadStart + (int)compressed));
        }
        RequireSettingsZip(cursor == bytes.Length - endSize);
        localRanges.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int next = 0;
        foreach (var range in localRanges)
        {
            RequireSettingsZip(range.Start == next);
            next = range.End;
        }
        RequireSettingsZip(next == directory);
    }

    static void ValidateDeflate(byte[] archive, int start, int length, byte[] payload)
    {
        using var compressed = new ExactDeflateInput(archive, start, length);
        using var stream = new DeflateStream(compressed, CompressionMode.Decompress);
        var decoded = new byte[payload.Length];
        stream.ReadExactly(decoded);
        RequireSettingsZip(stream.ReadByte() == -1 && compressed.Position == length &&
            decoded.AsSpan().SequenceEqual(payload));
    }

    // DeflateStream normally buffers beyond the end marker and treats input EOF
    // as a normal end. Advance one byte at a time and refuse premature input EOF.
    sealed class ExactDeflateInput(byte[] archive, int start, int length) : MemoryStream(archive, start, length, false)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            if (Position == Length) throw new FormatException("Truncated settings ZIP deflate stream.");
            buffer[0] = (byte)base.ReadByte();
            return 1;
        }
    }
}
