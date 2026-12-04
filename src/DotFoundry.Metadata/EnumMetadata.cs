using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using DotFoundry.Globalization;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// The values of an enum type in an environment, either a C# <c>enum</c> (closed set, including <c>[Flags]</c>) or an
/// <see cref="ExtensibleEnum{T}"/> with the values installed extensions add. It is the only thing
/// filters, API, UI, kanban and calendar use to name, list and parse values: never the C# type
/// directly, which does not know what each environment has added.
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

    /// <summary>An <see cref="ExtensibleEnum{T}"/>; otherwise a C# <c>enum</c>.</summary>
    public bool IsExtensible => !ClrType.IsEnum;

    /// <summary>A C# <c>enum</c> with <c>[Flags]</c>: the value combines bits.</summary>
    public bool IsFlags => ClrType.IsEnum && ClrType.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>All named values, by ordinal (including obsolete ones).</summary>
    public IReadOnlyList<EnumValueMetadata> Values { get; }

    /// <summary>The values offered for selection: without the obsolete ones (<see cref="ObsoletedAttribute"/>).</summary>
    public IEnumerable<EnumValueMetadata> Selectable => Values.Where(v => v.Obsolete is null);

    /// <summary>The interfaces each value implements (<see cref="ImplementsAttribute"/>); empty for a C# <c>enum</c>.</summary>
    public IReadOnlyList<EnumInterfaceMetadata> Interfaces { get; }

    /// <summary>The ordinal of a value of the type (the integer of an <c>enum</c>, the <see cref="IExtensibleEnum.Ordinal"/>).</summary>
    public static long OrdinalOf(object value) => value is IExtensibleEnum extensible
        ? extensible.Ordinal
        : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    /// <summary>The named value for that value of the type, or null (an unknown ordinal, a bit combination).</summary>
    public EnumValueMetadata? Find(object? value) => value is null ? null : _byOrdinal.GetValueOrDefault(OrdinalOf(value));

    /// <summary>The named value with that ordinal, or null.</summary>
    public EnumValueMetadata? FindOrdinal(long ordinal) => _byOrdinal.GetValueOrDefault(ordinal);

    /// <summary>
    /// The value of the type for that ordinal: the declared one if it exists; otherwise, for a C# <c>enum</c> the converted
    /// integer, and for an extensible one an unknown value (<see cref="IExtensibleEnum.IsUnknown"/>), always the same instance per ordinal.
    /// </summary>
    public object FromOrdinal(long ordinal)
    {
        if (_byOrdinal.TryGetValue(ordinal, out var known)) return known.Value;
        if (ClrType.IsEnum) return Enum.ToObject(ClrType, ordinal);
        return _unknown.GetOrAdd(ordinal, o => ExtensibleEnums.Unknown(ClrType, checked((int)o)));
    }

    /// <summary>
    /// A value from what a person or a URL writes: the name, the code caption, the caption in the user's language
    /// or the ordinal, case-insensitive. An unnamed ordinal gives the unknown value; text that matches nothing, null.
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

    /// <summary>The name of a value: the declared one, or the ordinal if it has none (an unknown value, unnamed bits).</summary>
    public string NameOf(object value) => Find(value)?.Name ?? OrdinalOf(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>The caption of a value in the user's language, or the ordinal if it has no name.</summary>
    public string CaptionOf(object value) => Find(value)?.Caption ?? OrdinalOf(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>The style of a value (<see cref="StyleAttribute"/>).</summary>
    public FieldStyle StyleOf(object value) => Find(value)?.Style ?? FieldStyle.Standard;

    /// <summary>Whether any value declares a non-standard style (then it renders as a colored badge).</summary>
    public bool HasStyles => Values.Any(v => v.Style != FieldStyle.Standard);

    // C# enums do not change between environments: one per type, while the type is loaded.
    private static readonly ConditionalWeakTable<Type, EnumMetadata> Closed = new();

    /// <summary>
    /// The values of a type without a model: a whole C# <c>enum</c>, or an extensible one with only its own class's values. The
    /// platform uses the model's values (<see cref="FieldMetadata.Enum"/>, <see cref="MetadataModel.Enum"/>), which include additions.
    /// </summary>
    public static EnumMetadata Of(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Closed.GetValue(type, FromEnum);
        if (!ExtensibleEnums.IsExtensible(type)) throw new ArgumentException($"{type.Name} is not an enum.", nameof(type));
        return FromExtensible(type, [(type, null)], out _, out _);
    }

    /// <summary>Whether the type (or its nullable) is an enum: a C# <c>enum</c> or an <see cref="ExtensibleEnum{T}"/>.</summary>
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
    /// An extensible enum with the values of the given classes (its own and the <see cref="ExtendsEnumAttribute"/> ones of the
    /// installed extensions). Fields that cannot be read or are not values go to <paramref name="problems"/>; repeated ordinals
    /// and names to <paramref name="duplicates"/>: the compiler turns them into errors.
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

/// <summary>A named enum value.</summary>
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
    /// <summary>The caption in the user's language, translated with the catalog of the value's declarer.</summary>
    public string Caption => Translations.Of(Assembly, SourceCaption);
}

/// <summary>An interface the values of an extensible enum implement (<see cref="ImplementsAttribute"/>).</summary>
public sealed record EnumInterfaceMetadata(Type Interface, Type? Default, Type? UnknownValue);
