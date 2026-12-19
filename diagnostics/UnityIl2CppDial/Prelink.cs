using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

// Inspect the reference build as data. No Unity assembly is loaded.
static class Prelink
{
    const string Dial = "UGEVR.Examples.ProbeDial";
    static readonly string[] Required = {
        Dial, "UGEVR.Examples.ComponentProbe", "UGEVR.Examples.DialLookup",
        "UGEVR.Examples.DialScenario", "Ugevr.AuthoringBrowser",
        "Ugevr.AuthoringHandle", "Ugevr.AuthoringSelector"
    };

    static bool Retained(XElement root, string assembly)
    {
        if (root.Name != "linker") return false;
        var matches = root.Elements("assembly").Where(a => (string)a.Attribute("fullname") == assembly).ToArray();
        if (matches.Length != 1) return false;
        var names = matches[0].Elements("type").Where(t => (string)t.Attribute("preserve") == "all")
            .Select(t => (string)t.Attribute("fullname")).ToArray();
        return Required.All(name => names.Count(n => n == name) == 1);
    }

    static void CheckMethod(MetadataReader metadata, MethodDefinitionHandle handle, string name,
                            SignatureTypeCode result, params SignatureTypeCode[] arguments)
    {
        var method = metadata.GetMethodDefinition(handle);
        var signature = metadata.GetBlobReader(method.Signature);
        var header = signature.ReadSignatureHeader();
        if (metadata.GetString(method.Name) != name || method.RelativeVirtualAddress == 0 ||
            (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
            !header.IsInstance || header.IsGeneric || signature.ReadCompressedInteger() != arguments.Length ||
            signature.ReadSignatureTypeCode() != result ||
            arguments.Any(arg => signature.ReadSignatureTypeCode() != arg) || signature.RemainingBytes != 0)
            throw new InvalidDataException("Unexpected dial method " + name);
    }

    internal static void Check(string assemblyPath, string linkPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var link = XElement.Load(linkPath);
        if (assembly != "Assembly-CSharp" || !Retained(link, assembly))
            throw new InvalidDataException("Missing fixture linker declaration");
        var types = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Where(t => !t.IsNested).ToDictionary(t => metadata.GetString(t.Namespace) + "." + metadata.GetString(t.Name));
        if (!Required.All(types.ContainsKey)) throw new InvalidDataException("Missing reference type");
        var dial = types[Dial];
        var level = dial.GetProperties().Select(metadata.GetPropertyDefinition)
            .Single(p => metadata.GetString(p.Name) == "Level").GetAccessors();
        var capture = dial.GetMethods().Single(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "Capture");
        CheckMethod(metadata, level.Getter, "get_Level", SignatureTypeCode.Int32);
        CheckMethod(metadata, level.Setter, "set_Level", SignatureTypeCode.Void, SignatureTypeCode.Int32);
        CheckMethod(metadata, capture, "Capture", SignatureTypeCode.Void);

        // Fault the in-memory copy only. The staged project remains unchanged.
        link.Descendants("type").Single(t => (string)t.Attribute("fullname") == Dial).Remove();
        if (Retained(link, assembly)) throw new Exception("Accepted missing dial retention");
        Console.WriteLine("PRELINK reference types, dial signatures and linker declarations passed");
    }
}
