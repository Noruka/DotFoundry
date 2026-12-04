using System.Globalization;
using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Reports;

/// <summary>
/// Cómo sale un valor en un informe: el mismo texto que en una celda de lista (sí/no traducido, el caption de un
/// enumerado, fechas y números en la región del usuario, <c>[DecimalPlaces]</c> y <c>[BlankZero]</c>). Lo usan los dos
/// motores; el Excel solo para enumerados y booleanos, el resto va con su tipo real.
/// </summary>
public static class ReportValues
{
    public static bool IsNumeric(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(decimal) || t == typeof(double) || t == typeof(float) || t == typeof(byte);
    }

    /// <summary>Texto de un valor de una columna.</summary>
    public static string Text(ReportColumnMetadata column, object? value)
    {
        if (column.Field is { } field)
        {
            if (field.BlankZero && value is not null && IsNumeric(value.GetType()) && Convert.ToDecimal(value, CultureInfo.InvariantCulture) == 0)
                return string.Empty;
            return Text(value, field.DecimalPlaces?.Format ?? (value is decimal ? "N2" : null));
        }
        return Text(value, value is decimal ? "N2" : null);
    }

    /// <summary>Texto de un valor suelto.</summary>
    public static string Text(object? value, string? format = null) => value switch
    {
        null => string.Empty,
        bool flag => flag ? T("Yes") : T("No"),
        Enum choice => Caption(choice),
        IExtensibleEnum choice => choice.Caption,
        DateOnly day => day.ToString(format ?? "d", CultureInfo.CurrentCulture),
        DateTimeOffset at => at.ToLocalTime().ToString(format ?? "g", CultureInfo.CurrentCulture),
        DateTime at => at.ToString(format ?? "g", CultureInfo.CurrentCulture),
        IFormattable formattable => formattable.ToString(format, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>El caption de un miembro de enumerado (<c>[Caption]</c> traducido o el nombre en palabras); en <c>[Flags]</c>, los activos.</summary>
    public static string Caption(Enum value)
    {
        var type = value.GetType();
        if (!type.IsDefined(typeof(FlagsAttribute), false))
            return Member(type, value.ToString());
        var bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        if (bits == 0) return string.Empty;
        return string.Join(", ", Enum.GetNames(type)
            .Select(n => (Name: n, Bits: Convert.ToInt64(Enum.Parse(type, n), CultureInfo.InvariantCulture)))
            .Where(f => f.Bits != 0 && (f.Bits & (f.Bits - 1)) == 0 && (bits & f.Bits) == f.Bits)
            .Select(f => Member(type, f.Name)));
    }

    private static string Member(Type type, string name)
        => Of(type.Assembly, type.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<CaptionAttribute>()?.Key ?? Words(name));

    /// <summary>«GovernmentBody» → «Government Body».</summary>
    public static string Words(string name)
    {
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                text.Append(' ');
            text.Append(name[i]);
        }
        return text.ToString();
    }

    /// <summary>La alineación de una columna: la declarada o, sin ella, los números a la derecha.</summary>
    public static ReportAlign Align(ReportColumnMetadata column, ReportAlign? declared)
        => declared ?? (IsNumeric(column.ValueType) ? ReportAlign.Right : ReportAlign.Left);

    /// <summary>El caption de una columna en un diseño: el declarado (traducido con el ensamblado del informe) o el suyo.</summary>
    public static string Caption(ReportColumnMetadata column, string? captionKey)
        => captionKey is null ? column.Caption : Of(column.Item.ReportType.Assembly, captionKey);

    /// <summary>Un texto fijo del diseño, traducido con el catálogo del ensamblado del informe.</summary>
    public static string Literal(ReportMetadata report, string text) => Of(report.ClrType.Assembly, text);

    /// <summary>Un valor como número para sumarlo en un total, o null si no lo es.</summary>
    public static decimal? Number(object? value) => value is not null && IsNumeric(value.GetType()) ? Convert.ToDecimal(value, CultureInfo.InvariantCulture) : null;

    /// <summary>El nombre del archivo de un informe: su caption y la fecha, sin caracteres que no admita un nombre de archivo.</summary>
    public static string FileName(ReportMetadata report, DateTimeOffset now, string extension)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. report.Caption.Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
        return $"{(name.Length == 0 ? report.Name : name)} {now.ToLocalTime():yyyy-MM-dd HHmm}.{extension}";
    }
}
