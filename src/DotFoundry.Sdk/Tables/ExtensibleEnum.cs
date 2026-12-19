using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// What every value of an extensible enum (<see cref="ExtensibleEnum{T}"/>) has in common, without the type: what the
/// platform needs to store it, display it and filter by it.
/// </summary>
public interface IExtensibleEnum
{
    /// <summary>The number stored in the database.</summary>
    int Ordinal { get; }

    /// <summary>The value's name (that of the field declaring it): the one used in filters, addresses and the API.</summary>
    string Name { get; }

    /// <summary>The caption in the user's language: its <c>[Caption]</c> or the name split into words.</summary>
    string Caption { get; }

    /// <summary>The caption in code, in English (the translation key).</summary>
    string SourceCaption { get; }

    /// <summary>The color it is rendered with as a badge (<see cref="StyleAttribute"/>).</summary>
    FieldStyle Style { get; }

    /// <summary>
    /// A stored ordinal whose value is not in the environment (the extension that added it is no longer installed). Its
    /// name and caption are the number.
    /// </summary>
    bool IsUnknown { get; }

    /// <summary>The <c>public static readonly</c> field that declares the value, or null if it is unknown.</summary>
    FieldInfo? Field { get; }
}

/// <summary>
/// Enum that other extensions can extend with their own values. It is declared as a sealed class with its values in
/// <c>public static readonly</c> fields:
/// <code>
/// public sealed class ShipmentMethod : ExtensibleEnum&lt;ShipmentMethod&gt;
/// {
///     [Caption("Pickup")] public static readonly ShipmentMethod Pickup = Value(0);
///     [Caption("Courier"), Style(FieldStyle.Favorable)] public static readonly ShipmentMethod Courier = Value(1);
/// }
/// </code>
/// Another extension adds values in a static class with <see cref="ExtendsEnumAttribute"/>. The database stores the
/// ordinal (<c>integer</c>); a field of this type is mandatory unless declared nullable (<c>ShipmentMethod?</c>).
/// Each value is a single instance, so <c>==</c> compares values. The values an environment has (the type's plus those
/// of its installed extensions) come from <see cref="IEnumValues"/>; per-value behavior, from
/// <see cref="IEnumImplementations"/>.
/// </summary>
public abstract class ExtensibleEnum<T> : IExtensibleEnum, IEquatable<T>, IComparable<T>, IComparable
    where T : ExtensibleEnum<T>
{
    private Assembly? _declaringAssembly;
    private FieldInfo? _field;
    private bool _resolved;

    public int Ordinal { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public bool IsUnknown { get; private set; }

    /// <summary>
    /// Declares a value with that ordinal; the name is that of the field receiving it. Only counts in a
    /// <c>public static readonly</c> field of the class itself or of an <see cref="ExtendsEnumAttribute"/> class.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Value(int ordinal, [CallerMemberName] string name = "")
        => Create(ordinal, name, Assembly.GetCallingAssembly(), unknown: false);

    internal static T Create(int ordinal, string name, Assembly? declaringAssembly, bool unknown)
    {
        var value = (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
        value.Ordinal = ordinal;
        value.Name = name;
        value._declaringAssembly = declaringAssembly;
        value.IsUnknown = unknown;
        value._resolved = unknown;
        return value;
    }

    public FieldInfo? Field
    {
        get
        {
            if (!_resolved)
            {
                _field = ExtensibleEnums.FindField(typeof(T), _declaringAssembly, Name, this);
                _resolved = true;
            }
            return _field;
        }
    }

    public string SourceCaption => Field?.GetCustomAttribute<CaptionAttribute>()?.Key ?? (IsUnknown ? Name : ExtensibleEnums.Words(Name));

    public string Caption => IsUnknown ? Name : Translations.Of(Field?.DeclaringType?.Assembly, SourceCaption);

    public FieldStyle Style => Field?.GetCustomAttribute<StyleAttribute>()?.Style ?? FieldStyle.Standard;

    public override string ToString() => Name;

    public bool Equals(T? other) => other is not null && other.Ordinal == Ordinal;

    public override bool Equals(object? obj) => obj is T other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(typeof(T), Ordinal);

    public int CompareTo(T? other) => other is null ? 1 : Ordinal.CompareTo(other.Ordinal);

    int IComparable.CompareTo(object? obj) => obj is T other ? CompareTo(other) : 1;
}

/// <summary>Platform utilities for extensible enums, without knowing the type at compile time.</summary>
public static class ExtensibleEnums
{
    /// <summary>Whether the type is an extensible enum (derives from <see cref="ExtensibleEnum{T}"/>).</summary>
    public static bool IsExtensible(Type type) => ExtensibleBase(type) is not null;

    /// <summary>The <c>ExtensibleEnum&lt;T&gt;</c> class it derives from, or null.</summary>
    public static Type? ExtensibleBase(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(ExtensibleEnum<>))
                return current;
        return null;
    }

    /// <summary>
    /// The unknown value for that ordinal: the one a row has when its extension is no longer installed. Created by the
    /// platform; an extension does not need it.
    /// </summary>
    public static IExtensibleEnum Unknown(Type enumType, int ordinal)
    {
        var create = ExtensibleBase(enumType)?.GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new ArgumentException($"{enumType.Name} is not an extensible enum.", nameof(enumType));
        return (IExtensibleEnum)create.Invoke(null, [ordinal, ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture), null, true])!;
    }

    /// <summary>The type's <c>public static readonly</c> fields that declare values (excluding other classes').</summary>
    public static IEnumerable<FieldInfo> DeclaredFields(Type declaringType, Type enumType)
        => declaringType.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(f => f.FieldType == enumType && f.IsInitOnly);

    internal static FieldInfo? FindField(Type enumType, Assembly? assembly, string name, object value)
    {
        IEnumerable<Type> owners = [enumType];
        if (assembly is not null)
            owners = owners.Concat(SafeTypes(assembly).Where(t => t.GetCustomAttribute<ExtendsEnumAttribute>()?.EnumType == enumType));
        foreach (var owner in owners)
        {
            var field = owner.GetField(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (field is not null && field.FieldType == enumType && ReferenceEquals(field.GetValue(null), value))
                return field;
        }
        return null;
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); }
    }

    /// <summary>The name split into words ("GovernmentBody" → "Government Body"), the default caption.</summary>
    public static string Words(string name)
    {
        var words = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                words.Append(' ');
            words.Append(name[i]);
        }
        return words.ToString();
    }
}

/// <summary>
/// Static class that adds values to an extensible enum of another extension. Each value is a
/// <c>public static readonly</c> field of the extended type:
/// <code>
/// [ExtendsEnum&lt;ShipmentMethod&gt;]
/// public static class FabrikamShipment
/// {
///     [Caption("Drone")] public static readonly ShipmentMethod Drone = ShipmentMethod.Value(50000);
/// }
/// </code>
/// The ordinal cannot repeat that of another value of the enum or of another installed extension (DF0171).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public abstract class ExtendsEnumAttribute : Attribute
{
    private protected ExtendsEnumAttribute(Type enumType) => EnumType = enumType;

    public Type EnumType { get; }
}

/// <summary>Adds values to the extensible enum <typeparamref name="TEnum"/>.</summary>
public sealed class ExtendsEnumAttribute<TEnum> : ExtendsEnumAttribute
{
    public ExtendsEnumAttribute() : base(typeof(TEnum)) { }
}

/// <summary>
/// Interface that each value of the extensible enum implements. <see cref="Default"/> is the implementation for values
/// that do not specify their own; <see cref="UnknownValue"/>, the one for a stored ordinal whose extension is no longer
/// installed (without it, requesting it throws).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public abstract class ImplementsAttribute : Attribute
{
    private protected ImplementsAttribute(Type interfaceType) => InterfaceType = interfaceType;

    public Type InterfaceType { get; }

    public Type? Default { get; init; }

    public Type? UnknownValue { get; init; }
}

/// <summary>Each value of the enum implements <typeparamref name="TInterface"/>.</summary>
public sealed class ImplementsAttribute<TInterface> : ImplementsAttribute
{
    public ImplementsAttribute() : base(typeof(TInterface)) { }
}

/// <summary>
/// The class that implements, for this value, an interface the enum declares with <see cref="ImplementsAttribute"/>. If
/// the enum declares several, repeat it once per interface (or use a class that implements several).
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public abstract class ImplementationAttribute : Attribute
{
    private protected ImplementationAttribute(Type implementationType) => ImplementationType = implementationType;

    public Type ImplementationType { get; }
}

/// <summary>For this value, <typeparamref name="TImplementation"/> implements an interface the enum declares.</summary>
public sealed class ImplementationAttribute<TImplementation> : ImplementationAttribute
{
    public ImplementationAttribute() : base(typeof(TImplementation)) { }
}

/// <summary>
/// The extensible enum values in the current environment: the type's plus those added by its installed extensions.
/// Resolved through the constructor or as an action parameter.
/// </summary>
public interface IEnumValues
{
    /// <summary>All values, by ordinal.</summary>
    IReadOnlyList<T> All<T>() where T : ExtensibleEnum<T>;

    /// <summary>A value by its name, caption or ordinal, case-insensitive.</summary>
    bool TryParse<T>(string text, out T value) where T : ExtensibleEnum<T>;

    /// <summary>The value for that ordinal; if it is not in the environment, an unknown one (<see cref="IExtensibleEnum.IsUnknown"/>).</summary>
    T FromOrdinal<T>(int ordinal) where T : ExtensibleEnum<T>;
}

/// <summary>The per-value implementations of extensible enums (<see cref="ImplementsAttribute"/>).</summary>
public interface IEnumImplementations
{
    /// <summary>
    /// The interface implementation for that value: its own, the <see cref="ImplementsAttribute.Default"/> or, if the
    /// value is unknown, the <see cref="ImplementsAttribute.UnknownValue"/>. Created by resolving its constructor through
    /// dependency injection.
    /// </summary>
    TInterface Get<TInterface>(IExtensibleEnum value) where TInterface : class;
}
