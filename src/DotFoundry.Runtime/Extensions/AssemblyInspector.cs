using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotFoundry.Runtime.Extensions;

/// <summary>A problem <see cref="AssemblyInspector"/> finds in a package assembly.</summary>
public sealed record AssemblyFinding(string Code, string Assembly, string Message)
{
    public override string ToString() => $"{Code} {Assembly}: {Message}";
}

/// <summary>
/// Reads the metadata of a package's assemblies <b>without loading them</b>, so no package code runs before passing
/// through here. Performs two checks:
/// <list type="number">
/// <item><b>Forbidden APIs</b> (<c>DF0121</c>): an extension talks to the platform only through <c>DotFoundry.Sdk</c>. It
/// cannot reference internal assemblies (<c>DotFoundry.*</c> except the SDK, EF Core, Npgsql, ASP.NET Core, Hangfire,
/// OpenIddict, host configuration) or use files, processes, environment variables, sockets, assembly loading, invoking
/// reflection, code emission, native code or unverifiable code. It is a safety net for the team's own code, not a
/// sandbox: the real boundary is that only the super administrator installs packages.</item>
/// <item><b>Broken references</b> (<c>DF0122</c>): every type and member the package uses from <c>DotFoundry.Sdk</c> or
/// another extension exists, with the same signature, in what will be installed. .NET only checks this when the method
/// runs, so an incompatible change in a base extension would otherwise pass validation and fail later with
/// <c>MissingMethodException</c>.</item>
/// </list>
/// </summary>
public static class AssemblyInspector
{
    /// <summary>Host assemblies an extension cannot reference (simple name prefixes).</summary>
    private static readonly string[] ForbiddenAssemblies =
    [
        "DotFoundry.", "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Hangfire", "OpenIddict",
        "Microsoft.Extensions.Configuration", "Microsoft.Extensions.Http", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Options", "Dynasoft.",
        "System.Runtime.Loader", "System.Reflection.Emit", "System.Diagnostics.Process", "System.Net.Sockets", "System.IO.Pipes",
        "System.IO.MemoryMappedFiles", "System.IO.FileSystem.Watcher",
        // dynamic: the C# binder calls anything through reflection.
        "Microsoft.CSharp",
    ];

    /// <summary>
    /// Whether a package may not contain an assembly with this name: one of .NET, of the platform or of a forbidden
    /// library. The host resolves those names itself, so a package that bundled, say, its own <c>Npgsql.dll</c> would pass
    /// the scan as "its own code" and then run against the host's real one.
    /// </summary>
    public static bool IsReservedName(string name) =>
        name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
        || name.Equals("System", StringComparison.OrdinalIgnoreCase) || name.Equals("DotFoundry", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
        || ForbiddenAssemblies.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Platform assemblies that may be referenced even though they match a forbidden prefix.</summary>
    private static readonly string[] AllowedAssemblies = ["DotFoundry.Sdk"];

    /// <summary>Entirely forbidden types (full name).</summary>
    private static readonly HashSet<string> ForbiddenTypes = new(StringComparer.Ordinal)
    {
        "System.IO.File", "System.IO.FileInfo", "System.IO.Directory", "System.IO.DirectoryInfo", "System.IO.FileSystemInfo",
        "System.IO.FileStream", "System.IO.DriveInfo", "System.IO.FileSystemWatcher", "System.IO.RandomAccess",
        "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo",
        "System.AppDomain", "System.Runtime.Loader.AssemblyLoadContext",
        "System.Runtime.InteropServices.Marshal", "System.Runtime.InteropServices.NativeLibrary", "System.Runtime.InteropServices.NativeMemory",
        "System.Runtime.CompilerServices.UnsafeAccessorAttribute",
        "System.Net.Sockets.Socket", "System.Net.Sockets.TcpClient", "System.Net.Sockets.UdpClient", "System.Net.Sockets.TcpListener",
        "System.Net.Http.SocketsHttpHandler",
        "System.Reflection.Emit.DynamicMethod", "System.Reflection.Emit.AssemblyBuilder", "System.Reflection.Emit.ILGenerator",
    };

    /// <summary>Forbidden members of otherwise allowed types (type, member names).</summary>
    private static readonly Dictionary<string, HashSet<string>> ForbiddenMembers = new(StringComparer.Ordinal)
    {
        ["System.Reflection.Assembly"] = ["Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom", "LoadWithPartialName", "ReflectionOnlyLoad", "ReflectionOnlyLoadFrom", "GetEntryAssembly", "CreateInstance"],
        ["System.Reflection.MethodBase"] = ["Invoke"],
        ["System.Reflection.MethodInfo"] = ["Invoke", "CreateDelegate"],
        ["System.Reflection.ConstructorInfo"] = ["Invoke"],
        ["System.Reflection.FieldInfo"] = ["SetValue", "GetValue", "SetValueDirect", "GetValueDirect"],
        ["System.Reflection.PropertyInfo"] = ["SetValue", "GetValue"],
        ["System.Type"] = ["InvokeMember", "GetTypeFromProgID", "GetTypeFromCLSID"],
        ["System.Delegate"] = ["CreateDelegate", "DynamicInvoke"],
        ["System.Activator"] = ["CreateInstance", "CreateInstanceFrom"],
        ["System.Linq.Expressions.LambdaExpression"] = ["Compile"],
        ["System.Linq.Expressions.Expression`1"] = ["Compile"],
        // Outbound calls go through IOutboundHttp: no HttpClient or custom handlers.
        ["System.Net.Http.HttpClient"] = [".ctor"],
        ["System.Net.Http.HttpClientHandler"] = [".ctor"],
        ["System.IO.StreamReader"] = [".ctor:string"],
        ["System.IO.StreamWriter"] = [".ctor:string"],
        ["System.GC"] = ["AllocateUninitializedArray"],
        // The compiler uses Unsafe.As/Add/AsRef for inline arrays in collection expressions: only those are allowed.
        ["System.Runtime.CompilerServices.Unsafe"] = ["Read", "Write", "ReadUnaligned", "WriteUnaligned", "Copy", "CopyBlock", "CopyBlockUnaligned", "InitBlock",
            "InitBlockUnaligned", "AsPointer", "Unbox", "SkipInit", "Subtract", "ByteOffset", "AddByteOffset", "SubtractByteOffset", "NullRef", "BitCast"],
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = ["GetUninitializedObject", "PrepareMethod", "PrepareDelegate", "RunClassConstructor", "RunModuleConstructor", "GetObjectValue"],
    };

    /// <summary>The only parts of <c>System.Environment</c> an extension may use.</summary>
    private static readonly HashSet<string> AllowedEnvironment = new(StringComparer.Ordinal)
    {
        "get_NewLine", "get_TickCount", "get_TickCount64", "get_ProcessorCount", "get_CurrentManagedThreadId", "get_StackTrace",
    };

    /// <summary>
    /// Checks a package's assemblies (simple name → bytes). <paramref name="checkAgainst"/> are the assemblies that
    /// references to <c>DotFoundry.Sdk</c> and other extensions resolve against (by simple name); without it only forbidden
    /// APIs are checked. <paramref name="shared"/> says whether the host resolves a name: the package cannot bring an
    /// assembly with that name, nor with a reserved one (<see cref="IsReservedName"/>).
    /// </summary>
    public static IReadOnlyList<AssemblyFinding> Inspect(IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyDictionary<string, Assembly>? checkAgainst = null,
        Func<string, bool>? shared = null)
    {
        var findings = new List<AssemblyFinding>();
        var own = new HashSet<string>(assemblies.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, bytes) in assemblies)
        {
            if (IsReservedName(name) || shared?.Invoke(name) == true)
            {
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name,
                    "The package contains an assembly with a name reserved for .NET, the platform or a library the host provides; remove it from the package (reference the NuGet package instead of copying its DLL)."));
                continue;
            }
            try
            {
                using var pe = new PEReader(ImmutableArray.Create(bytes));
                if (!pe.HasMetadata)
                {
                    findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, "It is not a .NET assembly (native code is not allowed)."));
                    continue;
                }
                var reader = pe.GetMetadataReader();
                InspectOne(name, reader, own, checkAgainst, findings);
            }
            catch (BadImageFormatException ex)
            {
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, "It cannot be read as a .NET assembly: " + ex.Message));
            }
        }
        return findings;
    }

    private static void InspectOne(string name, MetadataReader reader, HashSet<string> own, IReadOnlyDictionary<string, Assembly>? checkAgainst, List<AssemblyFinding> findings)
    {
        void Forbid(string message)
        {
            if (findings.Count(f => f.Assembly == name) < 25 && !findings.Any(f => f.Assembly == name && f.Message == message))
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, message));
        }

        // Referenced assemblies.
        foreach (var handle in reader.AssemblyReferences)
        {
            var reference = reader.GetString(reader.GetAssemblyReference(handle).Name);
            if (own.Contains(reference) || AllowedAssemblies.Contains(reference, StringComparer.OrdinalIgnoreCase))
                continue;
            if (checkAgainst?.ContainsKey(reference) == true)
                continue; // another extension in the environment
            if (ForbiddenAssemblies.FirstOrDefault(p => reference.StartsWith(p, StringComparison.OrdinalIgnoreCase)) is { } prefix)
                Forbid($"It references {reference}, which belongs to the platform internals; an extension only talks to the platform through DotFoundry.Sdk.");
        }

        // Native and unverifiable code.
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                Forbid($"Method {reader.GetString(method.Name)} calls native code (P/Invoke).");
        }
        foreach (var handle in reader.GetModuleDefinition().GetCustomAttributes().Concat(reader.GetAssemblyDefinition().GetCustomAttributes()))
        {
            if (AttributeType(reader, reader.GetCustomAttribute(handle)) is "System.Security.UnverifiableCodeAttribute")
                Forbid("It is compiled with unsafe code (AllowUnsafeBlocks).");
        }
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if (reader.GetString(type.Namespace) == "System.Runtime.CompilerServices" && reader.GetString(type.Name) == "IgnoresAccessChecksToAttribute")
                Forbid("It declares IgnoresAccessChecksToAttribute to reach internal members of other assemblies.");
        }

        // Referenced types.
        foreach (var handle in reader.TypeReferences)
        {
            var full = FullName(reader, handle);
            if (ForbiddenTypes.Contains(full) || full.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) || full.StartsWith("System.Net.Sockets.", StringComparison.Ordinal))
                Forbid($"It uses {full}.");
        }

        // Referenced members.
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            var memberName = reader.GetString(member.Name);
            if (ParentTypeName(reader, member.Parent) is not { } parent)
                continue;
            if (parent == "System.Environment" && !AllowedEnvironment.Contains(memberName))
                Forbid($"It uses System.Environment.{memberName} (environment variables, process exit and the like).");
            else if (ForbiddenMembers.TryGetValue(parent, out var members))
            {
                // new T() compiles to Activator.CreateInstance<T>(): the generic version is allowed.
                if (parent == "System.Activator" && GenericArity(reader, member) > 0)
                    continue;
                if (members.Contains(memberName))
                    Forbid($"It uses {parent}.{memberName}.");
                else if (memberName == ".ctor" && members.Contains(".ctor:string") && FirstParameterIsString(reader, member))
                    Forbid($"It opens a file with new {parent}(path).");
            }
        }

        if (checkAgainst is not null)
            CheckReferences(name, reader, checkAgainst, findings);
    }

    // ---- Broken references (DF0122) ----

    private static void CheckReferences(string name, MetadataReader reader, IReadOnlyDictionary<string, Assembly> targets, List<AssemblyFinding> findings)
    {
        void Broken(string message)
        {
            if (findings.Count(f => f.Assembly == name && f.Code == ExtensionSecurityErrors.BrokenReference) < 25)
                findings.Add(new(ExtensionSecurityErrors.BrokenReference, name, message));
        }

        var types = new Dictionary<TypeReferenceHandle, Type?>();
        Type? Resolve(TypeReferenceHandle handle)
        {
            if (types.TryGetValue(handle, out var known)) return known;
            Type? result = null;
            var reference = reader.GetTypeReference(handle);
            var scope = reference.ResolutionScope;
            if (scope.Kind == HandleKind.AssemblyReference)
            {
                var assemblyName = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
                if (targets.TryGetValue(assemblyName, out var target))
                {
                    var full = FullName(reader, handle);
                    result = target.GetType(full, throwOnError: false);
                    if (result is null)
                        Broken($"It uses the type {full} of {assemblyName}, which the installed version does not have.");
                }
            }
            else if (scope.Kind == HandleKind.TypeReference && Resolve((TypeReferenceHandle)scope) is { } outer)
            {
                var nested = reader.GetString(reference.Name);
                result = outer.GetNestedType(nested, BindingFlags.Public | BindingFlags.NonPublic);
                if (result is null)
                    Broken($"It uses the type {outer.FullName}+{nested}, which the installed version does not have.");
            }
            types[handle] = result;
            return result;
        }

        foreach (var handle in reader.TypeReferences)
            Resolve(handle);

        var provider = new SignatureNames(reader);
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            Type? owner = member.Parent.Kind switch
            {
                HandleKind.TypeReference => Resolve((TypeReferenceHandle)member.Parent),
                HandleKind.TypeSpecification => GenericDefinitionOf(reader, (TypeSpecificationHandle)member.Parent, Resolve),
                _ => null,
            };
            if (owner is null)
                continue;
            var memberName = reader.GetString(member.Name);
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            if (member.GetKind() == MemberReferenceKind.Field)
            {
                var fieldType = member.DecodeFieldSignature(provider, null);
                var found = Hierarchy(owner).SelectMany(t => t.GetFields(all)).Any(f => f.Name == memberName && SignatureNames.Of(f.FieldType) == fieldType);
                if (!found)
                    Broken($"It uses the field {owner.FullName}.{memberName} ({fieldType}), which the installed version does not have.");
                continue;
            }
            var signature = member.DecodeMethodSignature(provider, null);
            var wanted = string.Join(", ", signature.ParameterTypes);
            IEnumerable<MethodBase> candidates = memberName == ".ctor"
                ? owner.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                : Hierarchy(owner).SelectMany(t => t.GetMethods(all)).Where(m => m.Name == memberName);
            var match = candidates.Any(m =>
                m.GetParameters().Length == signature.ParameterTypes.Length
                && (m.IsGenericMethodDefinition ? m.GetGenericArguments().Length : 0) == signature.GenericParameterCount
                && string.Join(", ", m.GetParameters().Select(p => SignatureNames.Of(p.ParameterType))) == wanted
                && (m is not MethodInfo info || SignatureNames.Of(info.ReturnType) == signature.ReturnType));
            if (!match)
                Broken($"It calls {owner.FullName}.{memberName}({wanted}), which the installed version does not have with that signature: it was built against another version. Rebuild it against the installed one.");
        }
    }

    private static IEnumerable<Type> Hierarchy(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            yield return current;
        if (type.IsInterface)
            foreach (var parent in type.GetInterfaces())
                yield return parent;
    }

    private static Type? GenericDefinitionOf(MetadataReader reader, TypeSpecificationHandle handle, Func<TypeReferenceHandle, Type?> resolve)
    {
        var blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
            return null;
        blob.ReadSignatureTypeCode(); // class or valuetype
        var inner = blob.ReadTypeHandle();
        return inner.Kind == HandleKind.TypeReference ? resolve((TypeReferenceHandle)inner) : null;
    }

    // ---- Metadata helpers ----

    private static string FullName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var reference = reader.GetTypeReference(handle);
        var name = reader.GetString(reference.Name);
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            return FullName(reader, (TypeReferenceHandle)reference.ResolutionScope) + "+" + name;
        var ns = reader.GetString(reference.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private static string? ParentTypeName(MetadataReader reader, EntityHandle parent) => parent.Kind switch
    {
        HandleKind.TypeReference => FullName(reader, (TypeReferenceHandle)parent),
        HandleKind.TypeSpecification => SpecificationName(reader, (TypeSpecificationHandle)parent),
        _ => null,
    };

    private static string? SpecificationName(MetadataReader reader, TypeSpecificationHandle handle)
    {
        var blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
            return null;
        blob.ReadSignatureTypeCode();
        var inner = blob.ReadTypeHandle();
        return inner.Kind == HandleKind.TypeReference ? FullName(reader, (TypeReferenceHandle)inner) : null;
    }

    private static string? AttributeType(MetadataReader reader, CustomAttribute attribute)
    {
        var constructor = attribute.Constructor;
        if (constructor.Kind == HandleKind.MemberReference)
            return ParentTypeName(reader, reader.GetMemberReference((MemberReferenceHandle)constructor).Parent);
        if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var type = reader.GetTypeDefinition(reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType());
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }
        return null;
    }

    private static int GenericArity(MetadataReader reader, MemberReference member)
        => member.GetKind() == MemberReferenceKind.Method ? member.DecodeMethodSignature(new SignatureNames(reader), null).GenericParameterCount : 0;

    private static bool FirstParameterIsString(MetadataReader reader, MemberReference member)
    {
        if (member.GetKind() != MemberReferenceKind.Method) return false;
        var signature = member.DecodeMethodSignature(new SignatureNames(reader), null);
        return signature.ParameterTypes.Length > 0 && signature.ParameterTypes[0] == "System.String";
    }

    /// <summary>
    /// Type names of a metadata signature, written the same way <see cref="Of(Type)"/> writes them for a reflection type,
    /// so signatures can be compared without loading the package.
    /// </summary>
    private sealed class SignatureNames(MetadataReader reader) : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Void => "System.Void",
            PrimitiveTypeCode.Boolean => "System.Boolean",
            PrimitiveTypeCode.Char => "System.Char",
            PrimitiveTypeCode.SByte => "System.SByte",
            PrimitiveTypeCode.Byte => "System.Byte",
            PrimitiveTypeCode.Int16 => "System.Int16",
            PrimitiveTypeCode.UInt16 => "System.UInt16",
            PrimitiveTypeCode.Int32 => "System.Int32",
            PrimitiveTypeCode.UInt32 => "System.UInt32",
            PrimitiveTypeCode.Int64 => "System.Int64",
            PrimitiveTypeCode.UInt64 => "System.UInt64",
            PrimitiveTypeCode.Single => "System.Single",
            PrimitiveTypeCode.Double => "System.Double",
            PrimitiveTypeCode.String => "System.String",
            PrimitiveTypeCode.IntPtr => "System.IntPtr",
            PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
            PrimitiveTypeCode.Object => "System.Object",
            PrimitiveTypeCode.TypedReference => "System.TypedReference",
            _ => typeCode.ToString(),
        };

        public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            if (type.GetDeclaringType() is { IsNil: false } declaring)
                return GetTypeFromDefinition(r, declaring, rawTypeKind) + "+" + name;
            var ns = reader.GetString(type.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }

        public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle handle, byte rawTypeKind) => FullName(reader, handle);
        public string GetTypeFromSpecification(MetadataReader r, object? context, TypeSpecificationHandle handle, byte rawTypeKind)
            => reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "[" + string.Join(",", typeArguments) + "]";
        public string GetGenericTypeParameter(object? context, int index) => "!" + index;
        public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;

        private static string Name(Type type) => type.IsNested
            ? Name(type.DeclaringType!) + "+" + type.Name
            : (type.Namespace is { Length: > 0 } ns ? ns + "." : string.Empty) + type.Name;

        /// <summary>The name of a reflection type in signature format.</summary>
        public static string Of(Type type)
        {
            if (type.IsGenericParameter)
                return (type.DeclaringMethod is not null ? "!!" : "!") + type.GenericParameterPosition;
            if (type.IsByRef)
                return Of(type.GetElementType()!) + "&";
            if (type.IsPointer)
                return Of(type.GetElementType()!) + "*";
            if (type.IsArray)
                return Of(type.GetElementType()!) + (type.IsSZArray ? "[]" : "[" + new string(',', type.GetArrayRank() - 1) + "]");
            if (type.IsGenericType)
                return Name(type.GetGenericTypeDefinition()) + "[" + string.Join(",", type.GetGenericArguments().Select(Of)) + "]";
            return Name(type);
        }
    }
}
