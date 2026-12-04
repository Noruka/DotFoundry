using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotFoundry.Runtime.Extensions;

/// <summary>Un problema que encuentra <see cref="AssemblyInspector"/> en un ensamblado de un paquete.</summary>
public sealed record AssemblyFinding(string Code, string Assembly, string Message)
{
    public override string ToString() => $"{Code} {Assembly}: {Message}";
}

/// <summary>
/// Lee los metadatos de los ensamblados de un paquete <b>sin cargarlos</b> (03/12/2026, auditoría S-01 e informe de solidez,
/// hallazgos 6 y 7), así que ningún código del paquete corre antes de pasar por aquí. Hace dos comprobaciones:
/// <list type="number">
/// <item><b>API prohibidas</b> (<c>DF0121</c>): una extensión solo habla con la plataforma por <c>DotFoundry.Sdk</c>. No puede
/// referenciar los ensamblados internos (<c>DotFoundry.*</c> salvo el SDK, EF Core, Npgsql, ASP.NET Core, Hangfire, OpenIddict,
/// la configuración del host) ni usar archivos, procesos, variables de entorno, sockets, carga de ensamblados, reflexión que
/// invoca, emisión de código, código nativo o código no verificable. Es una red de seguridad para el código del propio
/// equipo, no una caja de arena: la frontera de verdad es que solo el superadministrador instala paquetes.</item>
/// <item><b>Referencias rotas</b> (<c>DF0122</c>): cada tipo y cada miembro que el paquete usa de <c>DotFoundry.Sdk</c> o de otra
/// extensión existe, con la misma firma, en lo que habrá instalado. .NET solo lo comprueba al ejecutar el método, y un cambio
/// incompatible en una extensión base pasaba la validación y fallaba después con <c>MissingMethodException</c>.</item>
/// </list>
/// </summary>
public static class AssemblyInspector
{
    /// <summary>Ensamblados del host que una extensión no puede referenciar (prefijos de nombre simple).</summary>
    private static readonly string[] ForbiddenAssemblies =
    [
        "DotFoundry.", "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Hangfire", "OpenIddict",
        "Microsoft.Extensions.Configuration", "Microsoft.Extensions.Http", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Options", "Dynasoft.",
        "System.Runtime.Loader", "System.Reflection.Emit", "System.Diagnostics.Process", "System.Net.Sockets", "System.IO.Pipes",
        "System.IO.MemoryMappedFiles", "System.IO.FileSystem.Watcher",
        // dynamic: el enlazador de C# llama por reflexión a lo que sea.
        "Microsoft.CSharp",
    ];

    /// <summary>Ensamblados de la plataforma que sí se pueden referenciar aunque empiecen como uno prohibido.</summary>
    private static readonly string[] AllowedAssemblies = ["DotFoundry.Sdk"];

    /// <summary>Tipos prohibidos enteros (nombre completo).</summary>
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

    /// <summary>Miembros prohibidos de tipos que sí se pueden usar (tipo, nombres de miembro).</summary>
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
        // Las llamadas salientes van por IOutboundHttp (03/12/2026): ni HttpClient ni manejadores propios.
        ["System.Net.Http.HttpClient"] = [".ctor"],
        ["System.Net.Http.HttpClientHandler"] = [".ctor"],
        ["System.IO.StreamReader"] = [".ctor:string"],
        ["System.IO.StreamWriter"] = [".ctor:string"],
        ["System.GC"] = ["AllocateUninitializedArray"],
        // El compilador usa Unsafe.As/Add/AsRef para los arrays en línea de las expresiones de colección: solo eso se admite.
        ["System.Runtime.CompilerServices.Unsafe"] = ["Read", "Write", "ReadUnaligned", "WriteUnaligned", "Copy", "CopyBlock", "CopyBlockUnaligned", "InitBlock",
            "InitBlockUnaligned", "AsPointer", "Unbox", "SkipInit", "Subtract", "ByteOffset", "AddByteOffset", "SubtractByteOffset", "NullRef", "BitCast"],
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = ["GetUninitializedObject", "PrepareMethod", "PrepareDelegate", "RunClassConstructor", "RunModuleConstructor", "GetObjectValue"],
    };

    /// <summary>Lo único de <c>System.Environment</c> que una extensión puede usar.</summary>
    private static readonly HashSet<string> AllowedEnvironment = new(StringComparer.Ordinal)
    {
        "get_NewLine", "get_TickCount", "get_TickCount64", "get_ProcessorCount", "get_CurrentManagedThreadId", "get_StackTrace",
    };

    /// <summary>
    /// Comprueba los ensamblados de un paquete (nombre simple → bytes). <paramref name="checkAgainst"/> son los ensamblados
    /// contra los que se resuelven las referencias de <c>DotFoundry.Sdk</c> y de otras extensiones (por nombre simple); sin él
    /// solo se buscan API prohibidas. <paramref name="shared"/> dice si un nombre lo resuelve el host (y no se inspecciona).
    /// </summary>
    public static IReadOnlyList<AssemblyFinding> Inspect(IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyDictionary<string, Assembly>? checkAgainst = null,
        Func<string, bool>? shared = null)
    {
        var findings = new List<AssemblyFinding>();
        var own = new HashSet<string>(assemblies.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, bytes) in assemblies)
        {
            if (shared?.Invoke(name) == true)
                continue;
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

        // Ensamblados referenciados.
        foreach (var handle in reader.AssemblyReferences)
        {
            var reference = reader.GetString(reader.GetAssemblyReference(handle).Name);
            if (own.Contains(reference) || AllowedAssemblies.Contains(reference, StringComparer.OrdinalIgnoreCase))
                continue;
            if (checkAgainst?.ContainsKey(reference) == true)
                continue; // otra extensión del entorno
            if (ForbiddenAssemblies.FirstOrDefault(p => reference.StartsWith(p, StringComparison.OrdinalIgnoreCase)) is { } prefix)
                Forbid($"It references {reference}, which belongs to the platform internals; an extension only talks to the platform through DotFoundry.Sdk.");
        }

        // Código nativo y no verificable.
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

        // Tipos referenciados.
        foreach (var handle in reader.TypeReferences)
        {
            var full = FullName(reader, handle);
            if (ForbiddenTypes.Contains(full) || full.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) || full.StartsWith("System.Net.Sockets.", StringComparison.Ordinal))
                Forbid($"It uses {full}.");
        }

        // Miembros referenciados.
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
                // new T() se compila como Activator.CreateInstance<T>(): la versión genérica sí vale.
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

    // ---- Referencias rotas (DF0122) ----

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
        blob.ReadSignatureTypeCode(); // class o valuetype
        var inner = blob.ReadTypeHandle();
        return inner.Kind == HandleKind.TypeReference ? resolve((TypeReferenceHandle)inner) : null;
    }

    // ---- Utilidades de metadatos ----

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
    /// Nombres de tipo de una firma de metadatos, escritos igual que <see cref="Of(Type)"/> los escribe para un tipo de
    /// reflexión, para comparar firmas sin cargar el paquete.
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

        /// <summary>El nombre de un tipo de reflexión en el formato de la firma.</summary>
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
