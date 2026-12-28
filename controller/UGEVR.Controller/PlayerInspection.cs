using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UGEVR.Controller;

internal sealed class InspectionBudget
{
    // Keep room for 336 managed DLLs alongside the 48 fixed artifact probes.
    public const int MaximumFiles = 384, MaximumDirectoryEntries = 1024, MaximumOutput = 524288;
    public const long MaximumFileBytes = 134217728, MaximumTotalBytes = 536870912;
    readonly Stopwatch clock = Stopwatch.StartNew();
    public int Files;
    public long Bytes;
    public long Remaining => MaximumTotalBytes - Bytes;
    public void Check(long bytes = 0)
    {
        if (clock.Elapsed.TotalSeconds > 10) throw new InspectionRefusal("time_budget_exceeded");
        if (bytes < 0 || bytes > MaximumTotalBytes - Bytes) throw new InspectionRefusal("total_read_budget_exceeded");
        Bytes += bytes;
    }
}
internal sealed class InspectionRefusal(string code) : Exception(code) { public string Code { get; } = code; }
internal sealed record ManagedFileFacts(string AssemblyName, string AssemblyVersion, string ModuleMvid,
    bool IlOnly, bool Requires32Bit, bool Prefers32Bit, string[] PipelineReferences, string[] VersionAttributes,
    string[] EngineMethods)
{
    internal InteropSurface? Interop { get; init; }
}
internal sealed record PeFileFacts(string Machine, string MachineCode, string Format, string ImageKind,
    string[] RetainedExportNames, string[] FixedProductVersions, ManagedFileFacts? Managed);
internal sealed record ArtifactFacts(string Path, string Role, string State, long? Length = null,
    string? Sha256 = null, PeFileFacts? Pe = null, int? Il2CppMetadataVersion = null, string? ReasonCode = null);
internal sealed record EvidenceVersion(string Artifact, string Source, string Value, string? Family, string? ReleaseTag);

// Reads data from one opened file. It never loads an assembly or native module.
internal sealed class PlayerFileReader(FileStream file, InspectionBudget budget, bool inspectInterop = false)
{
    readonly byte[] exportBuffer = new byte[256];
    static string? MatchExportMarker(ReadOnlySpan<byte> name) => name.Length switch
    {
        9 => name.SequenceEqual("UnityMain"u8) ? "UnityMain" : null,
        17 => name.SequenceEqual("il2cpp_domain_get"u8) ? "il2cpp_domain_get"
            : name.SequenceEqual("il2cpp_object_new"u8) ? "il2cpp_object_new" : null,
        18 => name.SequenceEqual("mono_thread_attach"u8) ? "mono_thread_attach" : null,
        19 => name.SequenceEqual("mono_runtime_invoke"u8) ? "mono_runtime_invoke"
            : name.SequenceEqual("il2cpp_gchandle_new"u8) ? "il2cpp_gchandle_new" : null,
        20 => name.SequenceEqual("mono_get_root_domain"u8) ? "mono_get_root_domain"
            : name.SequenceEqual("il2cpp_thread_attach"u8) ? "il2cpp_thread_attach"
            : name.SequenceEqual("il2cpp_resolve_icall"u8) ? "il2cpp_resolve_icall"
            : name.SequenceEqual("il2cpp_gchandle_free"u8) ? "il2cpp_gchandle_free" : null,
        21 => name.SequenceEqual("mono_jit_init_version"u8) ? "mono_jit_init_version"
            : name.SequenceEqual("il2cpp_runtime_invoke"u8) ? "il2cpp_runtime_invoke" : null,
        _ => null
    };
    internal static bool PipelineName(string name) => name is "Unity.RenderPipelines.Universal.Runtime" or "Unity.RenderPipelines.HighDefinition.Runtime" or "Unity.RenderPipelines.Core.Runtime";
    byte[] Read(long offset, int count)
    {
        budget.Check(count);
        if (offset < 0 || count < 0 || offset > file.Length - count) throw new InspectionRefusal("truncated_or_invalid_offset");
        byte[] bytes = new byte[count];file.Position = offset;file.ReadExactly(bytes);return bytes;
    }
    void ReadInto(long offset, Span<byte> destination)
    {
        budget.Check(destination.Length);
        if (offset < 0 || offset > file.Length - destination.Length) throw new InspectionRefusal("truncated_or_invalid_offset");
        file.Position = offset;
        file.ReadExactly(destination);
    }
    static ushort U16(byte[] b, int i) => (ushort)(b[i] | b[i + 1] << 8);
    static uint U32(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
    public int Il2CppHeader()
    {
        var header = Read(0, 8);
        if (U32(header, 0) != 0xfab11baf) throw new InspectionRefusal("il2cpp_metadata_magic_mismatch");
        int version = checked((int)U32(header, 4));
        if (version < 1 || version > 100) throw new InspectionRefusal("il2cpp_metadata_version_out_of_range");
        return version; // Header evidence, not validation of every metadata table.
    }
    public PeFileFacts Pe()
    {
        var dos = Read(0, 64);
        if (U16(dos, 0) != 0x5a4d) throw new InspectionRefusal("not_pe");
        uint start = U32(dos, 60);
        if (start < 64 || start > 1048576) throw new InspectionRefusal("pe_header_offset_out_of_range");
        var coff = Read(start, 24);
        if (U32(coff, 0) != 0x4550) throw new InspectionRefusal("pe_signature_mismatch");
        int sections = U16(coff, 6), optional = U16(coff, 20);
        if (sections < 1 || sections > 96 || optional < 96 || optional > 4096) throw new InspectionRefusal("pe_header_shape_refused");
        _ = Read(start + 24, checked(optional + sections * 40));
        file.Position = 0;
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var headers = pe.PEHeaders;
        if (headers.PEHeader == null) throw new InspectionRefusal("missing_pe_optional_header");
        ushort machine = U16(coff, 4);
        string architecture = machine switch { 0x8664 => "x64", 0x14c => "x86", 0xaa64 => "arm64", 0x1c4 => "arm", _ => "other_or_unknown" };
        string format = headers.PEHeader.Magic switch { PEMagic.PE32 => "PE32", PEMagic.PE32Plus => "PE32+", _ => "unknown" };
        if ((machine == 0x8664 && format != "PE32+") || (machine == 0x14c && format != "PE32")) throw new InspectionRefusal("machine_optional_header_conflict");
        string kind = (headers.CoffHeader.Characteristics & Characteristics.Dll) != 0 ? "dll" :
            (headers.CoffHeader.Characteristics & Characteristics.ExecutableImage) != 0 ? "executable_image" : "other_image";
        var exports = Exports(headers);
        var versions = ProductVersions(headers);
        return new(architecture, "0x" + machine.ToString("x4", CultureInfo.InvariantCulture), format, kind, exports, versions, Managed(pe));
    }
    long Offset(PEHeaders h, uint rva, int length)
    {
        if (length < 0) throw new InspectionRefusal("invalid_rva");
        foreach (var section in h.SectionHeaders)
        {
            long delta = (long)rva - section.VirtualAddress;
            if (delta >= 0 && delta <= (long)section.SizeOfRawData - length)
            {
                long result = checked((long)section.PointerToRawData + delta);
                if (result < 0 || result > file.Length - length) break;
                return result;
            }
        }
        throw new InspectionRefusal("rva_outside_backed_section");
    }
    byte[] Rva(PEHeaders h, uint rva, int count) => Read(Offset(h, rva, count), count);
    string? ExportNameIfMarker(PEHeaders h, uint rva)
    {
        long offset = Offset(h, rva, 1);
        int available = (int)Math.Min(256, file.Length - offset);
        var sections = h.SectionHeaders;
        for (int s = 0; s < sections.Length; ++s)
        {
            var section = sections[s];
            if (offset >= section.PointerToRawData && offset < (long)section.PointerToRawData + section.SizeOfRawData)
                available = Math.Min(available, checked((int)((long)section.PointerToRawData + section.SizeOfRawData - offset)));
        }
        var span = exportBuffer.AsSpan(0, available);
        ReadInto(offset, span);
        int end = span.IndexOf((byte)0);
        if (end < 0) throw new InspectionRefusal("export_name_bound_or_encoding");
        for (int i = 0; i < end; ++i)
            if (span[i] > 127) throw new InspectionRefusal("export_name_bound_or_encoding");
        if (end < 9 || end > 21) return null;
        return MatchExportMarker(span[..end]);
    }
    string[] Exports(PEHeaders h)
    {
        var directory = h.PEHeader!.ExportTableDirectory;
        if (directory.RelativeVirtualAddress == 0 && directory.Size == 0) return [];
        if (directory.Size < 40) throw new InspectionRefusal("export_directory_truncated");
        var table = Rva(h, checked((uint)directory.RelativeVirtualAddress), 40);
        uint count = U32(table, 24), functionCount = U32(table, 20);
        if (count > 16384 || functionCount > 65536) throw new InspectionRefusal("export_name_count_exceeded");
        if(count == 0)return [];
        var names = Rva(h, U32(table, 32), checked((int)count * 4));
        var ordinals = Rva(h, U32(table, 36), checked((int)count * 2));
        var functions = Rva(h, U32(table, 28), checked((int)functionCount * 4));
        var sections = h.SectionHeaders;
        uint imageSize = (uint)h.PEHeader!.SizeOfImage;
        var retained = new SortedSet<string>(StringComparer.Ordinal);
        int lastSection = 0;
        for (int i = 0; i < count; ++i)
        {
            budget.Check();string? name = ExportNameIfMarker(h, U32(names, i * 4));
            int ordinal=U16(ordinals,i*2);
            if(ordinal>=functionCount)throw new InspectionRefusal("export_ordinal_out_of_range");
            uint address=U32(functions,ordinal*4);
            if(address==0)throw new InspectionRefusal("export_function_address_missing");
            // Exported data may legitimately occupy a zero-filled virtual section.
            // The table address must belong to the image; retained API markers also
            // require a file-backed address, without claiming callable code.
            bool inImage = false;
            if (address < imageSize && sections.Length > 0)
            {
                var cached = sections[lastSection];
                if ((long)address >= cached.VirtualAddress &&
                    (long)address - cached.VirtualAddress < Math.Max(cached.VirtualSize, cached.SizeOfRawData))
                {
                    inImage = true;
                }
                else
                {
                    for (int s = 0; s < sections.Length; ++s)
                    {
                        var section = sections[s];
                        if ((long)address >= section.VirtualAddress &&
                            (long)address - section.VirtualAddress < Math.Max(section.VirtualSize, section.SizeOfRawData))
                        {
                            lastSection = s;
                            inImage = true;
                            break;
                        }
                    }
                }
            }
            if (!inImage) throw new InspectionRefusal("export_address_outside_image");
            if (name != null) { _ = Offset(h,address,1);retained.Add(name); }
        }
        return retained.ToArray(); // Named table entries are not callable-implementation proof.
    }
    string[] ProductVersions(PEHeaders h)
    {
        var resource = h.PEHeader!.ResourceTableDirectory;
        if (resource.RelativeVirtualAddress == 0 && resource.Size == 0) return [];
        if (resource.RelativeVirtualAddress <= 0 || resource.Size < 16) throw new InspectionRefusal("resource_directory_invalid");
        byte[] Relative(uint offset, int size)
        {
            if ((long)offset + size > resource.Size) throw new InspectionRefusal("resource_offset_out_of_range");
            return Rva(h, checked((uint)resource.RelativeVirtualAddress + offset), size);
        }
        List<(uint Name, uint Next)> Directory(uint at)
        {
            var header = Relative(at, 16);int count = U16(header, 12) + U16(header, 14);
            if (count > 64) throw new InspectionRefusal("resource_directory_entry_bound");
            var entries = Relative(checked(at + 16), count * 8);var result = new List<(uint, uint)>();
            for (int i = 0; i < count; ++i) result.Add((U32(entries, i * 8), U32(entries, i * 8 + 4)));
            return result;
        }
        uint Child(uint value)
        {if ((value & 0x80000000) == 0) throw new InspectionRefusal("resource_directory_shape");return value & 0x7fffffff;}
        var versionEntries = Directory(0).Where(e => e.Name == 16).ToArray();
        if (versionEntries.Length > 1) throw new InspectionRefusal("duplicate_version_resource_type");
        var versions = new SortedSet<string>(StringComparer.Ordinal);int blobs = 0;
        foreach (var type in versionEntries) foreach (var name in Directory(Child(type.Next))) foreach (var language in Directory(Child(name.Next)))
        {
            if (++blobs > 4 || (language.Next & 0x80000000) != 0) throw new InspectionRefusal("version_resource_count_or_shape");
            var entry = Relative(language.Next, 16);uint size = U32(entry, 4);
            if (size < 6 || size > 65536) throw new InspectionRefusal("version_resource_size_bound");
            var bytes = Rva(h, U32(entry, 0), checked((int)size));
            int block = U16(bytes, 0), valueLength = U16(bytes, 2), cursor = 6;
            if (block > bytes.Length || block < 6) throw new InspectionRefusal("version_block_invalid");
            while (cursor + 2 <= block && U16(bytes, cursor) != 0) cursor += 2;
            if (cursor + 2 > block || Encoding.Unicode.GetString(bytes, 6, cursor - 6) != "VS_VERSION_INFO") throw new InspectionRefusal("version_key_invalid");
            cursor = (cursor + 2 + 3) & ~3;
            if (U16(bytes,4)!=0 || valueLength < 52 || cursor > block - 52 || valueLength>block-cursor || U32(bytes, cursor) != 0xfeef04bd) throw new InspectionRefusal("fixed_version_info_invalid");
            uint ms = U32(bytes, cursor + 16), ls = U32(bytes, cursor + 20);
            versions.Add(FormattableString.Invariant($"{ms >> 16}.{ms & 65535}.{ls >> 16}.{ls & 65535}"));
        }
        return versions.ToArray();
    }
    ManagedFileFacts? Managed(PEReader pe)
    {
        if (!pe.HasMetadata) return null;
        if (pe.PEHeaders.CorHeader == null || pe.PEHeaders.CorHeader.MetadataDirectory.Size > 16777216) throw new InspectionRefusal("managed_metadata_size_bound");
        budget.Check(pe.PEHeaders.CorHeader.MetadataDirectory.Size);
        var reader = pe.GetMetadataReader();
        if (!reader.IsAssembly || reader.GetHeapSize(HeapIndex.String) > 1048576 || reader.AssemblyReferences.Count > 512) throw new InspectionRefusal("managed_metadata_shape_or_count_bound");
        string Text(StringHandle handle)
        {
            string s = reader.GetString(handle);
            if (s.Length > 256) throw new InspectionRefusal("metadata_string_bound_or_encoding");
            for (int i = 0; i < s.Length; ++i)
                if (char.IsControl(s[i])) throw new InspectionRefusal("metadata_string_bound_or_encoding");
            return s;
        }
        var assembly = reader.GetAssemblyDefinition();string identity = Text(assembly.Name);
        var references = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var handle in reader.AssemblyReferences)
        {budget.Check();var reference = reader.GetAssemblyReference(handle);string name = Text(reference.Name);if (PipelineName(name)) references.Add(name + ", Version=" + reference.Version);}
        var versions = new SortedSet<string>(StringComparer.Ordinal);int attributes = 0;
        foreach (var handle in assembly.GetCustomAttributes())
        {
            if (++attributes > 512) throw new InspectionRefusal("managed_attribute_count_bound");
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var member = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (Text(type.Namespace) != "System.Reflection" || Text(type.Name) is not ("AssemblyFileVersionAttribute" or "AssemblyInformationalVersionAttribute")) continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length > 1024 || blob.ReadUInt16() != 1) throw new InspectionRefusal("managed_version_attribute_invalid");
            string? value = blob.ReadSerializedString();
            if (value == null || value.Length > 256 || value.Any(char.IsControl)) throw new InspectionRefusal("managed_version_string_invalid");
            versions.Add(value);
        }
        var flags = pe.PEHeaders.CorHeader.Flags;
        return new(identity, assembly.Version.ToString(), reader.GetGuid(reader.GetModuleDefinition().Mvid).ToString("D"),
            flags.HasFlag(CorFlags.ILOnly), flags.HasFlag(CorFlags.Requires32Bit), flags.HasFlag(CorFlags.Prefers32Bit), references.ToArray(), versions.ToArray(),
            identity == "UnityEngine.CoreModule" ? EngineAdapterFacts.Methods(reader, budget) : [])
        {
            Interop = inspectInterop && identity == "UnityEngine.CoreModule" ? InteropInspection.Read(pe, reader, budget) : null
        };
    }
}

internal sealed partial class PlayerInspection
{
    internal EngineAdapterFacts? Adapter { get; private set; }
    internal static EngineAdapterFacts CheckLaunch(string path, string executableHash, string? expected,
        string? distribution, string? gameRoot, out string loader, out (string Path, string? Hash)[] backend)
    {
        var inspection = new PlayerInspection(path);
        inspection.Run();
        var adapter = inspection.Adapter!;
        var pin = adapter.Launch.Pin ?? throw new InvalidOperationException(adapter.Launch.Refusal);
        if (inspection.artifacts.Single(a => a.Role == "selected_executable").Sha256 != executableHash ||
            expected != null && !string.Equals(expected, pin, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Adapter inputs changed. Inspect this build again before launch.");
        var product = inspection.product;
        if (adapter.Route == AdapterLaunch.Il2CppCandidate)
        {
            if (product.State is not ("absent" or "diagnostic_pins_only"))
                throw new InvalidOperationException($"IL2CPP loader preflight refused ({product.State}). Use a clean copy or the pinned x64 {Il2CppProduct} package. Do not mix loaders.");
            if (gameRoot != null && !Path.TrimEndingDirectorySeparator(gameRoot).Equals(inspection.root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Deploy the loader beside the selected player executable.");
            _ = RequireIl2CppPayload(distribution ?? inspection.root, distribution != null);
            loader = Il2CppProduct;
            backend = BackendInventory(inspection.artifacts);
            return adapter;
        }
        if (product.State is not ("absent" or "mono_pinned"))
            throw new InvalidOperationException($"Loader preflight refused ({product.State}). Use a clean copy or restore the exact x64 Mono package. Do not mix loaders.");
        bool unity = inspection.artifacts.Any(a => a.Role == "unity_player_module" && a.State != "absent");
        loader = "development_helper";
        if (unity || product.State == "mono_pinned" || distribution != null && RequiresPayloadCheck(distribution))
        {
            if (gameRoot != null && !Path.TrimEndingDirectorySeparator(gameRoot).Equals(inspection.root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Deploy the loader beside the selected player executable.");
            RequirePayload(distribution ?? inspection.root, distribution != null);
            loader = MonoProduct;
        }
        // Deployment changes the loader inventory. Compare the original player
        // inputs separately so that a valid loader cannot mask a backend swap.
        backend = BackendInventory(inspection.artifacts);
        return adapter;
    }

    static (string Path, string? Hash)[] BackendInventory(List<ArtifactFacts> items) =>
        items.Where(a => a.Role is "selected_executable" or "unity_player_module"
            or "mono_runtime_candidate" or "managed_inventory" or "il2cpp_native_candidate"
            or "il2cpp_metadata_candidate" or "interop_wrapper_candidate" or "unhollower_candidate"
            or "shipped_xr_plugin_candidate")
            .OrderBy(a => a.Path, StringComparer.Ordinal).Select(a => (a.Path, a.Sha256)).ToArray();

    // Runs the full pinned IL2CPP preflight chain (adapter pin, x64 direct-icall exports,
    // shipped XR conflict refusal, pinned BepInEx IL2CPP loader, and x64 native stereo runtime)
    // and enforces the live retail confirmation gate fail-closed.
    internal static EngineAdapterFacts CheckIl2CppOptInLaunch(
        string path,
        string executableHash,
        string? expected,
        string? distribution,
        string? gameRoot,
        bool allowUnverifiedLiveRetailForTest,
        out string loader,
        out (string Path, string? Hash)[] backend,
        out string[] verifiedNativeSubsystems)
    {
        if (!AdapterLaunch.ValidFingerprint(expected))
            throw new InvalidOperationException("IL2CPP launch refused (missing_adapter_pin): --expected-adapter-sha256 from a prior inspect report is required.");
        var inspection = new PlayerInspection(path);
        inspection.Run();
        var adapter = inspection.Adapter!;
        if (adapter.InputsSha256 == null)
            throw new InvalidOperationException($"IL2CPP launch refused ({adapter.Route}): incomplete inspection evidence. {adapter.NextStep}");
        if (inspection.artifacts.Single(a => a.Role == "selected_executable").Sha256 != executableHash ||
            !string.Equals(expected, adapter.InputsSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Adapter inputs changed. Inspect this build again before launch.");

        if (adapter.Route is not (AdapterLaunch.Il2CppCandidate or "il2cpp_host_unavailable") || adapter.Il2Cpp is not { Candidate: true } il2cpp)
            throw new InvalidOperationException($"IL2CPP launch refused ({adapter.Route}). {adapter.NextStep}");
        if (il2cpp.UnhollowerFiles.Length > 0 || il2cpp.PartialInterop)
            throw new InvalidOperationException("IL2CPP launch refused (loader_conflict): Unhollower or partial interop files are present. Use a clean player copy with the pinned Il2CppInterop loader.");

        var readiness = il2cpp.NativeRuntimeReadiness;
        if (!readiness.DirectIcallExportObserved || readiness.MissingNativeExports.Length > 0)
            throw new InvalidOperationException(
                "IL2CPP launch refused (missing_direct_icall_exports): GameAssembly.dll is missing required exports: " +
                string.Join(", ", readiness.MissingNativeExports) + ".");
        if (readiness.ShippedXrPlugins.Length > 0)
            throw new InvalidOperationException(
                "IL2CPP launch refused (shipped_xr_conflict): shipped XR plugin(s) observed (" +
                string.Join(", ", readiness.ShippedXrPlugins) + "). Isolate XR runtime conflicts before IL2CPP launch.");

        var product = inspection.product;
        if (product.State is not ("absent" or "diagnostic_pins_only"))
            throw new InvalidOperationException($"IL2CPP loader preflight refused ({product.State}). Use a clean copy or the pinned x64 {Il2CppProduct} package. Do not mix loaders.");
        if (gameRoot != null && !Path.TrimEndingDirectorySeparator(gameRoot).Equals(inspection.root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Deploy the loader beside the selected player executable.");

        verifiedNativeSubsystems = RequireIl2CppPayload(distribution ?? inspection.root, distribution != null);

        if (!Il2CppPreflight.LiveRetailConfirmationPassed && !allowUnverifiedLiveRetailForTest)
            throw new InvalidOperationException(
                "IL2CPP launch refused (il2cpp_live_retail_unconfirmed): Pinned IL2CPP loader and x64 native stereo runtime passed offline preflight, but production IL2CPP launch remains gated until live retail confirmation passes with zero exit crashes and zero lingering SteamVR processes.");

        loader = Il2CppProduct;
        backend = BackendInventory(inspection.artifacts);
        return adapter;
    }
    readonly InspectionBudget budget = new();
    readonly List<ArtifactFacts> artifacts = [];
    readonly List<string> issues = [];
    readonly byte[] hashBuffer = new byte[65536];
    readonly string executable, root;
    bool discoveryComplete = true;
    public PlayerInspection(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length > 4096) throw new InspectionRefusal("absolute_game_executable_required");
        executable = Path.GetFullPath(path);root = Path.GetDirectoryName(executable) ?? throw new InspectionRefusal("installation_root_missing");
    }
    static void PathCheck(string path)
    {
        var parents = new List<string>();for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p)) parents.Add(p);
        for (int i = parents.Count - 1; i >= 0; --i)
            if ((File.GetAttributes(parents[i]) & FileAttributes.ReparsePoint) != 0) throw new InspectionRefusal("reparse_path_refused");
    }
    string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
    ArtifactFacts Inspect(string relative, string role, string format = "pe")
    {
        if (budget.Files == InspectionBudget.MaximumFiles) throw new InspectionRefusal("artifact_count_exceeded");
        ++budget.Files;
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (Path.GetRelativePath(root, path).StartsWith("..", StringComparison.Ordinal)) throw new InspectionRefusal("discovery_path_escape");
        long? length = null;string? hash = null;
        try
        {
            budget.Check();PathCheck(path);
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) return Add(new(Relative(path), role, "malformed", ReasonCode: "expected_regular_file"));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = stream.Length;
            if (length > InspectionBudget.MaximumFileBytes) return Add(new(Relative(path), role, "refused", length, ReasonCode: "artifact_size_exceeded"));
            var before = new FileInfo(path);long originalLength = before.Length;DateTime originalTime = before.LastWriteTimeUtc;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (stream.Position < stream.Length)
            {
                budget.Check();int count=(int)Math.Min(hashBuffer.Length,Math.Min(stream.Length-stream.Position,budget.Remaining));
                if(count==0)throw new InspectionRefusal("total_read_budget_exceeded");
                int read=stream.Read(hashBuffer,0,count);if(read==0)throw new EndOfStreamException();
                budget.Check(read);sha.AppendData(hashBuffer.AsSpan(0,read));
            }
            Span<byte> digest = stackalloc byte[32];
            sha.GetHashAndReset(digest);
            hash = Convert.ToHexStringLower(digest);
            var parser = new PlayerFileReader(stream, budget, role == "interop_wrapper_candidate");PeFileFacts? pe = null;int? metadata = null;
            if (format == "pe") pe = parser.Pe();else if (format == "il2cpp") metadata = parser.Il2CppHeader();
            var after = new FileInfo(path);
            if (stream.Length != originalLength || after.Length != originalLength || after.LastWriteTimeUtc != originalTime) throw new InspectionRefusal("file_changed_during_inspection");
            return Add(new(Relative(path), role, "observed", length, hash, pe, metadata));
        }
        catch (FileNotFoundException) {return Add(new(Relative(path), role, "absent"));}
        catch (DirectoryNotFoundException) {return Add(new(Relative(path), role, "absent"));}
        catch (UnauthorizedAccessException) {return Add(new(Relative(path), role, "inaccessible", length, hash, ReasonCode: "access_denied"));}
        catch (InspectionRefusal error) when (error.Code is not ("time_budget_exceeded" or "total_read_budget_exceeded")) {return Add(new(Relative(path), role, "refused", length, hash, ReasonCode: error.Code));}
        catch (Exception error) when (error is BadImageFormatException or EndOfStreamException or OverflowException or ArgumentOutOfRangeException) {return Add(new(Relative(path), role, "malformed", length, hash, ReasonCode: "malformed_pe_or_metadata"));}
        catch (IOException) {return Add(new(Relative(path), role, "inaccessible", length, hash, ReasonCode: "io_failure"));}
    }
    ArtifactFacts Add(ArtifactFacts value) {artifacts.Add(value);return value;}
    string[] Entries(string directory)
    {
        try
        {
            budget.Check();PathCheck(directory);var entries = new List<string>();
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                budget.Check();if (entries.Count == InspectionBudget.MaximumDirectoryEntries) throw new InspectionRefusal("directory_entry_count_exceeded");entries.Add(path);
            }
            return entries.Order(StringComparer.Ordinal).ToArray();
        }
        catch (FileNotFoundException) {return [];}
        catch (DirectoryNotFoundException) {return [];}
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InspectionRefusal)
        {discoveryComplete = false;issues.Add(error is InspectionRefusal r ? r.Code : error is UnauthorizedAccessException ? "directory_access_denied" : "directory_io_failure");return [];}
    }
    public (object Report, int Exit) Run()
    {
        ArtifactFacts? selected = null;string[] dataCandidates = [];string? data = null;
        try
        {
            selected = Inspect(Path.GetFileName(executable), "selected_executable");
            if (selected.State == "observed" && selected.Pe != null)
            {
                var entries = Entries(root);
                dataCandidates = entries.Where(p => Path.GetFileName(p).EndsWith("_Data", StringComparison.OrdinalIgnoreCase)).Select(Relative).ToArray();
                string expected = Path.GetFileNameWithoutExtension(executable) + "_Data";
                var matching = dataCandidates.Where(p => string.Equals(p, expected, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length == 1) data = matching[0];else if (matching.Length > 1) {discoveryComplete = false;issues.Add("ambiguous_matching_data_directories");}
                else issues.Add("matching_data_directory_not_observed");
                Inspect("UnityPlayer.dll", "unity_player_module");
                var gameAssembly = Inspect("GameAssembly.dll", "il2cpp_native_candidate");
                Inspect("BepInEx/interop/UnityEngine.CoreModule.dll", "interop_wrapper_candidate");
                foreach (string dependency in new[] { "Il2CppInterop.Runtime.dll", "Il2CppInterop.Common.dll",
                    "Il2CppInterop.Generator.dll", "BepInEx.Unity.IL2CPP.dll", "BepInEx.Core.dll", "0Harmony.dll" })
                    Inspect("BepInEx/core/" + dependency, "adapter_dependency_candidate");
                Inspect("dotnet/coreclr.dll", "adapter_dependency_candidate");
                foreach (string path in new[] { "MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll", "MonoBleedingEdge/EmbedRuntime/mono-2.0-sgen.dll", "Mono/EmbedRuntime/mono.dll", "Mono/mono.dll" }) Inspect(path, "mono_runtime_candidate");
                foreach (string path in new[] { "winhttp.dll", "version.dll", "dxgi.dll", "d3d11.dll", "winmm.dll", "UnityVRRenderBridge.dll", "BepInEx/core/BepInEx.dll", "BepInEx/core/BepInEx.Preloader.dll", "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", "MelonLoader/MelonLoader.dll" }) Inspect(path, "loader_or_deployment_inventory");
                foreach (string path in new[] { "doorstop_config.ini", "BepInEx/config/dev.codex.unityvrinjector.cfg" }) Inspect(path, "loader_or_deployment_inventory", "bytes");
                product = ReadProduct();
                if (data != null)
                {
                    Inspect(data + "/il2cpp_data/Metadata/global-metadata.dat", "il2cpp_metadata_candidate", "il2cpp");
                    foreach (string path in new[] { "/Mono/mono.dll", "/Mono/EmbedRuntime/mono.dll", "/MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll", "/MonoBleedingEdge/EmbedRuntime/mono-2.0-sgen.dll" })
                        Inspect(data + path, "mono_runtime_candidate");
                    foreach (string path in Entries(Path.Combine(root, data, "Managed")))
                        if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase)) Inspect(Relative(path), "managed_inventory");
                }
                if (gameAssembly.State == "observed")
                {
                    foreach (string dll in Il2CppNativeRuntimeFileNames)
                        Inspect(Il2CppPluginDirectoryPrefix + dll, "il2cpp_native_runtime_candidate");
                    if (data != null)
                    {
                        foreach (string xrPlugin in ShippedXrPluginRelativePaths)
                            Inspect(data + "/" + xrPlugin, "shipped_xr_plugin_candidate");
                    }
                }
            }
        }
        catch (InspectionRefusal error) {discoveryComplete = false;issues.Add(error.Code);}
        bool engine = artifacts.Any(a => a.State == "observed" && (a.Role == "managed_inventory" && a.Pe?.Managed?.AssemblyName is "UnityEngine" or "UnityEngine.CoreModule" || a.Role == "unity_player_module" && a.Pe?.RetainedExportNames.Contains("UnityMain") == true));
        bool mono = artifacts.Any(a => a.Role == "mono_runtime_candidate" && a.State == "observed" &&
            a.Pe is { Managed: null, ImageKind: "dll" } && a.Pe.RetainedExportNames.Contains("mono_get_root_domain") && a.Pe.RetainedExportNames.Contains("mono_runtime_invoke"));
        var preflight = Il2CppPreflight.Describe(artifacts);
        bool il2cpp = preflight?.Candidate == true;
        var versions = artifacts.Where(a => a.State == "observed" && (a.Role == "unity_player_module" && a.Pe?.RetainedExportNames.Contains("UnityMain")==true || a.Role == "managed_inventory" && a.Pe?.Managed?.AssemblyName is "UnityEngine" or "UnityEngine.CoreModule"))
            .SelectMany(a => (a.Pe?.FixedProductVersions ?? []).Select(v => VersionEvidence(a.Path, "pe_fixed_product_version", v)).Concat((a.Pe?.Managed?.VersionAttributes ?? []).Select(v => VersionEvidence(a.Path, "managed_version_attribute", v)))).ToArray();
        var families = versions.Select(v => v.Family).Where(v => v != null).Distinct(StringComparer.Ordinal).ToArray();
        bool versionConflict=families.Length>1 || versions.Where(v=>v.ReleaseTag!=null).Select(v=>v.Family+":"+v.ReleaseTag).Distinct(StringComparer.Ordinal).Count()>1;
        bool architectureConflict=selected?.Pe!=null && artifacts.Any(a=>a.State=="observed" && a.Pe!=null && a.Pe.Managed==null && (a.Role is "unity_player_module" or "mono_runtime_candidate" or "il2cpp_native_candidate" or "il2cpp_native_runtime_candidate") && a.Pe.MachineCode!=selected.Pe.MachineCode);
        var pipeline = artifacts.Where(a => a.State == "observed" && a.Role == "managed_inventory" && a.Pe?.Managed != null).Select(a => new { Artifact = a.Path, Identity = a.Pe!.Managed!.AssemblyName, a.Pe.Managed.AssemblyVersion, References = a.Pe.Managed.PipelineReferences })
            .Where(a => PlayerFileReader.PipelineName(a.Identity) || a.References.Length != 0).ToArray();
        var loaders = artifacts.Where(a => a.Role == "loader_or_deployment_inventory" && a.State != "absent").Select(a => new { a.Path, a.State, a.Sha256, ManagedIdentity = a.Pe?.Managed?.AssemblyName }).ToArray();
        bool conflict = loaders.Any(a => a.ManagedIdentity?.StartsWith("BepInEx", StringComparison.Ordinal) == true) && loaders.Any(a => a.ManagedIdentity == "MelonLoader");
        bool mainOk = selected?.State == "observed" && selected.Pe != null;
        bool complete = discoveryComplete && artifacts.All(a => a.State is "observed" or "absent");
        Adapter = EngineAdapterFacts.Describe(artifacts, selected?.Pe, complete, mono, preflight, architectureConflict, versionConflict, conflict);
        var report = new
        {
            SchemaVersion = 1, Command = "inspect", State = mainOk && discoveryComplete ? "completed" : "refused", InstallationRoot = root,
            RuntimeSupportEstablished = false, TestedCompatibilityEstablished = false, WritesPerformed = false,
            EngineAdapter = Adapter,
            SelectedExecutable = selected, DiscoveryComplete = discoveryComplete, EvidenceComplete = complete,
            Scope = new { DataDirectory = data, AdjacentDataCandidates = dataCandidates, RecursiveSearch = false, MaximumArtifacts = InspectionBudget.MaximumFiles, MaximumDirectoryEntries = InspectionBudget.MaximumDirectoryEntries, MaximumArtifactBytes = InspectionBudget.MaximumFileBytes, MaximumTotalReadBytes = InspectionBudget.MaximumTotalBytes, MaximumOutputBytes = InspectionBudget.MaximumOutput, ElapsedBudgetSeconds = 10, FilesAttempted = budget.Files, BytesCharged = budget.Bytes },
            Unity = new { Interpretation = !discoveryComplete ? "unknown_incomplete_inventory" : engine ? "unity_content_candidate" : "unconfirmed", RuntimeUnityVersion="unobserved", VersionState = versionConflict ? "conflicting_version_evidence" : families.Length == 1 ? "version_family_evidence" : "unknown", VersionFamily = !versionConflict&&families.Length == 1 ? families[0] : null, VersionEvidence = versions },
            Backend = new { Interpretation = !discoveryComplete ? "unknown_incomplete_inventory" : architectureConflict ? "ambiguous_architecture_evidence" : mono && il2cpp ? "ambiguous_mono_and_il2cpp_content" : mono ? "mono_content_candidate" : il2cpp ? "il2cpp_content_candidate" : "unknown", ArchitectureConflict=architectureConflict, MonoExportEvidence = mono, Il2CppExportAndHeaderEvidence = il2cpp, CallableImplementations = "unobserved" },
            Pipeline = new { ActivePipeline = "unknown", RetainedArtifacts = pipeline, AbsenceProvesBuiltIn = false },
            Loader = new { Interpretation = conflict ? "potential_loader_conflict" : product.State != "absent" || loaders.Length != 0 ? "present_unverified" : "no_known_artifacts_observed", Compatibility = "unknown", IntendedProduct = IntendedProduct(Adapter), Product = product, Files = loaders },
            ActiveGraphicsApi = "unknown", VrRuntimeState = "unobserved", Artifacts = artifacts, Issues = issues.Distinct().Order(StringComparer.Ordinal).ToArray(),
            StartupRoute=selected?.Pe?.Managed?.IlOnly==true?"managed_launcher_requires_separate_validation":selected?.Pe?.Machine!="x64"?"not_current_x64_startup_route":"unvalidated_x64_file_candidate",
            NextSteps = new[] { "Use file evidence to select a separately validated adapter; no supported-player verdict is made.", "Resolve inaccessible/refused/conflicting observations before relying on a complete inventory.", "Validate exact engine/backend/pipeline, graphics, loader ownership and recurring callbacks in a separately authorized runtime probe." },
            Limits = new[] { "Artifact and export/metadata presence does not prove active use, safe loader reuse, retained callable code or compatibility.", "Missing inspected files do not prove an implementation was stripped. Native product versions are build evidence, not an inferred Unity release tag.", "Hash and parsing share one opened handle; length/time checks detect some changes, not hostile filesystem races. The elapsed budget is checked between I/O calls and cannot interrupt a blocked OS read." }
        };
        return (report, mainOk && discoveryComplete ? 0 : 2);
    }
    [GeneratedRegex(@"^([0-9]+\.[0-9]+\.[0-9]+)([abfp][0-9]+)?(?:\.[0-9]+)?(?:\+[^\r\n]*)?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
    static EvidenceVersion VersionEvidence(string artifact,string source,string text)
    {
        var match=VersionPattern().Match(text);
        bool usable = match.Success && match.Groups[1].Value != "0.0.0";
        return new(artifact,source,text,usable?match.Groups[1].Value:null,usable&&match.Groups[2].Success?match.Groups[2].Value:null);
    }
}

internal static class PlayerInspectionCli
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
    public static int Run(string[] args)
    {
        object report;int exit;string format="yaml";
        try {var options = new Options(args);options.Allow("game-exe","format");format=options.Has("format")?options.Required("format"):"yaml";if(format is not ("yaml" or "json"))throw new InspectionRefusal("unsupported_output_format");(report, exit) = new PlayerInspection(options.Required("game-exe")).Run();}
        catch (Exception error) when (error is ArgumentException or InspectionRefusal or IOException or UnauthorizedAccessException)
        {report = new { SchemaVersion = 1, Command = "inspect", State = "refused", ReasonCode = error is InspectionRefusal r ? r.Code : "invalid_inspection_arguments_or_path", RuntimeSupportEstablished = false, TestedCompatibilityEstablished = false, WritesPerformed = false };exit = 2;}
        string Encode(object value)
        {
            string json=JsonSerializer.Serialize(value,Json);if(format=="json")return json;
            using var document=JsonDocument.Parse(json);var output=new StringBuilder();Yaml(document.RootElement,output,0);return output.ToString().TrimEnd('\n');
        }
        string text = Encode(report);
        if (Encoding.UTF8.GetByteCount(text) > InspectionBudget.MaximumOutput)
        {text = Encode(new { SchemaVersion = 1, Command = "inspect", State = "refused", ReasonCode = "output_budget_exceeded", RuntimeSupportEstablished = false, TestedCompatibilityEstablished = false, WritesPerformed = false });exit = 2;}
        Console.WriteLine(text);return exit;
    }
    static void Yaml(JsonElement element,StringBuilder output,int indent)
    {
        static bool Scalar(JsonElement value)=>value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==0 || value.ValueKind==JsonValueKind.Object&&!value.EnumerateObject().MoveNext();
        if(element.ValueKind==JsonValueKind.Object)
            foreach(var property in element.EnumerateObject())
            {
                output.Append(' ',indent).Append(property.Name).Append(':');
                if(Scalar(property.Value))output.Append(' ').Append(property.Value.GetRawText()).Append('\n');
                else {output.Append('\n');Yaml(property.Value,output,indent+2);}
            }
        else if(element.ValueKind==JsonValueKind.Array)
            foreach(var item in element.EnumerateArray())
            {
                output.Append(' ',indent).Append('-');
                if(Scalar(item))output.Append(' ').Append(item.GetRawText()).Append('\n');
                else {output.Append('\n');Yaml(item,output,indent+2);}
            }
    }
}
