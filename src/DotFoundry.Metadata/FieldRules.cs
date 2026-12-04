using System.Globalization;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Metadata;

/// <summary>
/// The table's field properties: <c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c> and
/// <c>[DecimalPlaces]</c> rounding. This is the single place for the rule: field validation uses it
/// (<c>EventDispatcher.ValidateAsync</c>: card, editable list, API), as do the save (<c>EntityHooksInterceptor</c>, also
/// from code) and virtual tables (<c>TableService</c>). The messages are the same on all those paths.
/// </summary>
public static class FieldRules
{
    /// <summary>Whether the field has any rule to check or value to normalize.</summary>
    public static bool HasRules(FieldMetadata field)
        => field.MaxLength is not null || field.NotBlank || field.MinValue is not null || field.MaxValue is not null || field.DecimalPlaces is not null;

    /// <summary>
    /// The value that is stored: rounded to the field's maximum decimal places if it declares them (silently).
    /// Any other value passes through unchanged.
    /// </summary>
    public static object? Normalize(FieldMetadata field, object? value) => (field.DecimalPlaces, value) switch
    {
        ({ } places, decimal number) => Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        ({ } places, double number) => Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        ({ } places, float number) => (float)Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        _ => value,
    };

    /// <summary>The error message if the (already normalized) value breaks a field rule, or null if it satisfies them.</summary>
    public static string? Check(FieldMetadata field, object? value)
    {
        if (value is string text)
        {
            if (field.MaxLength is { } max && text.Length > max)
                return T("The length of the string is {0}, but it must be less than or equal to {1} characters. Value: {2}", text.Length, max, text);
        }
        if (field.NotBlank && string.IsNullOrWhiteSpace(value as string))
            return T("{0} must have a value.", field.Caption);
        if (value is IComparable comparable && value is not string)
        {
            if (field.MinValue is { } min && SameType(min, value) && comparable.CompareTo(min) < 0)
                return T("The value {0} is too small. The minimum value allowed is {1}.", Show(value), Show(min));
            if (field.MaxValue is { } maxValue && SameType(maxValue, value) && comparable.CompareTo(maxValue) > 0)
                return T("The value {0} is too large. The maximum value allowed is {1}.", Show(value), Show(maxValue));
        }
        return null;
    }

    /// <summary>
    /// Normalizes and checks: the value to store, or <see cref="FieldValidationException"/> on the field (with its
    /// <see cref="FieldMetadata.Key"/>, so the UI shows it next to the field).
    /// </summary>
    public static object? Apply(FieldMetadata field, object? value)
    {
        var normalized = Normalize(field, value);
        return Check(field, normalized) is { } message ? throw new FieldValidationException(field.Key, message) : normalized;
    }

    public static bool IsNumeric(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    public static bool IsDate(Type type) =>
        type == typeof(DateOnly) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeOnly);

    /// <summary>
    /// The <c>[MinValue]</c>/<c>[MaxValue]</c> bound converted to the field type, or null if it does not fit: a number declared
    /// as <c>long</c> or <c>double</c>, or invariant text for an exact <c>decimal</c> or a date.
    /// </summary>
    public static IComparable? ConvertLimit(object declared, Type type)
    {
        var invariant = CultureInfo.InvariantCulture;
        try
        {
            if (IsNumeric(type))
            {
                if (declared is string number)
                    return type == typeof(decimal) ? decimal.Parse(number, NumberStyles.Number, invariant)
                        : (IComparable)Convert.ChangeType(double.Parse(number, NumberStyles.Float, invariant), type, invariant);
                // A double with decimals is not silently converted to an integer.
                if (declared is double fraction && type != typeof(double) && type != typeof(float) && type != typeof(decimal) && fraction != Math.Truncate(fraction))
                    return null;
                return (IComparable)Convert.ChangeType(declared, type, invariant);
            }
            if (declared is not string date) return null;
            if (type == typeof(DateOnly)) return DateOnly.Parse(date, invariant);
            if (type == typeof(TimeOnly)) return TimeOnly.Parse(date, invariant);
            if (type == typeof(DateTime)) return DateTime.Parse(date, invariant, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            if (type == typeof(DateTimeOffset)) return DateTimeOffset.Parse(date, invariant, DateTimeStyles.AssumeUniversal);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
        }
        return null;
    }

    private static bool SameType(object limit, object value) => limit.GetType() == value.GetType();

    private static string Show(object value) => value switch
    {
        IFormattable formattable => formattable.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
