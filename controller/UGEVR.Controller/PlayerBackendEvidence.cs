using System.Reflection.PortableExecutable;
using System.Text;

namespace UGEVR.Controller;

internal sealed partial class PlayerFileReader
{
    // Only for an otherwise ambiguous, native Windows player. A PDB basename
    // identifies a build variant, not the publisher or integrity of the file.
    internal string? PlayerBackend(PEHeaders headers, bool executable, out string? importedEntryPoint)
    {
        importedEntryPoint = null;
        var pe = headers.PEHeader;
        var flags = headers.CoffHeader.Characteristics;
        if (pe == null || (flags & Characteristics.ExecutableImage) == 0 ||
            ((flags & Characteristics.Dll) != 0) == executable ||
            pe.CorHeaderTableDirectory is not { RelativeVirtualAddress: 0, Size: 0 }) return null;
        int width = (headers.CoffHeader.Machine, pe.Magic) switch
        {
            (Machine.Amd64, PEMagic.PE32Plus) => 8,
            (Machine.I386, PEMagic.PE32) => 4,
            _ => 0
        };
        if (width == 0) return null;
        var directory = pe.DebugTableDirectory;
        const int entry = 28;
        if (directory.RelativeVirtualAddress <= 0 || directory.Size is < entry or > 32 * entry ||
            directory.Size % entry != 0) return null;
        byte[] table = Rva(headers, (uint)directory.RelativeVirtualAddress, directory.Size);
        string? backend = null;
        for (int i = 0; i < table.Length; i += entry)
        {
            if (U32(table, i + 12) != (uint)DebugDirectoryEntryType.CodeView) continue;
            uint size = U32(table, i + 16), rva = U32(table, i + 20), pointer = U32(table, i + 24);
            if (backend != null || U32(table, i) != 0 || size is < 26 or > 1024 || rva == 0 || pointer == 0 ||
                Offset(headers, rva, (int)size, out _) != pointer) return null;
            var data = Read(pointer, (int)size);
            if (!data.AsSpan(0, 4).SequenceEqual("RSDS"u8) || new Guid(data.AsSpan(4, 16)) == Guid.Empty ||
                U32(data, 20) == 0 || data[^1] != 0) return null;
            var path = data.AsSpan(24, data.Length - 25);
            foreach (byte c in path) if (c is < 32 or > 126) return null;
            var name = Encoding.ASCII.GetString(path[(path.LastIndexOfAny((byte)'/', (byte)'\\') + 1)..]);
            string prefix = executable ? "WindowsPlayer_player_Master_" :
                width == 8 ? "UnityPlayer_Win64_player_" : "UnityPlayer_Win32_player_";
            string suffix = width == 8 ? "_x64.pdb" : "_x86.pdb";
            if (name == prefix + "il2cpp" + suffix) backend = "il2cpp";
            else if (name == prefix + "mono" + suffix) backend = "mono";
            else return null;
        }
        if (backend == null || !executable) return backend;
        if (!ImportsUnityMain(headers, width, out var import)) return null;
        importedEntryPoint = import;
        return backend;
    }

    bool ImportsUnityMain(PEHeaders headers, int width, out string? import)
    {
        import = null;
        var pe = headers.PEHeader!;
        var directory = pe.ImportTableDirectory;
        const int descriptor = 20;
        // Recognize only a normal, unbound import table. Its last descriptor
        // must be entirely zero, even when UnityPlayer was found much earlier.
        if (pe.DelayImportTableDirectory is not { RelativeVirtualAddress: 0, Size: 0 } ||
            pe.BoundImportTableDirectory is not { RelativeVirtualAddress: 0, Size: 0 } ||
            directory.RelativeVirtualAddress <= 0 || directory.Size is < 2 * descriptor or > 33 * descriptor ||
            directory.Size % descriptor != 0) return false;
        byte[] table = Rva(headers, (uint)directory.RelativeVirtualAddress, directory.Size);
        if (table.AsSpan(table.Length - descriptor).ContainsAnyExcept((byte)0)) return false;
        var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remaining = 512;

        for (int i = 0; i < table.Length - descriptor; i += descriptor)
        {
            uint lookup = U32(table, i), name = U32(table, i + 12), address = U32(table, i + 16);
            if (U32(table, i + 4) != 0 || U32(table, i + 8) is not (0 or uint.MaxValue) ||
                name == 0 || address == 0) return false;
            string? module = ImportString(headers, name, 0);
            if (module == null || module.IndexOfAny(['/', '\\', ':']) >= 0 || !modules.Add(module)) return false;
            bool player = module.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase);
            if (!player && module.Contains("UnityPlayer", StringComparison.OrdinalIgnoreCase)) return false;
            if (!CheckImports(headers, lookup == 0 ? address : lookup, address, width, player, ref remaining, ref import)) return false;
        }
        return import != null;
    }

    bool CheckImports(PEHeaders headers, uint lookup, uint address, int width, bool player, ref int remaining, ref string? import)
    {
        // Unbound thunks must agree through the terminator. Read in blocks
        // within one backed section rather than seeking once per thunk.
        long offset = Offset(headers, lookup, width, out long available);
        var entries = Read(offset, (int)Math.Min(available, (remaining + 1) * width));

        for (int i = 0; i <= entries.Length - width; i += width)
        {
            uint rva = U32(entries, i);
            if (width == 8 && U32(entries, i + 4) != 0) return false;
            if (rva == 0)
                return i != 0 && (!player || import != null) && (lookup == address ||
                    entries.AsSpan(0, i + width).SequenceEqual(Rva(headers, address, i + width)));
            if (--remaining < 0 || rva > int.MaxValue) return false;
            string? method = ImportString(headers, rva, 2); // IMAGE_IMPORT_BY_NAME starts with a hint.
            if (method == null) return false;
            if (method is "UnityMain" or "UnityMain2")
            {
                if (!player || import != null) return false;
                import = method;
            }
        }
        return false;
    }

    string? ImportString(PEHeaders headers, uint rva, int skip)
    {
        long offset = Offset(headers, rva, skip + 2, out long available);
        byte[] bytes = Read(offset + skip, (int)Math.Min(available - skip, 256));
        int end = Array.IndexOf(bytes, (byte)0);
        if (end <= 0) return null;
        for (int i = 0; i < end; ++i) if (bytes[i] is < 33 or > 126) return null;
        return Encoding.ASCII.GetString(bytes, 0, end);
    }
}
