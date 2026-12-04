using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Cómo guarda EF Core un <see cref="ExtensibleEnum{T}"/> (13/11/2026): el ordinal en una columna <c>integer</c>, y al leer, el
/// valor del entorno con ese ordinal (también los que añaden sus extensiones) o uno desconocido si su extensión ya no está.
/// </summary>
internal static class ExtensibleEnumConversion
{
    private static readonly ConditionalWeakTable<EnumMetadata, ValueConverter> Converters = new();

    /// <summary>El conversor de los valores de un entorno; uno por <see cref="EnumMetadata"/>.</summary>
    public static ValueConverter For(EnumMetadata values)
        => Converters.GetValue(values, v => (ValueConverter)Activator.CreateInstance(typeof(ModelConverter<>).MakeGenericType(v.ClrType), v)!);

    /// <summary>El conversor por convención (sin modelo): hace del tipo una columna y no una entidad relacionada.</summary>
    public static Type ConventionConverter(Type enumType) => typeof(TypeConverter<>).MakeGenericType(enumType);

    private sealed class ModelConverter<T>(EnumMetadata values) : ValueConverter<T, int>(v => v.Ordinal, o => (T)values.FromOrdinal(o))
        where T : ExtensibleEnum<T>;

    private sealed class TypeConverter<T>() : ValueConverter<T, int>(v => v.Ordinal, o => (T)EnumMetadata.Of(typeof(T)).FromOrdinal(o))
        where T : ExtensibleEnum<T>;
}
