using System.Globalization;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Metadata;

/// <summary>
/// Las propiedades de campo de la tabla (12/11/2026): <c>[MaxLength]</c>, <c>[NotBlank]</c>, <c>[MinValue]</c>/<c>[MaxValue]</c> y
/// el redondeo de <c>[DecimalPlaces]</c>. Es el único sitio con la regla: la usan la validación de un campo
/// (<c>EventDispatcher.ValidateAsync</c>: ficha, lista editable, API), el guardado (<c>EntityHooksInterceptor</c>, también
/// desde código) y las tablas virtuales (<c>TableService</c>). Los mensajes son los mismos en todos esos caminos.
/// </summary>
public static class FieldRules
{
    /// <summary>Si el campo tiene alguna regla que comprobar o algún valor que normalizar.</summary>
    public static bool HasRules(FieldMetadata field)
        => field.MaxLength is not null || field.NotBlank || field.MinValue is not null || field.MaxValue is not null || field.DecimalPlaces is not null;

    /// <summary>
    /// El valor que se guarda: redondeado a los decimales máximos del campo si los declara (sin aviso; Shiruka, 12/11/2026).
    /// Cualquier otro valor sale tal cual.
    /// </summary>
    public static object? Normalize(FieldMetadata field, object? value) => (field.DecimalPlaces, value) switch
    {
        ({ } places, decimal number) => Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        ({ } places, double number) => Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        ({ } places, float number) => (float)Math.Round(number, places.Max, MidpointRounding.AwayFromZero),
        _ => value,
    };

    /// <summary>El mensaje de error si el valor (ya normalizado) incumple una regla del campo, o null si las cumple.</summary>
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
    /// Normaliza y comprueba: el valor que se guarda, o <see cref="FieldValidationException"/> en el campo (con su
    /// <see cref="FieldMetadata.Key"/>, para que la UI la pinte junto a él).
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
    /// El límite de <c>[MinValue]</c>/<c>[MaxValue]</c> convertido al tipo del campo, o null si no encaja: un número declarado
    /// como <c>long</c> o <c>double</c>, o texto invariante para un <c>decimal</c> exacto o una fecha.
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
                // Un double con decimales no se convierte en entero en silencio.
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
