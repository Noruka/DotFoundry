using System.Globalization;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Excel;

/// <summary>
/// Values between an Excel cell and a field. On write, numbers, dates and booleans keep their type and enums use their
/// caption; on read, the cell is converted to the field type: an Excel number or date, or text in the importer's
/// language (or invariant). An empty cell is the field's blank value.
/// </summary>
public static class ExcelValues
{
    /// <summary>What is written to the cell for a value: the value itself, or its text if Excel has no such type.</summary>
    public static object? ToCell(FieldMetadata field, object? value) => value switch
    {
        null => null,
        Enum choice => ReportValues.Caption(choice),
        IExtensibleEnum choice => choice.Caption,
        Guid id => id.ToString(),
        _ when field.BlankZero && ReportValues.Number(value) == 0 => null,
        _ => value,
    };

    /// <summary>The cell value in the field's type; throws <see cref="FieldValidationException"/> if it cannot be read.</summary>
    public static object? Convert(object? cell, FieldMetadata field)
    {
        var type = field.ClrType;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        var nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
        if (cell is string blank && string.IsNullOrWhiteSpace(blank) && target != typeof(string))
            cell = null;
        if (cell is null)
            return target == typeof(string) ? (IsNullableReference(field) ? null : string.Empty)
                : nullable ? null : Activator.CreateInstance(target);
        try
        {
            if (target == typeof(string))
                return cell switch
                {
                    double number => number.ToString(CultureInfo.InvariantCulture),
                    DateTime at => at.TimeOfDay == TimeSpan.Zero ? at.ToString("d", CultureInfo.CurrentCulture) : at.ToString("g", CultureInfo.CurrentCulture),
                    bool flag => flag ? T("Yes") : T("No"),
                    _ => System.Convert.ToString(cell, CultureInfo.InvariantCulture),
                };
            if (target == typeof(bool))
                return cell switch
                {
                    bool flag => flag,
                    double number => number != 0,
                    string text => Boolean(text),
                    _ => throw Invalid(cell, field),
                };
            if (target.IsEnum)
                return Enumeration(cell, target, field);
            if (field.Enum is { IsExtensible: true } values)
                return Extensible(cell, values, field);
            if (target == typeof(Guid))
                return Guid.Parse(cell.ToString()!);
            if (target == typeof(DateOnly))
                return DateOnly.FromDateTime(Date(cell, field));
            if (target == typeof(DateTime))
                return DateTime.SpecifyKind(Date(cell, field), DateTimeKind.Utc);
            if (target == typeof(DateTimeOffset))
                return new DateTimeOffset(DateTime.SpecifyKind(Date(cell, field), DateTimeKind.Local)).ToUniversalTime();
            if (target == typeof(TimeOnly))
                return cell switch
                {
                    TimeSpan span => TimeOnly.FromTimeSpan(span),
                    DateTime at => TimeOnly.FromDateTime(at),
                    double fraction => TimeOnly.FromTimeSpan(TimeSpan.FromDays(fraction % 1)),
                    string text => TimeOnly.Parse(text, CultureInfo.CurrentCulture),
                    _ => throw Invalid(cell, field),
                };
            if (target == typeof(TimeSpan))
                return cell is TimeSpan span ? span : TimeSpan.Parse(cell.ToString()!, CultureInfo.CurrentCulture);
            if (ReportValues.IsNumeric(target))
            {
                var number = cell switch
                {
                    double d => (decimal)d,
                    bool flag => flag ? 1m : 0m,
                    string text => Number(text),
                    _ => System.Convert.ToDecimal(cell, CultureInfo.InvariantCulture),
                };
                return System.Convert.ChangeType(number, target, CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            throw Invalid(cell, field);
        }
        throw new FieldValidationException(field.Key, T("{0} cannot be imported from Excel.", field.Caption));
    }

    /// <summary>Whether the field accepts null: a nullable type or a reference declared with <c>?</c>.</summary>
    public static bool AcceptsNull(FieldMetadata field)
        => field.ClrType.IsValueType ? Nullable.GetUnderlyingType(field.ClrType) is not null : IsNullableReference(field);

    private static bool IsNullableReference(FieldMetadata field)
        => new System.Reflection.NullabilityInfoContext().Create(field.Property).WriteState == System.Reflection.NullabilityState.Nullable;

    private static FieldValidationException Invalid(object cell, FieldMetadata field)
        => new(field.Key, T("'{0}' is not a valid value for {1}.", cell, field.Caption));

    private static bool Boolean(string text)
    {
        text = text.Trim();
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1" || text.Equals("Yes", StringComparison.OrdinalIgnoreCase) || text.Equals(T("Yes"), StringComparison.CurrentCultureIgnoreCase))
            return true;
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0" || text.Equals("No", StringComparison.OrdinalIgnoreCase) || text.Equals(T("No"), StringComparison.CurrentCultureIgnoreCase))
            return false;
        throw new FormatException();
    }

    private static decimal Number(string text)
    {
        text = text.Trim();
        if (decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.CurrentCulture, out var local)) return local;
        return decimal.Parse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
    }

    private static DateTime Date(object cell, FieldMetadata field) => cell switch
    {
        DateTime at => at,
        double serial => DateTime.FromOADate(serial),
        string text when DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var local) => local,
        string text when DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var invariant) => invariant,
        _ => throw Invalid(cell, field),
    };

    /// <summary>An extensible enum value by caption (in the importer's or the code's language), name or ordinal.</summary>
    private static object Extensible(object cell, EnumMetadata values, FieldMetadata field)
    {
        if (cell is double number && number % 1 == 0 && values.FindOrdinal((long)number) is { Obsolete: null } byOrdinal)
            return byOrdinal.Value;
        var text = System.Convert.ToString(cell, CultureInfo.InvariantCulture)!.Trim();
        return values.Selectable.FirstOrDefault(v => v.Name.Equals(text, StringComparison.OrdinalIgnoreCase)
                || v.SourceCaption.Equals(text, StringComparison.OrdinalIgnoreCase)
                || v.Caption.Equals(text, StringComparison.CurrentCultureIgnoreCase))?.Value
            ?? throw new FieldValidationException(field.Key, T("'{0}' is not a valid value for {1}. Use one of: {2}.", text, field.Caption,
                string.Join(", ", values.Selectable.Select(v => v.Caption))));
    }

    /// <summary>A member by caption (in the importer's or the code's language), name or number; for <c>[Flags]</c>, several separated by commas.</summary>
    private static object Enumeration(object cell, Type type, FieldMetadata field)
    {
        if (cell is double number && Enum.IsDefined(type, System.Convert.ChangeType(number, Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture)))
            return Enum.ToObject(type, (long)number);
        var text = cell.ToString()!.Trim();
        var parts = type.IsDefined(typeof(FlagsAttribute), false) ? text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [text];
        long bits = 0;
        foreach (var part in parts)
        {
            var name = Enum.GetNames(type).FirstOrDefault(n => n.Equals(part, StringComparison.OrdinalIgnoreCase)
                || FilterExpression.EnumCaption(type, n).Equals(part, StringComparison.OrdinalIgnoreCase)
                || FilterExpression.EnumText(type, n).Equals(part, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new FieldValidationException(field.Key, T("'{0}' is not a valid value for {1}. Use one of: {2}.", part, field.Caption,
                    string.Join(", ", Enum.GetNames(type).Select(n => FilterExpression.EnumText(type, n)))));
            bits |= System.Convert.ToInt64(Enum.Parse(type, name), CultureInfo.InvariantCulture);
        }
        return Enum.ToObject(type, bits);
    }
}
