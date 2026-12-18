using System.Reflection;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text.Json;

namespace UGEVR.Controller;

internal sealed record WrapperFacts(string[] Observed, string[] Missing, string[] Sources);
internal sealed record EngineAdapterFacts(string Route, string NextStep, string? InputsSha256,
    WrapperFacts MonoWrappers, WrapperFacts InteropWrappers, string[] NativeExportMarkers,
    string AotImplementations = "unobserved", string NativeCallability = "unobserved")
{
    private static readonly string[] Required = ["camera_render", "camera_main", "object_equality"];

    // Inspect exact public signatures only. Do not resolve dependencies or load code.
    internal static string[] Methods(MetadataReader reader, InspectionBudget budget)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (reader.TypeDefinitions.Count > 65536) throw new InspectionRefusal("engine_type_count_bound");
        int methods = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            budget.Check();
            var type = reader.GetTypeDefinition(handle);
            if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public ||
                !reader.StringComparer.Equals(type.Namespace, "UnityEngine")) continue;
            bool camera = reader.StringComparer.Equals(type.Name, "Camera");
            if (!camera && !reader.StringComparer.Equals(type.Name, "Object")) continue;
            if (type.GetGenericParameters().Count != 0) continue;
            foreach (var methodHandle in type.GetMethods())
            {
                if (++methods > 4096) throw new InspectionRefusal("engine_method_count_bound");
                var method = reader.GetMethodDefinition(methodHandle);
                if ((method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Abstract)) != MethodAttributes.Public)
                    continue;
                bool isStatic = (method.Attributes & MethodAttributes.Static) != 0;
                var signature = reader.GetBlobReader(method.Signature);
                // Default calling convention, no generic or explicit-this parameters.
                if (signature.Length < 3 || signature.ReadByte() != (isStatic ? 0 : 0x20)) continue;
                int arguments = signature.ReadCompressedInteger();
                if (camera && !isStatic && arguments == 0 && reader.StringComparer.Equals(method.Name, "Render") &&
                    signature.ReadByte() == (byte)SignatureTypeCode.Void && signature.RemainingBytes == 0)
                    found.Add("camera_render");
                if (camera && isStatic && arguments == 0 && reader.StringComparer.Equals(method.Name, "get_main") &&
                    LocalClass(ref signature, handle) && signature.RemainingBytes == 0)
                    found.Add("camera_main");
                if (!camera && isStatic && arguments == 2 && reader.StringComparer.Equals(method.Name, "op_Equality") &&
                    signature.ReadByte() == (byte)SignatureTypeCode.Boolean &&
                    LocalClass(ref signature, handle) && LocalClass(ref signature, handle) && signature.RemainingBytes == 0)
                    found.Add("object_equality");
            }
        }
        return found.Order(StringComparer.Ordinal).ToArray();
    }

    // ECMA-335 ELEMENT_TYPE_CLASS followed by a TypeDefOrRef coded index.
    static bool LocalClass(ref BlobReader signature, TypeDefinitionHandle handle) =>
        signature.ReadByte() == 0x12 && signature.ReadTypeHandle() == (EntityHandle)handle;

    internal static EngineAdapterFacts Describe(List<ArtifactFacts> artifacts, PeFileFacts? image,
        bool complete, bool mono, bool il2cpp, bool architectureConflict, bool versionConflict, bool loaderConflict)
    {
        WrapperFacts Surface(string role)
        {
            var sources = artifacts.Where(a => a.Role == role && a.Pe?.Managed?.AssemblyName == "UnityEngine.CoreModule").ToArray();
            // Never combine partial definitions from duplicate assemblies.
            string[] observed = sources.Length == 1 ? sources[0].Pe!.Managed!.EngineMethods : [];
            return new(observed, Required.Except(observed).ToArray(), sources.Select(a => a.Path).ToArray());
        }
        var managed = Surface("managed_inventory");
        var generated = Surface("interop_wrapper_candidate");
        var markers = artifacts.Where(a => a.Role is "mono_runtime_candidate" or "il2cpp_native_candidate")
            .SelectMany(a => a.Pe?.RetainedExportNames ?? []).Distinct().Order(StringComparer.Ordinal).ToArray();
        var (route, action) = (image, mono, il2cpp) switch
        {
            (null, _, _) => ("unknown", "Select a readable Unity player executable."),
            ({ Managed: not null }, _, _) => ("managed_launcher", "Select the native Unity player executable."),
            ({ Machine: not "x64" } or { ImageKind: not "executable_image" }, _, _) =>
                ("architecture_unsupported", "Select an x64 Windows player executable."),
            _ when architectureConflict => ("architecture_conflict", "Verify the player and runtime architectures."),
            (_, true, true) => ("backend_conflict", "Resolve mixed Mono and IL2CPP evidence before deployment."),
            (_, _, true) => ("il2cpp_host_unavailable", "This distribution has no IL2CPP host. Select a Mono build."),
            _ when !complete => ("incomplete_inventory", "Resolve refused, malformed or inaccessible files and inspect again."),
            _ when loaderConflict => ("loader_conflict", "Review the conflicting loaders before deployment."),
            _ when versionConflict => ("version_conflict", "Verify the player and managed assembly versions."),
            (_, false, _) => ("unknown", "Verify the scripting backend and select a Mono player."),
            _ when managed.Sources.Length > 1 => ("ambiguous_core", "Resolve duplicate UnityEngine.CoreModule identities."),
            _ when managed.Missing.Length > 0 => ("mono_wrapper_gap", "Check the player CoreModule for missing signatures: " + string.Join(", ", managed.Missing)),
            _ => ("mono_candidate", "Validate startup, recurring callbacks and stereo output on this exact build.")
        };
        // Relative paths and content only. Local configuration is not a binary dependency.
        var inputs = artifacts.Where(a => a.State == "observed" && !a.Path.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)
            && !a.Path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Path, StringComparer.Ordinal).Select(a => new { a.Path, a.Role, a.Sha256 });
        string? fingerprint = complete && image != null
            ? Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Inputs = inputs })))
            : null;
        return new(route, action, fingerprint, managed, generated, markers);
    }
}
