namespace DotFoundry.Tables;

// Field properties (NotBlank, MinValue, MaxValue, DecimalPlaces, BlankZero). Together with [MaxLength] (from
// DataAnnotations) they are table rules: they are checked when validating the field on the card, the editable list and
// the API, and when saving through any path, including an extension's code. See docs/datos.md, "Propiedades de campo".

/// <summary>
/// The text cannot be left empty (or whitespace only). Text fields only: in a number, 0 is its default value, not an
/// empty one. On another type it is error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class NotBlankAttribute : Attribute;

/// <summary>
/// A secret: a password, a token or an external service key. In the database it is encrypted with the instance's Data
/// Protection keys; the change log records it as <c>***</c>, the API and Excel neither read nor write it, and the UI
/// edits it as a password without showing it. Only on a stored text field; otherwise, error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SecretAttribute : Attribute;

/// <summary>
/// The field's minimum value. For numbers and dates. An exact <c>decimal</c> or a date is given as text in invariant
/// format (<c>"0.01"</c>, <c>"2020-01-01"</c>) because C# does not allow those types in an attribute. A value that does
/// not fit the field's type is error <c>DF0131</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MinValueAttribute : Attribute
{
    public MinValueAttribute(long value) => Value = value;
    public MinValueAttribute(double value) => Value = value;
    public MinValueAttribute(string value) => Value = value;

    /// <summary>The value as declared: <c>long</c>, <c>double</c> or invariant text.</summary>
    public object Value { get; }
}

/// <summary>The field's maximum value. Same rules as <see cref="MinValueAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MaxValueAttribute : Attribute
{
    public MaxValueAttribute(long value) => Value = value;
    public MaxValueAttribute(double value) => Value = value;
    public MaxValueAttribute(string value) => Value = value;

    /// <summary>The value as declared: <c>long</c>, <c>double</c> or invariant text.</summary>
    public object Value { get; }
}

/// <summary>
/// Decimal places of a <c>decimal</c> or <c>double</c>: on validation or save the value is rounded to
/// <paramref name="max"/> places (silently) and the UI shows it with at least <paramref name="min"/>. On another type,
/// with <c>min</c> greater than <c>max</c> or with more than 18, it is error <c>DF0132</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class DecimalPlacesAttribute(int min, int max) : Attribute
{
    public int Min { get; } = min;
    public int Max { get; } = max;
}

/// <summary>
/// The UI shows a 0 as empty (list, read-only card, FactBox, FastTab header). The value is still 0 in the table and the
/// API. Numeric fields only; on another type it is error <c>DF0133</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BlankZeroAttribute : Attribute;
