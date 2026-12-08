using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DotFoundry.Runtime.Extensions;

/// <summary>
/// A problem <see cref="AssemblyInspector"/> finds in a package assembly. <see cref="Consentable"/> findings are in a
/// library the package bundles (not the extension's own assembly) and do not reach platform internals: platform staff may
/// accept them for that package version. <see cref="Internal"/> findings reach platform internals and are refused even in
/// unrestricted mode.
/// </summary>
#if DOTFOUNDRY_LINKED
internal
#else
public
#endif
sealed record AssemblyFinding(string Code, string Assembly, string Message, bool Consentable = false, bool Internal = false)
{
    public override string ToString() => $"{Code} {Assembly}: {Message}";
}

/// <summary>
/// Reads the metadata of a package's assemblies <b>without loading them</b>, so no package code runs before passing
/// through here. Performs two checks:
/// <list type="number">
/// <item><b>Allowed APIs</b> (<c>DF0121</c>): an extension talks to the platform only through <c>DotFoundry.Sdk</c> and
/// uses only the .NET APIs of <see cref="ExtensionApiPolicy"/> (an allow-list: namespaces, minus denied types and members).
/// It cannot reference platform internals (<c>DotFoundry.*</c> except the SDK, EF Core, Npgsql, ASP.NET Core, Hangfire,
/// OpenIddict, host configuration) nor use native or unverifiable code. A reference counts as the SDK or .NET only when
/// it points to an assembly the host provides, never by the namespace a package declares.</item>
/// <item><b>Broken references</b> (<c>DF0122</c>): every type and member the package uses from <c>DotFoundry.Sdk</c> or
/// another extension exists, with the same signature, in what will be installed. .NET only checks this when the method
/// runs, so an incompatible change in a base extension would otherwise pass validation and fail later with
/// <c>MissingMethodException</c>.</item>
/// </list>
/// </summary>
#if DOTFOUNDRY_LINKED
internal
#else
public
#endif
static class AssemblyInspector
{
    /// <summary>Platform assemblies (simple name prefixes) no package code may reference, not even with consent.</summary>
    private static readonly string[] InternalAssemblies =
    [
        "DotFoundry.", "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Hangfire", "OpenIddict",
        "Microsoft.Extensions.Configuration", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Options", "Dynasoft.",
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
        || InternalAssemblies.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private const string SdkAssembly = "DotFoundry.Sdk";
    private const string ExtensionAttributeType = "DotFoundry.Extensions.ExtensionAttribute";

    /// <summary>The SHA-256 of an assembly image, lower-case hex: what a consent records.</summary>
    public static string Sha256(byte[] image) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(image));

    /// <summary>
    /// Checks a package's assemblies (simple name → bytes). <paramref name="checkAgainst"/> are the assemblies that
    /// references to <c>DotFoundry.Sdk</c> and other extensions resolve against (by simple name); without it only the API
    /// rules are checked. <paramref name="shared"/> says whether the host resolves a name: the package cannot bring an
    /// assembly with that name, nor with a reserved one (<see cref="IsReservedName"/>).
    /// <paramref name="consented"/> are libraries (name → SHA-256) whose API findings staff accepted: only references to
    /// platform internals and broken references are reported for them.
    /// </summary>
    public static IReadOnlyList<AssemblyFinding> Inspect(IReadOnlyDictionary<string, byte[]> assemblies, IReadOnlyDictionary<string, Assembly>? checkAgainst = null,
        Func<string, bool>? shared = null, ExtensionApiPolicy? policy = null, IReadOnlyDictionary<string, string>? consented = null)
    {
        policy ??= ExtensionApiPolicy.Default;
        var findings = new List<AssemblyFinding>();
        var own = new HashSet<string>(assemblies.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, bytes) in assemblies)
        {
            if (IsReservedName(name) || shared?.Invoke(name) == true)
            {
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name,
                    "The package contains an assembly with a name reserved for .NET, the platform or a library the host provides; remove it from the package (reference the NuGet package instead of copying its DLL).", Internal: true));
                continue;
            }
            var accepted = consented is not null && consented.TryGetValue(name, out var hash) && string.Equals(hash, Sha256(bytes), StringComparison.OrdinalIgnoreCase);
            try
            {
                using var pe = new PEReader(ImmutableArray.Create(bytes));
                if (!pe.HasMetadata)
                {
                    if (!accepted)
                        findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, "It is not a .NET assembly (native code).", Consentable: true));
                    continue;
                }
                var reader = pe.GetMetadataReader();
                InspectOne(name, pe, reader, own, checkAgainst, shared, policy, accepted, findings);
            }
            catch (BadImageFormatException ex)
            {
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, "It cannot be read as a .NET assembly: " + ex.Message));
            }
        }
        return findings;
    }

    /// <summary>Whether the assembly declares <c>[assembly: Extension]</c> (the package's own code, never consentable).</summary>
    public static bool IsExtensionAssembly(MetadataReader reader)
        => reader.GetAssemblyDefinition().GetCustomAttributes().Any(h => AttributeType(reader, reader.GetCustomAttribute(h)) == ExtensionAttributeType);

    private static void InspectOne(string name, PEReader pe, MetadataReader reader, HashSet<string> own, IReadOnlyDictionary<string, Assembly>? checkAgainst,
        Func<string, bool>? shared, ExtensionApiPolicy policy, bool accepted, List<AssemblyFinding> findings)
    {
        var consentable = !IsExtensionAssembly(reader);
        void Forbid(string message, bool reachesInternals = false)
        {
            if (accepted && !reachesInternals)
                return;
            if (findings.Count(f => f.Assembly == name) < 25 && !findings.Any(f => f.Assembly == name && f.Message == message))
                findings.Add(new(ExtensionSecurityErrors.ForbiddenApi, name, message, consentable && !reachesInternals, reachesInternals));
        }
        static string Hint(string fullName) => ExtensionApiPolicy.AlternativeFor(fullName) is { } alternative ? $" ({alternative})" : string.Empty;

        // Referenced assemblies: what the host provides is checked type by type below; platform internals never.
        var external = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var handle in reader.AssemblyReferences)
        {
            var reference = reader.GetString(reader.GetAssemblyReference(handle).Name);
            if (own.Contains(reference) || string.Equals(reference, SdkAssembly, StringComparison.OrdinalIgnoreCase) || checkAgainst?.ContainsKey(reference) == true)
                continue;
            if (InternalAssemblies.Any(p => reference.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                Forbid($"It references {reference}, which belongs to the platform internals; an extension only talks to the platform through DotFoundry.Sdk.", reachesInternals: true);
            else if (policy.IsAllowedAssembly(reference))
                external.Add(reference);
            // Anything else the host provides is off limits; a name it does not have is another extension (or fails to load).
            else if (shared is null || shared(reference))
                Forbid($"It references {reference}, which is not available to extensions.");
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
                Forbid("It declares IgnoresAccessChecksToAttribute to reach internal members of other assemblies.", reachesInternals: true);
        }

        // Referenced types of host assemblies: the allow-list.
        foreach (var handle in reader.TypeReferences)
        {
            if (ScopeAssembly(reader, handle) is not { } assembly || !external.Contains(assembly))
                continue;
            var full = FullName(reader, handle);
            if (policy.CheckType(full) is { } reason)
                Forbid($"It uses {full}: {reason}{Hint(full)}.");
        }

        // Referenced members of host types.
        var provider = new SignatureNames(reader);
        var unsafeMembers = new HashSet<EntityHandle>();
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (ParentType(reader, member.Parent) is not { } parent || ScopeAssembly(reader, parent) is not { } assembly || !external.Contains(assembly))
                continue;
            var parentName = FullName(reader, parent);
            if (policy.CheckType(parentName) is not null)
                continue; // already reported with the type
            var memberName = reader.GetString(member.Name);
            // new T() compiles to Activator.CreateInstance<T>(): the generic version is allowed.
            if (parentName == "System.Activator" && GenericArity(reader, member) > 0)
                continue;
            string[] parameters;
            try
            {
                parameters = member.GetKind() == MemberReferenceKind.Method ? [.. member.DecodeMethodSignature(provider, null).ParameterTypes.Select(BareName)] : [];
            }
            catch (BadImageFormatException)
            {
                parameters = [];
            }
            if (policy.IsDeniedMember(parentName, memberName, parameters))
                Forbid($"It uses {parentName}.{memberName}, which is not available to extensions{Hint(parentName + "." + memberName)}.");
            else if (parentName == ExtensionApiRules.UnsafeType)
                unsafeMembers.Add(handle);
        }

        // Unsafe.As/Add/AsRef reinterpret memory: only the compiler's inline array helpers may call them.
        if (unsafeMembers.Count > 0)
        {
            for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                var handle = MetadataTokens.MethodSpecificationHandle(row);
                if (unsafeMembers.Contains(reader.GetMethodSpecification(handle).Method))
                    unsafeMembers.Add(handle);
            }
            foreach (var typeHandle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(typeHandle);
                var helpers = reader.GetString(type.Name) == ExtensionApiRules.CompilerHelpersType && reader.GetString(type.Namespace).Length == 0;
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    var methodName = reader.GetString(method.Name);
                    if (helpers && ExtensionApiRules.CompilerHelpers.Contains(methodName) || method.RelativeVirtualAddress == 0)
                        continue;
                    var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                    if (CalledTokens(body).Any(token => unsafeMembers.Contains(MetadataTokens.EntityHandle(token))))
                        Forbid($"Method {reader.GetString(type.Name)}.{methodName} uses System.Runtime.CompilerServices.Unsafe, which reinterprets memory.");
                }
            }
        }

        if (checkAgainst is not null)
            CheckReferences(name, reader, checkAgainst, findings);
    }

    /// <summary>The tokens of the methods and members an IL body refers to (calls, <c>newobj</c>, <c>ldftn</c>, fields, <c>ldtoken</c>).</summary>
    private static IEnumerable<int> CalledTokens(BlobReader il)
    {
        while (il.RemainingBytes > 0)
        {
            int code = il.ReadByte();
            if (code == 0xFE)
                code = 0xFE00 | il.ReadByte();
            switch (code)
            {
                case 0x27 or 0x28 or 0x6F or 0x73 or 0xD0 or 0xFE06 or 0xFE07 or 0x7B or 0x7C or 0x7D or 0x7E or 0x7F or 0x80:
                    yield return il.ReadInt32();
                    break;
                case 0x45:
                    var targets = il.ReadInt32();
                    il.Offset += targets * 4;
                    break;
                default:
                    il.Offset += OperandSize(code);
                    break;
            }
        }
    }

    private static int OperandSize(int code) => code switch
    {
        0x0E or 0x0F or 0x10 or 0x11 or 0x12 or 0x13 or 0x1F or (>= 0x2B and <= 0x37) or 0xDE or 0xFE12 or 0xFE19 => 1,
        0xFE09 or 0xFE0A or 0xFE0B or 0xFE0C or 0xFE0D or 0xFE0E => 2,
        0x21 or 0x23 => 8,
        0x20 or 0x22 or 0x29 or (>= 0x38 and <= 0x44) or 0x70 or 0x71 or 0x72 or 0x74 or 0x75 or 0x79 or 0x81 or 0x8C or 0x8D or 0x8F
            or 0xA3 or 0xA4 or 0xA5 or 0xC2 or 0xC6 or 0xDD or 0xFE15 or 0xFE16 or 0xFE1C => 4,
        _ => 0,
    };

    /// <summary>The type reference a member hangs from (through a generic instantiation), or null for own types and arrays.</summary>
    private static TypeReferenceHandle? ParentType(MetadataReader reader, EntityHandle parent) => parent.Kind switch
    {
        HandleKind.TypeReference => (TypeReferenceHandle)parent,
        HandleKind.TypeSpecification => GenericDefinitionHandle(reader, (TypeSpecificationHandle)parent),
        _ => null,
    };

    private static TypeReferenceHandle? GenericDefinitionHandle(MetadataReader reader, TypeSpecificationHandle handle)
    {
        var blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
            return null;
        blob.ReadSignatureTypeCode();
        var inner = blob.ReadTypeHandle();
        return inner.Kind == HandleKind.TypeReference ? (TypeReferenceHandle)inner : null;
    }

    /// <summary>The simple name of the assembly a type reference resolves to (through nesting), or null if it is the package's own module.</summary>
    private static string? ScopeAssembly(MetadataReader reader, TypeReferenceHandle handle)
    {
        var scope = reader.GetTypeReference(handle).ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
            scope = reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
        return scope.Kind == HandleKind.AssemblyReference ? reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name) : null;
    }

    /// <summary>A signature type name without generic arguments, as the rules write parameter types.</summary>
    private static string BareName(string type)
    {
        var bracket = type.IndexOf('[');
        return bracket > 0 && !type.EndsWith("[]", StringComparison.Ordinal) ? type[..bracket] : type;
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
