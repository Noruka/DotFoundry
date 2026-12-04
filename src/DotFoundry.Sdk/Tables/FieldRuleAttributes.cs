namespace DotFoundry.Tables;

// Propiedades de campo (NotBlank, MinValue, MaxValue, DecimalPlaces, BlankZero; 12/11/2026).
// Junto con [MaxLength] (de DataAnnotations) son reglas de la tabla: se comprueban al validar el campo en la ficha, la
// lista editable y la API, y al guardar desde cualquier camino, también el código de una extensión. Ver docs/datos.md,
// «Propiedades de campo».

/// <summary>
/// El texto no puede quedar vacío (ni solo espacios). Solo en campos de texto (Shiruka,
/// 12/11/2026): en un número el 0 es su valor por defecto, no un vacío. En otro tipo es el error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class NotBlankAttribute : Attribute;

/// <summary>
/// Un secreto (03/12/2026, auditoría S-07): una contraseña, un token o una clave de un servicio externo. En la base de datos
/// va cifrado con las claves de Data Protection de la instancia; el registro de cambios lo anota como <c>***</c>, la API y
/// Excel no lo leen ni lo escriben y la interfaz lo edita como contraseña sin enseñarlo. Solo en un campo de texto
/// guardado; en otro, el error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SecretAttribute : Attribute;

/// <summary>
/// El valor mínimo del campo. En números y fechas. Un <c>decimal</c> exacto o una fecha van como
/// texto en formato invariante (<c>"0.01"</c>, <c>"2020-01-01"</c>): C# no admite esos tipos en un atributo. Un valor que
/// no encaja con el tipo del campo es el error <c>DF0131</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MinValueAttribute : Attribute
{
    public MinValueAttribute(long value) => Value = value;
    public MinValueAttribute(double value) => Value = value;
    public MinValueAttribute(string value) => Value = value;

    /// <summary>El valor tal como se declaró: <c>long</c>, <c>double</c> o texto invariante.</summary>
    public object Value { get; }
}

/// <summary>El valor máximo del campo. Mismas reglas que <see cref="MinValueAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MaxValueAttribute : Attribute
{
    public MaxValueAttribute(long value) => Value = value;
    public MaxValueAttribute(double value) => Value = value;
    public MaxValueAttribute(string value) => Value = value;

    /// <summary>El valor tal como se declaró: <c>long</c>, <c>double</c> o texto invariante.</summary>
    public object Value { get; }
}

/// <summary>
/// Decimales de un <c>decimal</c> o <c>double</c>: al validar o guardar el valor
/// se redondea a <paramref name="max"/> decimales (sin aviso; Shiruka, 12/11/2026) y la UI lo muestra con al menos
/// <paramref name="min"/>. En otro tipo, con <c>min</c> mayor que <c>max</c> o con más de 18, es el error <c>DF0132</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class DecimalPlacesAttribute(int min, int max) : Attribute
{
    public int Min { get; } = min;
    public int Max { get; } = max;
}

/// <summary>
/// La UI muestra vacío un 0 (lista, ficha de solo lectura, FactBox, cabecera de FastTab). El
/// valor sigue siendo 0 en la tabla y en la API. Solo en campos numéricos; en otro tipo es el error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BlankZeroAttribute : Attribute;
