using System.Reflection;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ugevr.Il2Cpp;

namespace UGEVR.Controller;

internal sealed record WrapperFacts(string[] Observed, string[] Missing, string[] Sources);
internal sealed record HostedCapability(string WrapperStatus, string Reason, string NextStep,
    InteropMethod[] RequiredMethods)
{
    public string NativeCallability => "unobserved";

    internal static HostedCapability Describe(InteropMethod[] rows)
    {
        bool allUnknown = true, hasGap = false, hasNonRuntimeInvoke = false;
        for (int i = 0; i < rows.Length; ++i)
        {
            string body = rows[i].Body;
            if (body != "unknown") allUnknown = false;
            if (body is "not_observed" or "throwing_stub" or "no_il_body" or "ambiguous") hasGap = true;
            if (body != "runtime_invoke_marker") hasNonRuntimeInvoke = true;
        }
        if (allUnknown)
            return new("unavailable", "core_wrapper_unavailable",
                "Check the interop_wrapper_candidate artifact and supply the readable CoreModule interop for this build.", rows);
        if (hasGap)
            return new("unavailable", "required_wrapper_gap",
                "Inspect the missing, ambiguous or stub signatures below. Check stripping and rebuild the controlled player with the required APIs retained before regenerating interop.", rows);
        if (hasNonRuntimeInvoke)
            return new("unverified", "invocation_not_established",
                "Inspect the generated implementations. A delegate, fallback or unrecognized body cannot confirm the required invocation.", rows);
        return new("supported", "wrapper_markers_observed",
            "Check matching AOT implementations and native callability separately. Wrapper evidence alone cannot enable launch.", rows);
    }
}

internal sealed record HostedCapabilities(HostedCapability RenderTargets, HostedCapability ObjectLifetime,
    HostedCapability RenderScheduler, HostedCapability SceneCallbacks)
{
    internal static HostedCapabilities Describe(InteropSurface surface)
    {
        var methods = surface.Methods;
        var scheduler = new List<InteropMethod>();
        var scene = new List<InteropMethod>();
        for (int i = 0; i < methods.Length; ++i)
        {
            var m = methods[i];
            if (m.Signature.Contains("UnityEngine.Rendering.CommandBuffer", StringComparison.Ordinal))
                scheduler.Add(m);
            if (m.Signature.Contains("UnityEngine.SceneManagement.SceneManager::", StringComparison.Ordinal))
                scene.Add(m);
        }
        return new(
            HostedCapability.Describe(surface.RenderTargets),
            HostedCapability.Describe(surface.Objects),
            HostedCapability.Describe(scheduler.ToArray()),
            HostedCapability.Describe(scene.ToArray()));
    }
}

internal sealed record Il2CppNativeRuntimeReadiness(
    string State,
    bool DirectIcallExportObserved,
    string[] RequiredNativeExportsObserved,
    string[] MissingNativeExports,
    string[] ShippedXrPlugins,
    string[] NativeRuntimeDllsObserved,
    bool StereoRuntimeDllObserved,
    bool LiveRetailConfirmationRequired,
    string NextStep)
{
    internal static Il2CppNativeRuntimeReadiness Describe(
        bool exportPairObserved,
        int? metadataHeaderVersion,
        string[] exports,
        List<ArtifactFacts> files)
    {
        var required = Il2CppModules.DirectIcallExports;
        var observedExports = new List<string>(required.Length);
        var missingExports = new List<string>(required.Length);
        foreach (string name in required)
            (Array.IndexOf(exports, name) >= 0 ? observedExports : missingExports).Add(name);

        var machine = files.Find(a => a.Role == "selected_executable")?.Pe?.Machine;
        var shippedXr = new List<string>();
        var nativeRuntimeDlls = new List<string>();
        bool stereoDllObserved = false;
        foreach (var a in files)
        {
            if (a.Role == "shipped_xr_plugin_candidate" && a.NativeDll is { } plugin && plugin.Machine == machine)
                shippedXr.Add(a.Path);
            if (a.Role != "il2cpp_native_runtime_candidate" || a.NativeDll is not { } dll || dll.Machine != machine) continue;
            nativeRuntimeDlls.Add(a.Path);
            if (a.Path.EndsWith("/" + PlayerInspection.Il2CppStereoRuntimeDllName, StringComparison.OrdinalIgnoreCase))
                stereoDllObserved = true;
        }
        shippedXr.Sort(StringComparer.Ordinal);
        nativeRuntimeDlls.Sort(StringComparer.Ordinal);

        string state, nextStep;
        if (!exportPairObserved)
        {
            state = "missing_exports";
            nextStep = $"Verify {machine} GameAssembly.dll with retained il2cpp_domain_get and il2cpp_runtime_invoke exports.";
        }
        else if (!metadataHeaderVersion.HasValue)
        {
            state = "missing_metadata";
            nextStep = "Verify matching <game>_Data/il2cpp_data/Metadata/global-metadata.dat for this build.";
        }
        else if (missingExports.Count > 0)
        {
            state = "missing_direct_icall_exports";
            nextStep = "Direct-icall IL2CPP runtime requires GameAssembly.dll exports: " +
                string.Join(", ", missingExports) + ".";
        }
        else if (!stereoDllObserved)
        {
            state = "missing_native_runtime";
            nextStep = $"Deploy {machine} " + PlayerInspection.Il2CppStereoRuntimeDllName +
                " with the native IL2CPP player payload.";
        }
        else
        {
            state = "ready";
            nextStep = $"Direct-icall exports, metadata and {machine} stereo runtime observed. Verify the native payload and test stereo output on this build.";
        }

        if (shippedXr.Count > 0)
            nextStep += " XR plugins are present on disk. The native player checks for active Unity XR at runtime.";

        return new(
            state,
            observedExports.Contains(Il2CppModules.ResolveIcall),
            observedExports.ToArray(),
            missingExports.ToArray(),
            shippedXr.ToArray(),
            nativeRuntimeDlls.ToArray(),
            stereoDllObserved,
            LiveRetailConfirmationRequired: false,
            nextStep);
    }
}

internal sealed record Il2CppPreflight(bool ExportPairObserved, string MetadataState, int? MetadataHeaderVersion, bool PartialInterop,
    string[] UnhollowerFiles,
    string[] MissingLoaderFiles, string[] UnverifiedLoaderFiles, InteropMethod[] InteropMethods,
    HostedCapabilities HostedCapabilities, Il2CppNativeRuntimeReadiness NativeRuntimeReadiness)
{
    public string DiagnosticPlayer => "Unity 2019.4.31f1 Windows x64 HostedCamera.exe";
    public string DiagnosticLoader => "BepInEx Unity.IL2CPP win-x64 6.0.0-be.794+54792c7";
    public bool LaunchSupported { get; internal init; }
    internal bool Candidate => ExportPairObserved && MetadataHeaderVersion.HasValue;
    internal bool SupportsDirectPlayer => Candidate && NativeRuntimeReadiness.State is "ready" or "missing_native_runtime";
    internal static IReadOnlyDictionary<string, string> PinnedLoaderFiles => ProbeFiles;
    internal const string Host = "BepInEx/core/BepInEx.Unity.IL2CPP.dll";
    internal const string LegacyHost = "BepInEx/core/BepInEx.IL2CPP.dll";
    internal static readonly string[] UnhollowerPaths =
    [
        LegacyHost, "BepInEx/core/UnhollowerBaseLib.dll", "BepInEx/core/UnhollowerRuntimeLib.dll",
        "BepInEx/unhollowed/UnityEngine.CoreModule.dll", "BepInEx/unhollowed/Il2Cppmscorlib.dll"
    ];
    static readonly Dictionary<string, string> ProbeFiles = new()
    {
        [Host] = "e46b8d51d34f09317897ad0797302055e193c5fdad7dd2cac8710c41c28a76b7",
        ["BepInEx/core/BepInEx.Core.dll"] = "8c3ff9591881426eb4a271cdd1969eec5b7e3f29f164ee070fbddaed18a465af",
        ["BepInEx/core/Il2CppInterop.Runtime.dll"] = "7603cb8859c78492266cc10a80b6c47d580f6fb61131f50b2d0b3a3caa771491",
        ["BepInEx/core/Il2CppInterop.Common.dll"] = "b5893cc9bf896821960d78163900e20184661e13805a6c8aba2d621b7a96f32c",
        ["BepInEx/core/Il2CppInterop.Generator.dll"] = "0d8f62b6a66b4060123be37940422799a51b4066140eba1bfebacfab47d8148c",
        ["BepInEx/core/0Harmony.dll"] = "6c898933b52149e8bcf6722305c7e4d94add47c9e53b364096f91721624c0877",
        ["winhttp.dll"] = "0f39399eba05dea9419781187ae2a6b0555afcdf1859f1319b6213be7729013b",
        ["dotnet/coreclr.dll"] = "04377968c540f704aae92ecb0ec9bbfd5fddfe226dfca30aa3eeb52006a44fd8"
    };

    internal static Il2CppPreflight? Describe(List<ArtifactFacts> files)
    {
        ArtifactFacts? native = null, metadata = null, interop = null;
        int interopCount = 0;
        bool host = false, partialCandidate = false;
        List<string> unhollower = [];
        var byPath = new Dictionary<string, ArtifactFacts>(ProbeFiles.Count, StringComparer.Ordinal);
        foreach (var a in files)
        {
            if (ProbeFiles.ContainsKey(a.Path) && !byPath.TryAdd(a.Path, a))
                throw new InvalidOperationException("Sequence contains more than one matching element");
            if (a.Role == "il2cpp_native_candidate")
            {
                if (native != null) throw new InvalidOperationException("Sequence contains more than one matching element");
                native = a;
            }
            else if (a.Role == "il2cpp_metadata_candidate")
            {
                if (metadata != null) throw new InvalidOperationException("Sequence contains more than one matching element");
                metadata = a;
            }
            else if (a.Role == "interop_wrapper_candidate")
            {
                ++interopCount;
                interop = a;
            }
            if (a.State != "absent")
            {
                if (a.Path == Host) host = true;
                if (a.Role == "unhollower_candidate") unhollower.Add(a.Path);
                if (a.Role == "interop_wrapper_candidate" || a.Path == "BepInEx/interop/Il2Cppmscorlib.dll" ||
                    a.Path.StartsWith("BepInEx/core/Il2CppInterop.", StringComparison.Ordinal))
                    partialCandidate = true;
            }
        }
        bool legacyHost = unhollower.Contains(LegacyHost);
        bool partial = (!host && partialCandidate) || (!legacyHost && unhollower.Count != 0);
        if (native is null or { State: "absent" } && metadata is null or { State: "absent" } &&
            !host && !legacyHost && !partial) return null;
        if (interopCount > 1) throw new InvalidOperationException("Sequence contains more than one matching element");

        var exports = native?.NativeDll?.RetainedExportNames ?? [];
        List<string> missing = [], unverified = [];
        foreach (var (path, hash) in ProbeFiles)
        {
            byPath.TryGetValue(path, out var file);
            if (file?.State == "absent") missing.Add(path);
            else if (file?.State != "observed" || file.Sha256 != hash) unverified.Add(path);
        }
        var surface = interop?.Pe?.Managed?.Interop ?? InteropInspection.Unavailable();
        bool exportPairObserved = Array.IndexOf(exports, Il2CppModules.DomainGet) >= 0 &&
            Array.IndexOf(exports, Il2CppModules.RuntimeInvoke) >= 0;
        var nativeReadiness = Il2CppNativeRuntimeReadiness.Describe(
            exportPairObserved, metadata?.Il2CppMetadataVersion, exports, files);
        return new(exportPairObserved,
            metadata?.State ?? "not_inspected", metadata?.Il2CppMetadataVersion, partial, unhollower.ToArray(),
            missing.ToArray(), unverified.ToArray(), surface.Methods, HostedCapabilities.Describe(surface),
            nativeReadiness);
    }
}

internal sealed record EngineAdapterFacts(string Route, string NextStep, string? InputsSha256,
    WrapperFacts MonoWrappers, WrapperFacts InteropWrappers, string[] NativeExportMarkers, WrapperFacts OpenxrScheduler,
    Il2CppPreflight? Il2Cpp,
    string AotImplementations = "unobserved", string NativeCallability = "unobserved")
{
    // Describe only fingerprints a complete inventory with a readable executable.
    internal required AdapterLaunch Launch { get; init; }
    internal string? MonoVersionFamily { get; private init; }
    public string? PlayerArchitecture => Launch.PlayerArchitecture;
    public bool LaunchSupported => Launch.Pin != null;

    private static readonly string[] CommonWrappers = ["camera_render", "camera_main", "object_equality"];
    private static readonly string[] MonoRequired = [.. CommonWrappers, "camera_set_target_texture", "camera_set_projection_matrix"];

    // Secondary evidence for diagnosing a wrapper gap. These calls vary by stereo path.
    private static readonly string[] StereoCamera = ["camera_render", "camera_copy_from", "camera_set_target_texture", "camera_set_projection_matrix"];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WrapperFacts? MonoStereoCamera { get; private init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WrapperFacts? MonoOpenvrBridge { get; private init; }

    private const string LegacyGlEvent = "gl_issue_plugin_event_legacy";
    private static readonly string[] LegacyBridgeMethods = ["gl_issue_plugin_event", "texture_get_native_texture_ptr"];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WrapperFacts? LegacyRenderBridge { get; private init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExperimentalMonoProfile { get; private init; }

    private static readonly string[] Scheduler = ["issue_plugin_event_and_data", "execute_command_buffer"];

    // Inspect exact public signatures only. Do not resolve dependencies or load code.
    internal static string[] Methods(MetadataReader reader, InspectionBudget budget)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (reader.TypeDefinitions.Count > 65536) throw new InspectionRefusal("engine_type_count_bound");
        int methods = 0;
        bool monolithic = reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "UnityEngine");
        TypeDefinitionHandle buffer = default;
        var executeArguments = new HashSet<EntityHandle>();
        int bufferTypes = 0, graphicsTypes = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            budget.Check();
            var type = reader.GetTypeDefinition(handle);
            if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                continue;
            int kind;
            if (reader.StringComparer.Equals(type.Name, "Camera"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine") ? 1 : 0;
            else if (reader.StringComparer.Equals(type.Name, "Object"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine") ? 2 : 0;
            else if (reader.StringComparer.Equals(type.Name, "Graphics"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine") ? 3 : 0;
            else if (reader.StringComparer.Equals(type.Name, "CommandBuffer"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine.Rendering") ? 4 : 0;
            else if (reader.StringComparer.Equals(type.Name, "GL"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine") ? 5 : 0;
            else if (reader.StringComparer.Equals(type.Name, "Texture"))
                kind = reader.StringComparer.Equals(type.Namespace, "UnityEngine") ? 6 : 0;
            else
                continue;
            if (kind == 0 || type.GetGenericParameters().Count != 0) continue;
            if (kind == 4) { buffer = handle; bufferTypes++; }
            else if (kind == 3) graphicsTypes++;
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
                switch (kind)
                {
                    case 1:
                        if (!isStatic && arguments == 0 && reader.StringComparer.Equals(method.Name, "Render") &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Void && signature.RemainingBytes == 0)
                            found.Add("camera_render");
                        else if (isStatic && arguments == 0 && reader.StringComparer.Equals(method.Name, "get_main") &&
                            LocalClass(ref signature, handle) && signature.RemainingBytes == 0)
                            found.Add("camera_main");
                        else if (!isStatic && arguments == 1 && signature.ReadByte() == (byte)SignatureTypeCode.Void)
                        {
                            if (reader.StringComparer.Equals(method.Name, "CopyFrom") &&
                                LocalClass(ref signature, handle) && signature.RemainingBytes == 0)
                                found.Add("camera_copy_from");
                            else if (reader.StringComparer.Equals(method.Name, "set_targetTexture") &&
                                LocalEngineArgument(reader, ref signature, SignatureTypeKind.Class, "RenderTexture"))
                                found.Add("camera_set_target_texture");
                            else if (reader.StringComparer.Equals(method.Name, "set_projectionMatrix") &&
                                LocalEngineArgument(reader, ref signature, SignatureTypeKind.ValueType, "Matrix4x4"))
                                found.Add("camera_set_projection_matrix");
                        }
                        break;
                    case 2:
                        if (isStatic && arguments == 2 && reader.StringComparer.Equals(method.Name, "op_Equality") &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Boolean &&
                            LocalClass(ref signature, handle) && LocalClass(ref signature, handle) && signature.RemainingBytes == 0)
                            found.Add("object_equality");
                        break;
                    case 3:
                        if (isStatic && arguments == 1 && reader.StringComparer.Equals(method.Name, "ExecuteCommandBuffer") &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Void && signature.ReadByte() == 0x12)
                        {
                            var argument = signature.ReadTypeHandle();
                            if (signature.RemainingBytes == 0) executeArguments.Add(argument);
                        }
                        break;
                    case 4:
                        if (!isStatic && arguments == 3 &&
                            reader.StringComparer.Equals(method.Name, "IssuePluginEventAndData") &&
                            signature.RemainingBytes == 4 && signature.ReadByte() == (byte)SignatureTypeCode.Void &&
                            signature.ReadByte() == (byte)SignatureTypeCode.IntPtr &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Int32 &&
                            signature.ReadByte() == (byte)SignatureTypeCode.IntPtr)
                            found.Add("issue_plugin_event_and_data");
                        break;
                    case 5:
                        if (!isStatic || !reader.StringComparer.Equals(method.Name, "IssuePluginEvent")) break;
                        if (arguments == 2 &&
                            signature.RemainingBytes == 3 && signature.ReadByte() == (byte)SignatureTypeCode.Void &&
                            signature.ReadByte() == (byte)SignatureTypeCode.IntPtr &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Int32)
                            found.Add("gl_issue_plugin_event");
                        else if (monolithic && arguments == 1 && signature.RemainingBytes == 2 &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Void &&
                            signature.ReadByte() == (byte)SignatureTypeCode.Int32)
                            found.Add(LegacyGlEvent);
                        break;
                    case 6:
                        if (!isStatic && arguments == 0 && reader.StringComparer.Equals(method.Name, "GetNativeTexturePtr") &&
                            signature.RemainingBytes == 1 && signature.ReadByte() == (byte)SignatureTypeCode.IntPtr)
                            found.Add("texture_get_native_texture_ptr");
                        break;
                }
            }
        }
        // Type definitions may appear in either order. Require the local buffer identity.
        if (bufferTypes != 1) found.Remove("issue_plugin_event_and_data");
        else if (graphicsTypes == 1 && executeArguments.Contains(buffer)) found.Add("execute_command_buffer");
        if (found.Count == 0) return [];
        var ordered = new string[found.Count];
        found.CopyTo(ordered);
        Array.Sort(ordered, StringComparer.Ordinal);
        return ordered;
    }

    // ECMA-335 ELEMENT_TYPE_CLASS followed by a TypeDefOrRef coded index.
    static bool LocalClass(ref BlobReader signature, TypeDefinitionHandle handle) =>
        signature.ReadByte() == 0x12 && signature.ReadTypeHandle() == (EntityHandle)handle;

    static bool LocalEngineArgument(MetadataReader reader, ref BlobReader signature, SignatureTypeKind kind, string name)
    {
        if (signature.ReadByte() != (byte)kind) return false;
        var handle = signature.ReadTypeHandle();
        if (signature.RemainingBytes != 0 || handle.IsNil || handle.Kind != HandleKind.TypeDefinition) return false;
        var type = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
        return (type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public &&
            type.GetGenericParameters().Count == 0 && reader.StringComparer.Equals(type.Namespace, "UnityEngine") &&
            reader.StringComparer.Equals(type.Name, name);
    }

    internal static EngineAdapterFacts Describe(List<ArtifactFacts> artifacts, PeFileFacts? image,
        bool complete, bool mono, Il2CppPreflight? il2cpp, bool architectureConflict, bool versionConflict, bool loaderConflict, string loaderState,
        string? monoVersion)
    {
        WrapperFacts Surface(string role, string identity, string[] required)
        {
            List<ArtifactFacts>? matched = null;
            for (int i = 0; i < artifacts.Count; ++i)
            {
                var a = artifacts[i];
                if (a.Role == role && a.Pe?.Managed?.AssemblyName == identity)
                    (matched ??= new List<ArtifactFacts>(2)).Add(a);
            }
            if (matched == null)
                return new([], (string[])required.Clone(), []);

            var sourcePaths = new string[matched.Count];
            for (int i = 0; i < matched.Count; ++i) sourcePaths[i] = matched[i].Path;

            // Never combine partial definitions from duplicate assemblies.
            if (matched.Count != 1)
                return new([], (string[])required.Clone(), sourcePaths);

            var engineMethods = matched[0].Pe!.Managed!.EngineMethods;
            var observedList = new List<string>(required.Length);
            for (int i = 0; i < engineMethods.Length; ++i)
            {
                string method = engineMethods[i];
                if (Array.IndexOf(required, method) >= 0 && !observedList.Contains(method))
                    observedList.Add(method);
            }
            var observed = observedList.Count == 0 ? [] : observedList.ToArray();
            var missingList = new List<string>(required.Length - observed.Length);
            for (int i = 0; i < required.Length; ++i)
            {
                if (Array.IndexOf(observed, required[i]) < 0)
                    missingList.Add(required[i]);
            }
            return new(observed, missingList.Count == 0 ? [] : missingList.ToArray(), sourcePaths);
        }
        const string core = "UnityEngine.CoreModule";
        bool legacy = RuntimeSelection.MonolithicFamily(monoVersion);
        string engine = legacy ? "UnityEngine" : core;
        var managed = Surface("managed_inventory", engine, MonoRequired);
        var generated = Surface("interop_wrapper_candidate", core, CommonWrappers);
        var legacyBridge = RuntimeSelection.RequiresLegacyRenderBridge(monoVersion)
            ? Surface("managed_inventory", engine, LegacyBridgeMethods) : null;
        string legacyGlGuidance = "";
        if (legacyBridge != null && RuntimeSelection.MonoInjector(true, monoVersion) == null &&
            Surface("managed_inventory", engine, [LegacyGlEvent]).Observed.Length == 1)
        {
            legacyBridge = legacyBridge with { Observed = [.. legacyBridge.Observed, LegacyGlEvent] };
            if (legacyBridge.Missing.Contains("gl_issue_plugin_event"))
                legacyGlGuidance = " GL.IssuePluginEvent(int) is present. Validate callback ownership with an experimental native bridge before attempting launch. Ownership is unverified.";
        }
        string bridgeGap = legacyBridge is { Missing.Length: > 0 }
            ? " Missing legacy rendering signatures: " + string.Join(", ", legacyBridge.Missing) + "." : "";
        var markerSet = new SortedSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < artifacts.Count; ++i)
        {
            var a = artifacts[i];
            if (a.Role is not ("mono_runtime_candidate" or "il2cpp_native_candidate")) continue;
            var names = a.Pe?.RetainedExportNames;
            if (names == null) continue;
            for (int j = 0; j < names.Length; ++j) markerSet.Add(names[j]);
        }
        string[] markers;
        if (markerSet.Count == 0)
        {
            markers = [];
        }
        else
        {
            markers = new string[markerSet.Count];
            markerSet.CopyTo(markers);
        }
        var (route, action) = (image, mono, il2cpp) switch
        {
            (null, _, _) => ("unknown", "Select a readable Unity player executable."),
            ({ Managed: not null }, _, _) => ("managed_launcher", "Select the native Unity player executable."),
            ({ Machine: not ("x64" or "x86") } or { ImageKind: not "executable_image" }, _, _) =>
                ("architecture_unsupported", "Select an x64 or x86 Windows Unity player executable."),
            _ when architectureConflict => ("architecture_conflict", "Select a player and runtime DLLs of the same architecture from the same build."),
            (_, true, { PartialInterop: true }) => ("loader_conflict", "Partial IL2CPP interop installation detected. Select a clean Mono build with its validated BepInEx 5 loader."),
            (_, true, not null) => ("backend_conflict", "Verify which scripting backend matches this player. Inspect a clean copy of that build."),
            (_, _, { ExportPairObserved: true, MetadataHeaderVersion: null }) =>
                ("il2cpp_metadata_unavailable", $"Metadata {il2cpp.MetadataState}. Verify the matching <game>_Data/il2cpp_data/Metadata/global-metadata.dat from this build and inspect again. IL2CPP launch remains unsupported."),
            (_, _, { MetadataHeaderVersion: not null, ExportPairObserved: false }) =>
                ("il2cpp_exports_unavailable", "Verify the matching native GameAssembly.dll and its il2cpp_domain_get and il2cpp_runtime_invoke exports. Metadata alone cannot establish launch support."),
            (_, _, { Candidate: false }) => ("il2cpp_unconfirmed", "Verify GameAssembly.dll and global-metadata.dat belong to this player."),
            (_, _, { SupportsDirectPlayer: false }) => ("il2cpp_host_unavailable",
                $"IL2CPP launch refused ({il2cpp.NativeRuntimeReadiness.State}). {il2cpp.NativeRuntimeReadiness.NextStep}" +
                (il2cpp.UnhollowerFiles.Length == 0 ? "" : " Unhollower cannot supply missing native exports.")),
            _ when !complete => ("incomplete_inventory", "Resolve refused, malformed or inaccessible files and inspect again."),
            _ when loaderConflict => ("loader_conflict", "Review the conflicting loaders before deployment."),
            _ when versionConflict => ("version_conflict", "Verify the player and managed assembly versions."),
            // The payload may supply the stereo DLL after inspection. Validate it before launch.
            (_, _, not null) => (AdapterLaunch.Il2CppCandidate, il2cpp.NativeRuntimeReadiness.NextStep),
            (_, false, _) => ("unknown", "Verify the scripting backend and select a Unity player."),
            _ when managed.Sources.Length > 1 || legacy && artifacts.Any(a => a.Role == "managed_inventory" && a.Pe?.Managed?.AssemblyName == core)
                => ("ambiguous_core", $"Resolve duplicate or conflicting {engine} identities."),
            _ when legacy && RuntimeSelection.MonoInjector(true, monoVersion) == null &&
                !managed.Missing.Any(method => CommonWrappers.Contains(method)) =>
                ("mono_legacy_api_gap", $"Unity {monoVersion} predates the monolithic injector's supported API range. Unity 5.2, 5.3, 5.4, 5.5, 5.6 and 2017.1 require a matching injector." + bridgeGap + legacyGlGuidance),
            _ when managed.Missing.Length > 0 => ("mono_wrapper_gap", $"Check the player {engine} for missing signatures: " + string.Join(", ", managed.Missing)),
            _ when legacyBridge is { Missing.Length: > 0 } =>
                ("mono_legacy_api_gap", $"Check the player {engine} for the legacy rendering bridge." + bridgeGap),
            _ when legacy => (AdapterLaunch.MonoCandidate, $"Supply {RuntimeSelection.LegacyInjector} built against this monolithic UnityEngine.dll and validate stereo output." +
                (RuntimeSelection.MonoBuildProfile(monoVersion) is { } profile ? $" Build with UnityLegacyMono=true and {profile}=true." : "")),
            _ => (AdapterLaunch.MonoCandidate, "Validate startup, recurring callbacks and stereo output on this exact build.")
        };
        string? experimentalProfile = null;
        if (route == "mono_legacy_api_gap" && managed.Missing.Length == 0 &&
            legacyBridge is { Missing: ["gl_issue_plugin_event"] } &&
            legacyBridge.Observed.Contains(LegacyGlEvent) &&
            Surface("managed_inventory", engine, StereoCamera).Missing.Length == 0)
        {
            experimentalProfile = RuntimeSelection.ExperimentalMonoProfile(monoVersion);
            if (experimentalProfile != null)
                action += $" For offline reference checks only, build with UnityLegacyMono=true and {experimentalProfile}=true. Automatic deployment remains disabled.";
        }
        // Relative paths and content only. Local configuration is not a binary dependency.
        string? fingerprint = null;
        if (complete && image != null)
        {
            var observedInputs = new List<ArtifactFacts>(artifacts.Count);
            for (int i = 0; i < artifacts.Count; ++i)
            {
                var a = artifacts[i];
                if (a.State == "observed" &&
                    !a.Path.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) &&
                    !a.Path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                {
                    observedInputs.Add(a);
                }
            }
            observedInputs.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
            using var buffer = new MemoryStream(Math.Max(128, observedInputs.Count * 128));
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("Version", 1);
                writer.WriteStartArray("Inputs");
                for (int i = 0; i < observedInputs.Count; ++i)
                {
                    var a = observedInputs[i];
                    writer.WriteStartObject();
                    writer.WriteString("Path", a.Path);
                    writer.WriteString("Role", a.Role);
                    writer.WriteString("Sha256", a.Sha256);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), digest);
            fingerprint = Convert.ToHexStringLower(digest);
        }
        var launch = new AdapterLaunch(route, fingerprint, action, loaderState, image?.Machine);
        if (route is AdapterLaunch.MonoCandidate or AdapterLaunch.Il2CppCandidate && launch.Pin == null)
            launch = launch with { NextStep = launch.Refusal };
        bool cameraGap = route == "mono_wrapper_gap" && managed.Sources.Length == 1;
        return new(route, launch.NextStep!, fingerprint, managed, generated, markers, Surface("managed_inventory", engine, Scheduler),
            il2cpp == null ? null : il2cpp with { LaunchSupported = launch.IsIl2Cpp && launch.Pin != null })
            {
                Launch = launch,
                MonoVersionFamily = monoVersion,
                LegacyRenderBridge = legacyBridge,
                ExperimentalMonoProfile = experimentalProfile,
                MonoStereoCamera = cameraGap ? Surface("managed_inventory", engine, StereoCamera) : null,
                MonoOpenvrBridge = cameraGap && !legacy
                    ? Surface("managed_inventory", engine, LegacyBridgeMethods) : null
            };
    }
}
