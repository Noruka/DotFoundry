using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>
    /// Los enumerados del modelo (13/11/2026): cada <see cref="ExtensibleEnum{T}"/> declarado en una extensión instalada con
    /// los valores de su clase y los de las clases <see cref="ExtendsEnumAttribute"/> de las demás, y los <c>enum</c> de C# de
    /// los campos. Comprueba DF0170–DF0174 y deja en cada campo enumerado su <see cref="FieldMetadata.Enum"/>.
    /// </summary>
    private static Dictionary<Type, EnumMetadata> CompileEnums(List<ExtensionMetadata> extensions, List<TableMetadata> tables, List<MetadataError> errors)
    {
        var declared = new List<(Type Type, ExtensionMetadata? Extension)>();
        var extenders = new List<(Type Type, Type Target, ExtensionMetadata Extension)>();
        foreach (var extension in extensions)
        {
            foreach (var type in SafeTypes(extension.Assembly))
            {
                if (type.IsClass && !type.IsAbstract && ExtensibleEnums.IsExtensible(type))
                    declared.Add((type, extension));
                if (type.GetCustomAttribute<ExtendsEnumAttribute>() is { } extends)
                    extenders.Add((type, extends.EnumType, extension));
            }
        }

        // Los extensibles de los campos que no declara ninguna extensión del modelo (una librería común) también cuentan.
        foreach (var type in tables.SelectMany(t => t.Fields).Select(f => NotNull(f.ClrType)).Where(ExtensibleEnums.IsExtensible).Distinct())
            if (declared.All(d => d.Type != type))
                declared.Add((type, null));

        var enums = new Dictionary<Type, EnumMetadata>();
        foreach (var (type, extension) in declared)
        {
            if (!type.IsSealed)
                errors.Add(new(MetadataErrorCodes.InvalidEnumValue, $"Extensible enum '{type.Name}' must be a sealed class.", type.FullName));
            if (ExtensibleEnums.ExtensibleBase(type)!.GetGenericArguments()[0] != type)
            {
                errors.Add(new(MetadataErrorCodes.InvalidEnumValue, $"Extensible enum '{type.Name}' must derive from ExtensibleEnum<{type.Name}>.", type.FullName));
                continue;
            }
            if (type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) is null)
            {
                errors.Add(new(MetadataErrorCodes.InvalidEnumValue, $"Extensible enum '{type.Name}' needs a parameterless constructor (or none declared).", type.FullName));
                continue;
            }
            var declarers = new List<(Type, ExtensionMetadata?)> { (type, extension) };
            declarers.AddRange(extenders.Where(e => e.Target == type).Select(e => (e.Type, (ExtensionMetadata?)e.Extension)));
            var metadata = EnumMetadata.FromExtensible(type, declarers, out var problems, out var duplicates);
            foreach (var (field, problem) in problems)
                errors.Add(new(MetadataErrorCodes.InvalidEnumValue, $"Value '{field.DeclaringType?.Name}.{field.Name}' of {type.Name} {problem}.", $"{field.DeclaringType?.FullName}.{field.Name}"));
            foreach (var (value, other) in duplicates)
            {
                var where = $"{value.Field?.DeclaringType?.FullName}.{value.Name}";
                var owners = $"{Owner(value)} and {Owner(other)}";
                errors.Add(value.Ordinal == other.Ordinal
                    ? new(MetadataErrorCodes.DuplicateEnumOrdinal, $"Values '{value.Name}' and '{other.Name}' of {type.Name} have the same ordinal {value.Ordinal} ({owners}); give one another number.", where)
                    : new(MetadataErrorCodes.DuplicateEnumName, $"{type.Name} has two values named '{value.Name}' ({owners}); rename one.", where));
            }
            ValidateImplementations(metadata, errors);
            enums[type] = metadata;
        }

        foreach (var (type, target, _) in extenders)
        {
            if (!(type.IsAbstract && type.IsSealed))
                errors.Add(new(MetadataErrorCodes.InvalidEnumExtension, $"'{type.Name}' has [ExtendsEnum] and must be a static class.", type.FullName));
            if (!ExtensibleEnums.IsExtensible(target))
                errors.Add(new(MetadataErrorCodes.InvalidEnumExtension, $"'{type.Name}' extends {target.Name}, which is not an ExtensibleEnum; only an ExtensibleEnum can be extended (a C# enum is a closed set).", type.FullName));
            else if (!enums.ContainsKey(target))
                errors.Add(new(MetadataErrorCodes.InvalidEnumExtension, $"'{type.Name}' extends {target.Name}, which is not an enum of an installed extension.", type.FullName));
        }

        // Los enum de C# de los campos: cerrados, iguales en todos los entornos.
        foreach (var type in tables.SelectMany(t => t.Fields).Select(f => NotNull(f.ClrType)).Where(t => t.IsEnum).Distinct())
            enums[type] = EnumMetadata.Of(type);

        foreach (var field in tables.SelectMany(t => t.Fields).Where(f => EnumMetadata.IsEnum(f.ClrType)))
            field.Enum = enums.GetValueOrDefault(NotNull(field.ClrType));
        return enums;

        static string Owner(EnumValueMetadata value) => value.Extension?.Id ?? value.Field?.DeclaringType?.Name ?? "?";
    }

    /// <summary>DF0174: cada interfaz de <c>[Implements]</c> tiene, para cada valor, una clase que la implementa y se puede crear.</summary>
    private static void ValidateImplementations(EnumMetadata metadata, List<MetadataError> errors)
    {
        var type = metadata.ClrType;
        foreach (var contract in metadata.Interfaces)
        {
            if (!contract.Interface.IsInterface)
            {
                errors.Add(new(MetadataErrorCodes.InvalidEnumImplementation, $"{type.Name} has [Implements({contract.Interface.Name})], which is not an interface.", type.FullName));
                continue;
            }
            foreach (var (implementation, role) in new[] { (contract.Default, "Default"), (contract.UnknownValue, "UnknownValue") })
                if (implementation is not null && !Creatable(implementation, contract.Interface))
                    errors.Add(new(MetadataErrorCodes.InvalidEnumImplementation, $"{type.Name} has [Implements({contract.Interface.Name}, {role} = typeof({implementation.Name}))], which is not a concrete class implementing {contract.Interface.Name}.", type.FullName));
        }
        foreach (var value in metadata.Values)
        {
            var where = $"{value.Field?.DeclaringType?.FullName}.{value.Name}";
            foreach (var implementation in value.Field?.GetCustomAttributes<ImplementationAttribute>() ?? [])
            {
                var implementing = metadata.Interfaces.Where(i => i.Interface.IsAssignableFrom(implementation.ImplementationType)).ToList();
                if (implementing.Count == 0)
                    errors.Add(new(MetadataErrorCodes.InvalidEnumImplementation, $"Value '{value.Name}' of {type.Name} has [Implementation(typeof({implementation.ImplementationType.Name}))], which implements none of the interfaces in [Implements] of {type.Name}.", where));
                else if (!Creatable(implementation.ImplementationType, implementing[0].Interface))
                    errors.Add(new(MetadataErrorCodes.InvalidEnumImplementation, $"Value '{value.Name}' of {type.Name} has [Implementation(typeof({implementation.ImplementationType.Name}))], which must be a concrete class with a public constructor.", where));
            }
            foreach (var contract in metadata.Interfaces.Where(i => i.Interface.IsInterface && i.Default is null && !value.Implementations.ContainsKey(i.Interface)))
                errors.Add(new(MetadataErrorCodes.InvalidEnumImplementation, $"Value '{value.Name}' of {type.Name} has no implementation of {contract.Interface.Name}; add [Implementation(typeof(...))] or a Default in [Implements].", where));
        }

        static bool Creatable(Type implementation, Type contract)
            => implementation is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false } && contract.IsAssignableFrom(implementation)
               && implementation.GetConstructors().Length > 0;
    }

    private static Type NotNull(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    /// <summary>Al final de la compilación, los enumerados de las variables de página (no son campos de tabla).</summary>
    private static void AssignEnums(IEnumerable<PageMetadata> pages, Dictionary<Type, EnumMetadata> enums)
    {
        foreach (var variable in pages.SelectMany(p => p.Variables).Where(f => EnumMetadata.IsEnum(f.ClrType)))
        {
            var type = NotNull(variable.ClrType);
            if (!enums.TryGetValue(type, out var metadata))
                enums[type] = metadata = EnumMetadata.Of(type);
            variable.Enum = metadata;
        }
    }
}
