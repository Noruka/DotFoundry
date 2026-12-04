using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Los valores de un tipo enumerado en un entorno, sea un <c>enum</c> de C# (conjunto cerrado, también <c>[Flags]</c>) o un
/// <see cref="ExtensibleEnum{T}"/> con los valores que le añaden las extensiones instaladas (Shiruka, 13/11/2026). Es lo
/// único que consultan filtros, API, interfaz, kanban y calendario para nombrar, listar y leer valores: nunca el tipo de C#
/// directamente, que no sabe qué ha añadido cada entorno.
/// </summary>
public sealed class EnumMetadata
{
    private readonly Dictionary<long, EnumValueMetadata> _byOrdinal;
    private readonly ConcurrentDictionary<long, object> _unknown = new();

    internal EnumMetadata(Type clrType, IReadOnlyList<EnumValueMetadata> values, IReadOnlyList<EnumInterfaceMetadata> interfaces)
    {
        ClrType = clrType;
        Values = [.. values.OrderBy(v => v.Ordinal)];
        Interfaces = interfaces;
        _byOrdinal = Values.GroupBy(v => v.Ordinal).ToDictionary(g => g.Key, g => g.First());
    }

    public Type ClrType { get; }

    /// <summary>Un <see cref="ExtensibleEnum{T}"/>; si no, un <c>enum</c> de C#.</summary>
    public bool IsExtensible => !ClrType.IsEnum;

    /// <summary>Un <c>enum</c> de C# con <c>[Flags]</c>: el valor combina bits.</summary>
    public bool IsFlags => ClrType.IsEnum && ClrType.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Todos los valores con nombre, por ordinal (también los obsoletos).</summary>
    public IReadOnlyList<EnumValueMetadata> Values { get; }

    /// <summary>Los que se ofrecen al elegir: sin los obsoletos (<see cref="ObsoletedAttribute"/>).</summary>
    public IEnumerable<EnumValueMetadata> Selectable => Values.Where(v => v.Obsolete is null);

    /// <summary>Las interfaces que implementa cada valor (<see cref="ImplementsAttribute"/>); vacío en un <c>enum</c> de C#.</summary>
    public IReadOnlyList<EnumInterfaceMetadata> Interfaces { get; }

    /// <summary>El ordinal de un valor del tipo (el entero de un <c>enum</c>, el <see cref="IExtensibleEnum.Ordinal"/>).</summary>
    public static long OrdinalOf(object value) => value is IExtensibleEnum extensible
        ? extensible.Ordinal
        : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    /// <summary>El valor con nombre que corresponde a ese valor del tipo, o null (un ordinal desconocido, una combinación de bits).</summary>
    public EnumValueMetadata? Find(object? value) => value is null ? null : _byOrdinal.GetValueOrDefault(OrdinalOf(value));

    /// <summary>El valor con nombre de ese ordinal, o null.</summary>
    public EnumValueMetadata? FindOrdinal(long ordinal) => _byOrdinal.GetValueOrDefault(ordinal);

    /// <summary>
    /// El valor del tipo para ese ordinal: el declarado si existe; si no, en un <c>enum</c> de C# el entero convertido y en un
    /// extensible un valor desconocido (<see cref="IExtensibleEnum.IsUnknown"/>), siempre la misma instancia por ordinal.
    /// </summary>
    public object FromOrdinal(long ordinal)
    {
        if (_byOrdinal.TryGetValue(ordinal, out var known)) return known.Value;
        if (ClrType.IsEnum) return Enum.ToObject(ClrType, ordinal);
        return _unknown.GetOrAdd(ordinal, o => ExtensibleEnums.Unknown(ClrType, checked((int)o)));
    }

    /// <summary>
    /// Un valor por lo que escribe una persona o una dirección: el nombre, el caption del código, el del idioma del usuario
    /// o el ordinal, sin distinguir mayúsculas. Un ordinal sin nombre da el valor desconocido; un texto que no es nada, null.
    /// </summary>
    public object? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        foreach (var value in Values)
            if (value.Name.Equals(text, StringComparison.OrdinalIgnoreCase) || value.SourceCaption.Equals(text, StringComparison.OrdinalIgnoreCase)
                || value.Caption.Equals(text, StringComparison.OrdinalIgnoreCase))
                return value.Value;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ordinal) && (IsExtensible || IsFlags || _byOrdinal.ContainsKey(ordinal)))
            return FromOrdinal(ordinal);
        return null;
    }

    /// <summary>El nombre de un valor: el declarado, o el ordinal si no tiene (un valor desconocido, unos bits sin nombre).</summary>
    public string NameOf(object value) => Find(value)?.Name ?? OrdinalOf(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>El caption de un valor en el idioma del usuario, o el ordinal si no tiene nombre.</summary>
    public string CaptionOf(object value) => Find(value)?.Caption ?? OrdinalOf(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>El estilo de un valor (<see cref="StyleAttribute"/>).</summary>
    public FieldStyle StyleOf(object value) => Find(value)?.Style ?? FieldStyle.Standard;

    /// <summary>Si algún valor declara un estilo distinto del estándar (entonces se pinta como insignia de color).</summary>
    public bool HasStyles => Values.Any(v => v.Style != FieldStyle.Standard);

    // Los enum de C# no cambian entre entornos: uno por tipo, mientras el tipo esté cargado.
    private static readonly ConditionalWeakTable<Type, EnumMetadata> Closed = new();

    /// <summary>
    /// Los valores de un tipo sin modelo: un <c>enum</c> de C# entero, o un extensible con solo los valores de su clase. La
    /// plataforma usa los del modelo (<see cref="FieldMetadata.Enum"/>, <see cref="MetadataModel.Enum"/>), que llevan los añadidos.
    /// </summary>
    public static EnumMetadata Of(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Closed.GetValue(type, FromEnum);
        if (!ExtensibleEnums.IsExtensible(type)) throw new ArgumentException($"{type.Name} is not an enum.", nameof(type));
        return FromExtensible(type, [(type, null)], out _, out _);
    }

    /// <summary>Si el tipo (o su anulable) es un enumerado: un <c>enum</c> de C# o un <see cref="ExtensibleEnum{T}"/>.</summary>
    public static bool IsEnum(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || ExtensibleEnums.IsExtensible(type);
    }

    private static EnumMetadata FromEnum(Type type)
    {
        var values = Enum.GetNames(type).Select(name =>
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static)!;
            var value = field.GetValue(null)!;
            return new EnumValueMetadata(value, OrdinalOf(value), name, field.GetCustomAttribute<CaptionAttribute>()?.Key ?? ExtensibleEnums.Words(name),
                field.GetCustomAttribute<StyleAttribute>()?.Style ?? FieldStyle.Standard, field.GetCustomAttribute<ObsoletedAttribute>()?.State, null, type.Assembly,
                new Dictionary<Type, Type>(), field);
        }).ToList();
        return new EnumMetadata(type, values, []);
    }

    /// <summary>
    /// Un extensible con los valores de las clases dadas (la suya y las <see cref="ExtendsEnumAttribute"/> de las extensiones
    /// instaladas). Los campos que no se pueden leer o no son valores van a <paramref name="problems"/>; los ordinales y nombres
    /// repetidos, a <paramref name="duplicates"/>: el compilador los convierte en errores.
    /// </summary>
    internal static EnumMetadata FromExtensible(Type type, IEnumerable<(Type Declarer, ExtensionMetadata? Extension)> declarers,
        out List<(FieldInfo Field, string Problem)> problems, out List<(EnumValueMetadata Value, EnumValueMetadata Other)> duplicates)
    {
        problems = [];
        duplicates = [];
        var values = new List<EnumValueMetadata>();
        var interfaces = type.GetCustomAttributes<ImplementsAttribute>()
            .Select(i => new EnumInterfaceMetadata(i.InterfaceType, i.Default, i.UnknownValue)).ToList();
        foreach (var (declarer, extension) in declarers)
        {
            foreach (var field in declarer.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(f => f.FieldType == type))
            {
                if (!field.IsPublic || !field.IsInitOnly)
                {
                    problems.Add((field, "must be public static readonly"));
                    continue;
                }
                object? raw;
                try { raw = field.GetValue(null); }
                catch (Exception e) { problems.Add((field, $"could not be read: {e.GetBaseException().Message}")); continue; }
                if (raw is not IExtensibleEnum value)
                {
                    problems.Add((field, "is null; assign it Value(ordinal)"));
                    continue;
                }
                if (value.Name != field.Name)
                {
                    problems.Add((field, value.Name.Length == 0 || values.Any(v => ReferenceEquals(v.Value, value))
                        ? "reuses another value; give each field its own Value(ordinal)"
                        : $"was created as '{value.Name}'; assign Value(ordinal) directly to the field so it takes the field's name"));
                    continue;
                }
                var implementations = new Dictionary<Type, Type>();
                foreach (var implementation in field.GetCustomAttributes<ImplementationAttribute>())
                    foreach (var contract in interfaces.Where(i => i.Interface.IsAssignableFrom(implementation.ImplementationType)))
                        implementations.TryAdd(contract.Interface, implementation.ImplementationType);
                var metadata = new EnumValueMetadata(value, value.Ordinal, value.Name, value.SourceCaption, value.Style, field.GetCustomAttribute<ObsoletedAttribute>()?.State,
                    extension, declarer.Assembly, implementations, field);
                if (values.FirstOrDefault(v => v.Ordinal == metadata.Ordinal || v.Name.Equals(metadata.Name, StringComparison.OrdinalIgnoreCase)) is { } other)
                {
                    duplicates.Add((metadata, other));
                    continue;
                }
                values.Add(metadata);
            }
        }
        return new EnumMetadata(type, values, interfaces);
    }
}

/// <summary>Un valor con nombre de un enumerado.</summary>
public sealed record EnumValueMetadata(
    object Value,
    long Ordinal,
    string Name,
    string SourceCaption,
    FieldStyle Style,
    ObsoleteState? Obsolete,
    ExtensionMetadata? Extension,
    Assembly Assembly,
    IReadOnlyDictionary<Type, Type> Implementations,
    FieldInfo? Field)
{
    /// <summary>El caption en el idioma del usuario, traducido con el catálogo de quien declara el valor.</summary>
    public string Caption => Translations.Of(Assembly, SourceCaption);
}

/// <summary>Una interfaz que implementan los valores de un enumerado extensible (<see cref="ImplementsAttribute"/>).</summary>
public sealed record EnumInterfaceMetadata(Type Interface, Type? Default, Type? UnknownValue);
