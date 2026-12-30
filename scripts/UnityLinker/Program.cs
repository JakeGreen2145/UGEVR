using System.Text.Json;
using System.Xml.Linq;
using Mono.Cecil;

if (args is not (["check", _, _, _] or ["generate", _, _, _, _]))
{
    Console.Error.WriteLine("Usage: UnityLinker check <Managed> <injector.dll> <BepInEx/core>\n" +
                            "       UnityLinker generate <Managed> <injector.dll> <BepInEx/core> <new-link.xml>");
    return 1;
}

try
{
    using var resolver = new PlayerAssemblies(args[1]);
    var roots = new HashSet<(string Assembly, string Type)>();
    var missing = new SortedSet<string>(StringComparer.Ordinal);
    var references = new Dictionary<string, int>();
    var required = new HashSet<string>(StringComparer.Ordinal)
    {
        "System.Void UnityEngine.Camera::Render()",
        "System.Void UnityEngine.Camera::CopyFrom(UnityEngine.Camera)",
        "System.Void UnityEngine.Camera::set_projectionMatrix(UnityEngine.Matrix4x4)",
        "System.Void UnityEngine.Camera::set_targetTexture(UnityEngine.RenderTexture)",
        "System.IntPtr UnityEngine.Texture::GetNativeTexturePtr()",
        "System.Void UnityEngine.GL::IssuePluginEvent(System.IntPtr,System.Int32)"
    };

    void Read(string path, string name)
    {
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
        if (module.Assembly.Name.Name != name)
            throw new InvalidDataException($"Expected {name} in {path}");
        int count = 0;
        foreach (var reference in module.GetTypeReferences().Cast<MemberReference>().Concat(module.GetMemberReferences()))
        {
            var type = (reference as TypeReference ?? reference.DeclaringType).GetElementType();
            if (type.Scope is not AssemblyNameReference scope ||
                !(scope.Name == "UnityEngine" || scope.Name.StartsWith("UnityEngine.", StringComparison.Ordinal)))
                continue;
            ++count;
            if (name == "UnityVRInjector" && scope.Name == "UnityEngine.CoreModule" &&
                reference is MethodReference methodRef && methodRef.HasThis == (type.FullName != "UnityEngine.GL"))
                required.Remove(reference.FullName);
            // Resolve the defining module through UnityEngine.dll forwarders.
            // A reference to an inherited member can also introduce a base type.
            TypeDefinition? definition;
            try
            {
                definition = reference switch
                {
                    TypeReference t => t.Resolve(),
                    MethodReference m when m.Resolve() is { IsPublic: true } method &&
                                           method.HasThis == m.HasThis => method.DeclaringType,
                    FieldReference f when f.Resolve() is { IsPublic: true } field => field.DeclaringType,
                    _ => null
                };
            }
            catch (AssemblyResolutionException) { definition = null; }
            if (definition == null || !(definition.IsPublic || definition.IsNestedPublic))
                missing.Add($"{name} -> [{scope.Name}] {reference.FullName}");
            else
                roots.Add((definition.Module.Assembly.Name.Name, definition.FullName));
        }
        if (name == "BepInEx" && count == 0)
            throw new InvalidDataException("Expected a BepInEx loader referencing Unity.");
        references.Add(name, count);
    }

    Read(args[2], "UnityVRInjector");
    if (required.Count != 0)
        throw new InvalidDataException("Incomplete modular stereo payload. Missing " + string.Join(", ", required));
    foreach (var loader in new[] { "BepInEx", "BepInEx.Preloader", "0Harmony" })
        Read(Path.Combine(args[3], loader + ".dll"), loader);

    if (args[0] == "generate" && missing.Count == 0)
    {
        // Keep complete referenced types. Unity's accessor wrappers, injected
        // overloads and reflected members may have no MemberRef in the payload.
        var groups = roots.GroupBy(root => root.Assembly).OrderBy(g => g.Key, StringComparer.Ordinal);
        var xml = new XElement("linker", groups.Select(group =>
            new XElement("assembly", new XAttribute("fullname", group.Key),
                group.OrderBy(root => root.Type, StringComparer.Ordinal).Select(root =>
                    new XElement("type", new XAttribute("fullname", root.Type), new XAttribute("preserve", "all"))))));
        using var output = new FileStream(args[4], FileMode.CreateNew, FileAccess.Write);
        xml.Save(output);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { references, resolvedTypes = roots.Count, missing }));
    return missing.Count == 0 ? 0 : 2;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

// Never fall back to the current directory, the GAC or editor assemblies.
sealed class PlayerAssemblies(string directory) : IAssemblyResolver
{
    readonly Dictionary<string, AssemblyDefinition> assemblies = new(StringComparer.Ordinal);

    public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());

    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (assemblies.TryGetValue(name.Name, out var cached)) return cached;
        if (name.Name != Path.GetFileName(name.Name) || name.Name.Contains(':'))
            throw new AssemblyResolutionException(name);
        var path = Path.Combine(directory, name.Name + ".dll");
        if (!File.Exists(path)) throw new AssemblyResolutionException(name);
        parameters.AssemblyResolver = this;
        var assembly = AssemblyDefinition.ReadAssembly(path, parameters);
        if (assembly.Name.Name != name.Name)
        {
            assembly.Dispose();
            throw new AssemblyResolutionException(name);
        }
        assemblies.Add(name.Name, assembly);
        return assembly;
    }

    public void Dispose()
    {
        foreach (var assembly in assemblies.Values) assembly.Dispose();
    }
}
