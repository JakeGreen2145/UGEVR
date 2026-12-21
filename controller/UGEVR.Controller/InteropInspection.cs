using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace UGEVR.Controller;

// Wrapper IL is evidence about a generated assembly, never executable input.
// These signatures are also the keys in Unity's retained C++ comments.
internal sealed record InteropMethod(string Signature, string Body);
internal sealed record InteropSurface(InteropMethod[] Methods, InteropMethod[] RenderTargets, InteropMethod[] Objects);

internal static class InteropInspection
{
    const string Scene = "UnityEngine.SceneManagement.Scene";
    const string Change = "UnityEngine.Events.UnityAction`2<" + Scene + "," + Scene + ">";
    const string Unload = "UnityEngine.Events.UnityAction`1<" + Scene + ">";
    static readonly Dictionary<string, bool> Signatures = new()
    {
        ["UnityEngine.Camera UnityEngine.Camera::get_main()"] = true,
        ["System.Boolean UnityEngine.Object::op_Equality(UnityEngine.Object,UnityEngine.Object)"] = true,
        ["UnityEngine.Vector3 UnityEngine.Transform::get_position()"] = false,
        ["UnityEngine.Quaternion UnityEngine.Transform::get_rotation()"] = false,
        ["System.Void UnityEngine.Camera::Render()"] = false,
        ["System.Void UnityEngine.Camera::CopyFrom(UnityEngine.Camera)"] = false,
        ["System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)"] = true,
        ["UnityEngine.Camera/CameraCallback UnityEngine.Camera::get_onPreRender()"] = true,
        ["System.Void UnityEngine.Camera::set_onPreRender(UnityEngine.Camera/CameraCallback)"] = true,
        [NativePointer] = false,
        ["System.Void UnityEngine.Rendering.CommandBuffer::.ctor()"] = false,
        ["System.Void UnityEngine.Rendering.CommandBuffer::Dispose()"] = false,
        ["System.Void UnityEngine.Rendering.CommandBuffer::Dispose(System.Boolean)"] = false,
        ["System.Void UnityEngine.Rendering.CommandBuffer::IssuePluginEventAndData(System.IntPtr,System.Int32,System.IntPtr)"] = false,
        ["System.Void UnityEngine.Graphics::ExecuteCommandBuffer(UnityEngine.Rendering.CommandBuffer)"] = true,
        [$"System.Void {Scene}Manager::Internal_ActiveSceneChanged({Scene},{Scene})"] = true,
        [$"System.Void {Scene}Manager::Internal_SceneUnloaded({Scene})"] = true,
        [$"System.Void {Scene}Manager::add_activeSceneChanged({Change})"] = true,
        [$"System.Void {Scene}Manager::remove_activeSceneChanged({Change})"] = true,
        [$"System.Void {Scene}Manager::add_sceneUnloaded({Unload})"] = true,
        [$"System.Void {Scene}Manager::remove_sceneUnloaded({Unload})"] = true
    };

    const string NativePointer = "System.IntPtr UnityEngine.Texture::GetNativeTexturePtr()";
    // The hosted plugin and OpenXRBuiltInEyes use this exact five-argument
    // constructor. A default constructor or another format overload won't do.
    static readonly Dictionary<string, bool> Targets = new()
    {
        ["System.Int32 UnityEngine.SystemInfo::get_maxTextureSize()"] = true,
        ["System.Void UnityEngine.RenderTexture::.ctor(System.Int32,System.Int32,System.Int32,UnityEngine.RenderTextureFormat,UnityEngine.RenderTextureReadWrite)"] = false,
        ["System.Boolean UnityEngine.RenderTexture::Create()"] = false,
        ["System.Boolean UnityEngine.RenderTexture::IsCreated()"] = false,
        ["System.Boolean UnityEngine.RenderTexture::get_sRGB()"] = false,
        ["System.Int32 UnityEngine.RenderTexture::get_depth()"] = false,
        ["UnityEngine.RenderTextureFormat UnityEngine.RenderTexture::get_format()"] = false,
        ["System.Int32 UnityEngine.RenderTexture::get_width()"] = false,
        ["System.Int32 UnityEngine.RenderTexture::get_height()"] = false,
        ["UnityEngine.Rendering.TextureDimension UnityEngine.RenderTexture::get_dimension()"] = false,
        ["System.Int32 UnityEngine.RenderTexture::get_antiAliasing()"] = false,
        ["System.Void UnityEngine.RenderTexture::set_antiAliasing(System.Int32)"] = false,
        ["System.Boolean UnityEngine.RenderTexture::get_useMipMap()"] = false,
        ["System.Void UnityEngine.RenderTexture::set_useMipMap(System.Boolean)"] = false,
        [NativePointer] = false,
        ["UnityEngine.RenderTexture UnityEngine.Camera::get_targetTexture()"] = false,
        ["System.Void UnityEngine.Camera::set_targetTexture(UnityEngine.RenderTexture)"] = false,
        ["UnityEngine.RenderTexture UnityEngine.RenderTexture::get_active()"] = true,
        ["System.Void UnityEngine.RenderTexture::set_active(UnityEngine.RenderTexture)"] = true,
        ["System.Void UnityEngine.RenderTexture::Release()"] = false
    };
    static readonly Dictionary<string, bool> Objects = new()
    {
        ["System.Void UnityEngine.Object::set_hideFlags(UnityEngine.HideFlags)"] = false,
        ["System.Void UnityEngine.Object::Destroy(UnityEngine.Object)"] = true
    };

    sealed record OwnerEntry(string Namespace, string Name, string FullName, string[] MethodNames);

    static readonly Dictionary<string, string> EmptyFound = new(0);
    static readonly OwnerEntry[] OwnerEntries = BuildOwnerEntries();

    static OwnerEntry[] BuildOwnerEntries()
    {
        var byOwner = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        static void AddKeys(Dictionary<string, bool> table, Dictionary<string, HashSet<string>> dest)
        {
            foreach (var key in table.Keys)
            {
                int sep = key.IndexOf("::", StringComparison.Ordinal);
                int space = key.IndexOf(' ');
                string owner = key.Substring(space + 1, sep - space - 1);
                int paren = key.IndexOf('(', sep + 2);
                string methodName = key.Substring(sep + 2, paren - sep - 2);
                if (!dest.TryGetValue(owner, out var methods))
                {
                    methods = new HashSet<string>(StringComparer.Ordinal);
                    dest[owner] = methods;
                }
                methods.Add(methodName);
            }
        }
        AddKeys(Signatures, byOwner);
        AddKeys(Targets, byOwner);
        AddKeys(Objects, byOwner);

        var result = new OwnerEntry[byOwner.Count];
        int i = 0;
        foreach (var (fullOwner, methods) in byOwner)
        {
            int lastDot = fullOwner.LastIndexOf('.');
            string ns = fullOwner.Substring(0, lastDot);
            string name = fullOwner.Substring(lastDot + 1);
            var methodArray = new string[methods.Count];
            methods.CopyTo(methodArray);
            result[i++] = new OwnerEntry(ns, name, fullOwner, methodArray);
        }
        return result;
    }

    static InteropMethod[] BuildRows(Dictionary<string, bool> table, Dictionary<string, string> found, string fallback)
    {
        var rows = new InteropMethod[table.Count];
        int i = 0;
        foreach (var key in table.Keys)
            rows[i++] = new InteropMethod(key, found.GetValueOrDefault(key, fallback));
        return rows;
    }

    static InteropSurface Surface(Dictionary<string, string> found, string fallback) =>
        new(BuildRows(Signatures, found, fallback), BuildRows(Targets, found, fallback), BuildRows(Objects, found, fallback));

    internal static InteropSurface Unavailable() => Surface(EmptyFound, "unknown");

    static string Text(MetadataReader reader, StringHandle handle)
    {
        string value = reader.GetString(handle);
        if (value.Length > 256) throw new InspectionRefusal("interop_name_size_bound");
        return value;
    }

    // Only local Unity definitions and the primitive types above qualify. Refuse
    // nested generic arguments rather than recursively interpreting arbitrary blobs.
    static string? TypeName(MetadataReader reader, ref BlobReader blob, bool generic = true)
    {
        byte tag = blob.ReadByte();
        if (tag == 0x15 && generic)
        {
            string? name = TypeName(reader, ref blob, false);
            int count = blob.ReadCompressedInteger();
            if (name == null || count is not (1 or 2)) return null;
            var args = new string?[count];
            for (int i = 0; i < count; i++) args[i] = TypeName(reader, ref blob, false);
            return name + "<" + string.Join(",", args) + ">";
        }
        if (tag is not (0x11 or 0x12))
            return tag switch { 1 => "System.Void", 2 => "System.Boolean", 8 => "System.Int32", 0x18 => "System.IntPtr", _ => null };
        var handle = blob.ReadTypeHandle();
        if (handle.Kind != HandleKind.TypeDefinition || handle.IsNil) return null;
        var type = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
        string local = Text(reader, type.Name);
        if (type.IsNested)
        {
            if (tag != 0x12) return null;
            var parent = reader.GetTypeDefinition(type.GetDeclaringType());
            return Text(reader, parent.Namespace) + "." + Text(reader, parent.Name) + "/" + local;
        }
        string full = Text(reader, type.Namespace) + "." + local;
        if (!full.StartsWith("UnityEngine.", StringComparison.Ordinal)) return null;
        bool value = full is Scene or "UnityEngine.Vector3" or "UnityEngine.Quaternion"
            or "UnityEngine.RenderTextureFormat" or "UnityEngine.RenderTextureReadWrite"
            or "UnityEngine.Rendering.TextureDimension" or "UnityEngine.HideFlags";
        return value == (tag == 0x11) ? full : null;
    }

    static OwnerEntry? MatchOwner(MetadataReader reader, StringHandle ns, StringHandle name)
    {
        foreach (var entry in OwnerEntries)
        {
            if (reader.StringComparer.Equals(name, entry.Name) &&
                reader.StringComparer.Equals(ns, entry.Namespace))
                return entry;
        }
        return null;
    }

    static string? MatchMethodName(MetadataReader reader, StringHandle name, string[] candidates)
    {
        foreach (var candidate in candidates)
            if (reader.StringComparer.Equals(name, candidate)) return candidate;
        return null;
    }

    internal static InteropSurface Read(PEReader pe, MetadataReader reader, InspectionBudget budget)
    {
        var found = new Dictionary<string, string>();
        int count = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            budget.Check();
            var type = reader.GetTypeDefinition(handle);
            if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public ||
                type.GetGenericParameters().Count != 0) continue;
            if (!reader.StringComparer.StartsWith(type.Namespace, "UnityEngine")) continue;
            var ownerEntry = MatchOwner(reader, type.Namespace, type.Name);
            if (ownerEntry == null) continue;
            string owner = ownerEntry.FullName;
            foreach (var member in type.GetMethods())
            {
                if (++count > 4096) throw new InspectionRefusal("interop_method_count_bound");
                var method = reader.GetMethodDefinition(member);
                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public) continue;
                var blob = reader.GetBlobReader(method.Signature);
                bool isStatic = (method.Attributes & MethodAttributes.Static) != 0;
                if (blob.ReadByte() != (isStatic ? 0 : 0x20)) continue;
                int arity = blob.ReadCompressedInteger();
                if (arity > 3 && !(arity == 5 && owner == "UnityEngine.RenderTexture" &&
                                   reader.StringComparer.Equals(method.Name, ".ctor"))) continue;
                var result = TypeName(reader, ref blob);
                if (result == null) continue;
                string? methodName = MatchMethodName(reader, method.Name, ownerEntry.MethodNames);
                if (methodName == null)
                {
                    bool valid = true;
                    for (int i = 0; i < arity; i++)
                    {
                        if (TypeName(reader, ref blob) == null) { valid = false; break; }
                    }
                    if (valid && blob.RemainingBytes == 0) _ = Text(reader, method.Name);
                    continue;
                }
                string signature;
                if (arity == 0)
                {
                    if (blob.RemainingBytes != 0) continue;
                    signature = $"{result} {owner}::{methodName}()";
                }
                else
                {
                    var args = new string[arity];
                    bool valid = true;
                    for (int i = 0; i < arity; i++)
                    {
                        var arg = TypeName(reader, ref blob);
                        if (arg == null) { valid = false; break; }
                        args[i] = arg;
                    }
                    if (!valid || blob.RemainingBytes != 0) continue;
                    signature = $"{result} {owner}::{methodName}({string.Join(",", args)})";
                }
                if (!Signatures.TryGetValue(signature, out bool expected) &&
                    !Targets.TryGetValue(signature, out expected) && !Objects.TryGetValue(signature, out expected)) continue;
                if (expected != isStatic) continue;
                if (!found.TryAdd(signature, Body(pe, reader, method, budget))) found[signature] = "ambiguous";
            }
        }
        return Surface(found, "not_observed");
    }

    const byte UnknownOperand = 0xFF;
    static readonly (byte[] Single, byte[] TwoByte) OperandTables = BuildOperandTables();

    static (byte[] Single, byte[] TwoByte) BuildOperandTables()
    {
        var single = new byte[256];
        var twoByte = new byte[256];
        Array.Fill(single, UnknownOperand);
        Array.Fill(twoByte, UnknownOperand);
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var op = (OpCode)field.GetValue(null)!;
            ushort code = unchecked((ushort)op.Value);
            byte operand = (byte)op.OperandType;
            if (code < 256) single[code] = operand;
            else if ((code & 0xFF00) == 0xFE00) twoByte[code & 0xFF] = operand;
        }
        return (single, twoByte);
    }

    static bool TryGetOperand(ushort code, out OperandType operand)
    {
        byte raw = code < 256
            ? OperandTables.Single[code]
            : ((code & 0xFF00) == 0xFE00 ? OperandTables.TwoByte[code & 0xFF] : UnknownOperand);
        if (raw == UnknownOperand)
        {
            operand = default;
            return false;
        }
        operand = (OperandType)raw;
        return true;
    }

    static string Body(PEReader pe, MetadataReader reader, MethodDefinition method, InspectionBudget budget)
    {
        if (method.RelativeVirtualAddress == 0 || (method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
            return "no_il_body";
        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
        if (il.Length > 16384) throw new InspectionRefusal("interop_body_size_bound");
        budget.Check(il.Length);
        bool invoke = false, field = false, delegated = false, hasRet = false;
        string accessor = reader.StringComparer.Equals(method.Name, "get_onPreRender")
            ? "il2cpp_field_static_get_value" : "il2cpp_field_static_set_value";
        Span<ushort> head = stackalloc ushort[5];
        int headCount = 0;
        while (il.RemainingBytes > 0)
        {
            ushort code = il.ReadByte();
            if (code == 0xfe)
            {
                if (il.RemainingBytes == 0) return "unknown_il";
                code = (ushort)(0xfe00 | il.ReadByte());
            }
            if (code != 0)
            {
                if (headCount < 5) head[headCount++] = code;
                if (code == 0x2a) hasRet = true;
            }
            if (!TryGetOperand(code, out var operand)) return "unknown_il";
            if (operand == OperandType.InlineMethod)
            {
                int raw = il.ReadInt32();
                if ((raw >> 24) is not (0x06 or 0x0a or 0x2b)) return "unknown_il";
                var token = MetadataTokens.EntityHandle(raw);
                if (token.Kind == HandleKind.MemberReference)
                {
                    var member = reader.GetMemberReference((MemberReferenceHandle)token);
                    if (member.Parent.Kind != HandleKind.TypeReference) continue;
                    var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                    if (code == 0x28 && reader.StringComparer.Equals(type.Namespace, "Il2CppInterop.Runtime") &&
                        reader.StringComparer.Equals(type.Name, "IL2CPP") && type.ResolutionScope.Kind == HandleKind.AssemblyReference &&
                        reader.StringComparer.Equals(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name, "Il2CppInterop.Runtime"))
                    {
                        string call = Text(reader, member.Name);
                        invoke |= call == "il2cpp_runtime_invoke";
                        field |= call == accessor;
                    }
                }
                if (token.Kind == HandleKind.MethodDefinition && code is 0x28 or 0x6f)
                {
                    var target = reader.GetMethodDefinition((MethodDefinitionHandle)token);
                    delegated |= reader.StringComparer.Equals(target.Name, "Invoke") &&
                        Text(reader, reader.GetTypeDefinition(target.GetDeclaringType()).Name).EndsWith("Delegate", StringComparison.Ordinal);
                }
                continue;
            }
            int size = operand switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineI or OperandType.ShortInlineVar or OperandType.ShortInlineBrTarget => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => -1,
                _ => 4
            };
            if (size < 0 || size > il.RemainingBytes) return "unknown_il";
            il.Offset += size;
        }
        ReadOnlySpan<ushort> prefix = head[..headCount];
        // A constructor may call its base before an unconditional throw.
        if (reader.StringComparer.Equals(method.Name, ".ctor") &&
            prefix.Length >= 2 && prefix[0] == 0x02 && prefix[1] == 0x28)
            prefix = prefix[2..];
        // A throw inside a null-argument guard is not an unconditional stub.
        if ((prefix.Length >= 3 && prefix[0] == 0x72 && prefix[1] == 0x73 && prefix[2] == 0x7a) ||
            (prefix.Length >= 2 && (prefix[0] == 0x73 || prefix[0] == 0x14) && prefix[1] == 0x7a))
            return "throwing_stub";
        if (!hasRet) return "unknown_il";
        return invoke ? "runtime_invoke_marker" : field ? "static_field_marker" :
            delegated ? "delegate_invoke_marker" : "other_il";
    }
}
