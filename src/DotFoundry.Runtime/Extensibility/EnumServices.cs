using System.Collections.Concurrent;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>Los valores de los enumerados extensibles de un modelo (<see cref="IEnumValues"/> del SDK, 13/11/2026).</summary>
public sealed class EnumValues(MetadataModel model) : IEnumValues
{
    public IReadOnlyList<T> All<T>() where T : ExtensibleEnum<T>
        => [.. model.Enum(typeof(T)).Selectable.Select(v => (T)v.Value)];

    public bool TryParse<T>(string text, out T value) where T : ExtensibleEnum<T>
    {
        value = (model.Enum(typeof(T)).Parse(text) as T)!;
        return value is not null;
    }

    public T FromOrdinal<T>(int ordinal) where T : ExtensibleEnum<T> => (T)model.Enum(typeof(T)).FromOrdinal(ordinal);
}

/// <summary>
/// Las implementaciones por valor (<see cref="IEnumImplementations"/>): la clase del valor, la <c>Default</c> o, para un ordinal
/// desconocido, la <c>UnknownValue</c> de <see cref="ImplementsAttribute"/>, creada con los servicios de la ejecución en curso.
/// </summary>
public sealed class EnumImplementations(MetadataModel model, IServiceProvider services) : IEnumImplementations
{
    public TInterface Get<TInterface>(IExtensibleEnum value) where TInterface : class
    {
        ArgumentNullException.ThrowIfNull(value);
        var type = Resolve(model, value, typeof(TInterface));
        var creator = services as ExtensionExecution ?? ExtensionExecution.Current;
        return (TInterface)(creator is not null ? creator.CreateInstance(type) : Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(services, type));
    }

    /// <summary>La clase que implementa <paramref name="contract"/> para ese valor, o un error que dice qué falta.</summary>
    public static Type Resolve(MetadataModel model, IExtensibleEnum value, Type contract)
    {
        var enumeration = model.Enum(value.GetType());
        var declared = enumeration.Interfaces.FirstOrDefault(i => i.Interface == contract)
            ?? throw new InvalidOperationException($"{value.GetType().Name} does not declare [Implements(typeof({contract.Name}))].");
        if (enumeration.Find(value) is { } known)
            return known.Implementations.GetValueOrDefault(contract) ?? declared.Default
                ?? throw new InvalidOperationException($"Value '{known.Name}' of {value.GetType().Name} has no implementation of {contract.Name}.");
        return declared.UnknownValue
            ?? throw new PlatformException(Globalization.Translations.T("The value {0} of {1} is not installed in this environment (its extension may have been uninstalled), and {2} has no implementation for unknown values.",
                value.Ordinal, value.GetType().Name, contract.Name));
    }
}
