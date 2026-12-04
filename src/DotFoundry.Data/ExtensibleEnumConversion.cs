using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// How EF Core stores an <see cref="ExtensibleEnum{T}"/>: the ordinal in an <c>integer</c> column; on read, the
/// environment value with that ordinal (including values its extensions add), or an unknown one if its extension is gone.
/// </summary>
internal static class ExtensibleEnumConversion
{
    private static readonly ConditionalWeakTable<EnumMetadata, ValueConverter> Converters = new();

    /// <summary>The converter for an environment's values; one per <see cref="EnumMetadata"/>.</summary>
    public static ValueConverter For(EnumMetadata values)
        => Converters.GetValue(values, v => (ValueConverter)Activator.CreateInstance(typeof(ModelConverter<>).MakeGenericType(v.ClrType), v)!);

    /// <summary>The convention converter (no model): makes the type a column rather than a related entity.</summary>
    public static Type ConventionConverter(Type enumType) => typeof(TypeConverter<>).MakeGenericType(enumType);

    private sealed class ModelConverter<T>(EnumMetadata values) : ValueConverter<T, int>(v => v.Ordinal, o => (T)values.FromOrdinal(o))
        where T : ExtensibleEnum<T>;

    private sealed class TypeConverter<T>() : ValueConverter<T, int>(v => v.Ordinal, o => (T)EnumMetadata.Of(typeof(T)).FromOrdinal(o))
        where T : ExtensibleEnum<T>;
}
