using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Tables;

/// <summary>
/// Lo común de todo valor de un enumerado extensible (<see cref="ExtensibleEnum{T}"/>), sin el tipo: lo que la plataforma
/// necesita para guardarlo, mostrarlo y filtrar por él.
/// </summary>
public interface IExtensibleEnum
{
    /// <summary>El número que se guarda en la base de datos.</summary>
    int Ordinal { get; }

    /// <summary>El nombre del valor (el del campo que lo declara): el que viaja en filtros, direcciones y la API.</summary>
    string Name { get; }

    /// <summary>El caption en el idioma del usuario: su <c>[Caption]</c> o el nombre separado en palabras.</summary>
    string Caption { get; }

    /// <summary>El caption del código, en inglés (la clave de las traducciones).</summary>
    string SourceCaption { get; }

    /// <summary>El color con el que se pinta como insignia (<see cref="StyleAttribute"/>).</summary>
    FieldStyle Style { get; }

    /// <summary>
    /// Un ordinal guardado cuyo valor no está en el entorno (la extensión que lo añadía ya no está instalada). Su nombre y su
    /// caption son el número.
    /// </summary>
    bool IsUnknown { get; }

    /// <summary>El campo <c>public static readonly</c> que declara el valor, o null si es desconocido.</summary>
    FieldInfo? Field { get; }
}

/// <summary>
/// Enumerado que otras extensiones pueden ampliar con sus propios valores
/// (Shiruka, 13/11/2026). Se declara como una clase sellada con sus valores en campos
/// <c>public static readonly</c>:
/// <code>
/// public sealed class ShipmentMethod : ExtensibleEnum&lt;ShipmentMethod&gt;
/// {
///     [Caption("Pickup")] public static readonly ShipmentMethod Pickup = Value(0);
///     [Caption("Courier"), Style(FieldStyle.Favorable)] public static readonly ShipmentMethod Courier = Value(1);
/// }
/// </code>
/// Otra extensión añade valores en una clase estática con <see cref="ExtendsEnumAttribute"/>. En la base de datos se guarda
/// el ordinal (<c>integer</c>); un campo de este tipo es obligatorio salvo que se declare anulable (<c>ShipmentMethod?</c>).
/// Cada valor es una única instancia, así que <c>==</c> compara valores. Los valores que tiene un entorno (los del tipo
/// más los de sus extensiones instaladas) los da <see cref="IEnumValues"/>; el comportamiento por valor, <see cref="IEnumImplementations"/>.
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
    /// Declara un valor con ese ordinal; el nombre es el del campo que lo recibe. Solo cuenta en un campo
    /// <c>public static readonly</c> de la propia clase o de una clase <see cref="ExtendsEnumAttribute"/>.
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

/// <summary>Utilidades de la plataforma sobre los enumerados extensibles, sin conocer el tipo en tiempo de compilación.</summary>
public static class ExtensibleEnums
{
    /// <summary>Si el tipo es un enumerado extensible (deriva de <see cref="ExtensibleEnum{T}"/>).</summary>
    public static bool IsExtensible(Type type) => ExtensibleBase(type) is not null;

    /// <summary>La clase <c>ExtensibleEnum&lt;T&gt;</c> de la que deriva, o null.</summary>
    public static Type? ExtensibleBase(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(ExtensibleEnum<>))
                return current;
        return null;
    }

    /// <summary>
    /// El valor desconocido de ese ordinal: el que tiene una fila cuya extensión ya no está instalada. Lo crea la plataforma;
    /// una extensión no lo necesita.
    /// </summary>
    public static IExtensibleEnum Unknown(Type enumType, int ordinal)
    {
        var create = ExtensibleBase(enumType)?.GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new ArgumentException($"{enumType.Name} is not an extensible enum.", nameof(enumType));
        return (IExtensibleEnum)create.Invoke(null, [ordinal, ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture), null, true])!;
    }

    /// <summary>Los campos <c>public static readonly</c> del tipo que declaran valores (sin los de otras clases).</summary>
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

    /// <summary>El nombre separado en palabras («GovernmentBody» → «Government Body»), el caption por defecto.</summary>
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
/// Clase estática que añade valores a un enumerado extensible de otra extensión.
/// Cada valor es un campo <c>public static readonly</c> del tipo extendido:
/// <code>
/// [ExtendsEnum(typeof(ShipmentMethod))]
/// public static class FabrikamShipment
/// {
///     [Caption("Drone")] public static readonly ShipmentMethod Drone = ShipmentMethod.Value(50000);
/// }
/// </code>
/// El ordinal no puede repetir el de otro valor del enumerado ni el de otra extensión instalada (DF0171).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExtendsEnumAttribute(Type enumType) : Attribute
{
    public Type EnumType { get; } = enumType;
}

/// <summary>
/// Interfaz que implementa cada valor del enumerado extensible.
/// <see cref="Default"/> es la implementación de los valores que no indican la suya; <see cref="UnknownValue"/>, la de un
/// ordinal guardado cuya extensión ya no está instalada (sin ella, pedirla da error).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ImplementsAttribute(Type interfaceType) : Attribute
{
    public Type InterfaceType { get; } = interfaceType;

    public Type? Default { get; init; }

    public Type? UnknownValue { get; init; }
}

/// <summary>
/// La clase que implementa, para este valor, una interfaz que el enumerado declara con <see cref="ImplementsAttribute"/>. Si
/// el enumerado declara varias, se repite una por interfaz (o una clase que implemente varias).
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
public sealed class ImplementationAttribute(Type implementationType) : Attribute
{
    public Type ImplementationType { get; } = implementationType;
}

/// <summary>
/// Los valores de los enumerados extensibles en el entorno en curso: los del tipo más los que añaden sus extensiones
/// instaladas. Se pide por constructor o como parámetro de una acción.
/// </summary>
public interface IEnumValues
{
    /// <summary>Todos los valores, por ordinal.</summary>
    IReadOnlyList<T> All<T>() where T : ExtensibleEnum<T>;

    /// <summary>Un valor por su nombre, su caption o su ordinal, sin distinguir mayúsculas.</summary>
    bool TryParse<T>(string text, out T value) where T : ExtensibleEnum<T>;

    /// <summary>El valor de ese ordinal; si no está en el entorno, uno desconocido (<see cref="IExtensibleEnum.IsUnknown"/>).</summary>
    T FromOrdinal<T>(int ordinal) where T : ExtensibleEnum<T>;
}

/// <summary>Las implementaciones por valor de los enumerados extensibles (<see cref="ImplementsAttribute"/>).</summary>
public interface IEnumImplementations
{
    /// <summary>
    /// La implementación de la interfaz para ese valor: la suya, la <see cref="ImplementsAttribute.Default"/> o, si el valor
    /// es desconocido, la <see cref="ImplementsAttribute.UnknownValue"/>. Se crea resolviendo su constructor por inyección.
    /// </summary>
    TInterface Get<TInterface>(IExtensibleEnum value) where TInterface : class;
}
