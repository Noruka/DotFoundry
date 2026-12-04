using System.Collections.Concurrent;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Extensibility;

/// <summary>The values of a model's extensible enums (the SDK's <see cref="IEnumValues"/>).</summary>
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
/// Per-value implementations (<see cref="IEnumImplementations"/>): the value's class, the <c>Default</c> or, for an unknown
/// ordinal, the <c>UnknownValue</c> of <see cref="ImplementsAttribute"/>, created with the current execution's services.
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

    /// <summary>The class implementing <paramref name="contract"/> for that value, or an error stating what is missing.</summary>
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
