using System.Globalization;
using System.Reflection;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.Filtering;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.UI.Services;

/// <summary>
/// Cómo se muestra y se edita un campo según su tipo .NET: el texto de una celda, el tipo de filtro del DataGrid, las
/// opciones de un enumerado y el control de la ficha cuando el desarrollador deja <see cref="FieldControl.Default"/>.
/// La cultura es la del hilo (la del navegador llegará con i18n).
/// </summary>
public static class FieldDisplay
{
    /// <summary>
    /// La moneda que se pasa a <c>BbCurrencyInput</c> para escribir y leer importes con los separadores de la región del
    /// usuario (punto 17): el componente formatea con la cultura de su moneda, no con la del circuito. Se elige la moneda
    /// cuyo formato es el de la región; si no, la de su país; sin región conocida, USD como hasta ahora.
    /// </summary>
    public static string InputCurrency
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            if (BlazorBlueprint.Components.CurrencyCatalog.Currencies.Values.FirstOrDefault(c => string.Equals(c.CultureName, culture.Name, StringComparison.OrdinalIgnoreCase)) is { } own)
                return own.Code;
            try { return culture.Name.Length > 0 ? new RegionInfo(culture.Name).ISOCurrencySymbol : "USD"; }
            catch (ArgumentException) { return "USD"; }
        }
    }

    public static Type Underlying(FieldMetadata field) => Nullable.GetUnderlyingType(field.ClrType) ?? field.ClrType;

    public static bool IsNullable(FieldMetadata field) => !field.ClrType.IsValueType || Nullable.GetUnderlyingType(field.ClrType) is not null;

    public static bool IsNumeric(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    /// <summary>
    /// Texto de un valor de un campo, con sus propiedades de la tabla (12/11/2026): vacío para el 0 con <c>[BlankZero]</c> y,
    /// si la página no da formato, los decimales de <c>[DecimalPlaces]</c>.
    /// </summary>
    public static string Text(FieldMetadata field, object? value, string? format = null)
    {
        if (field.BlankZero && value is not null && IsNumeric(value.GetType()) && Convert.ToDecimal(value, CultureInfo.InvariantCulture) == 0)
            return string.Empty;
        return Text(value, format ?? field.DecimalPlaces?.Format);
    }

    /// <summary>Texto de una celda o de un valor de solo lectura.</summary>
    public static string Text(object? value, string? format = null) => value switch
    {
        null => string.Empty,
        bool flag => flag ? T("Yes") : T("No"),
        Enum choice => Caption(choice),
        IExtensibleEnum choice => choice.Caption,
        byte[] bytes => Size(bytes.LongLength),
        System.Text.Json.JsonDocument json => json.RootElement.GetRawText(),
        DateOnly day => day.ToString(format ?? "d", CultureInfo.CurrentCulture),
        DateTimeOffset at => at.ToLocalTime().ToString(format ?? "g", CultureInfo.CurrentCulture),
        DateTime at => at.ToString(format ?? "g", CultureInfo.CurrentCulture),
        IFormattable formattable => formattable.ToString(format, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// Texto de un valor enumerado: el <c>[Caption]</c> del miembro o su nombre separado en palabras («GovernmentBody» →
    /// «Government Body»). En un enumerado <c>[Flags]</c>, los valores activos separados por comas y el cero, vacío.
    /// </summary>
    public static string Caption(Enum value)
    {
        var type = value.GetType();
        if (!IsFlags(type))
            return MemberCaption(type, value.ToString());
        var bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        if (bits == 0)
            return string.Empty;
        return string.Join(", ", FlagNames(type, value).Select(n => MemberCaption(type, n)));
    }

    /// <summary>Caption de un miembro de un enumerado por su nombre: <c>[Caption]</c> si lo tiene; si no, el nombre en palabras.</summary>
    public static string MemberCaption(Type enumType, string name)
        => DotFoundry.Globalization.Translations.Of(enumType.Assembly, enumType.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<CaptionAttribute>()?.Key ?? Caption(name));

    public static bool IsFlags(Type type) => type.IsEnum && type.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Nombres de los bits de un valor <c>[Flags]</c> (solo los miembros de un bit, sin cero ni combinaciones).</summary>
    public static IReadOnlyList<string> FlagNames(Type enumType, Enum? value)
    {
        if (value is null) return [];
        var bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return [.. SingleFlags(enumType).Where(f => (bits & f.Bits) == f.Bits).Select(f => f.Name)];
    }

    /// <summary>El valor <c>[Flags]</c> que resulta de activar los bits con esos nombres.</summary>
    public static object FlagsFrom(Type enumType, IEnumerable<string>? names)
    {
        long bits = 0;
        foreach (var name in names ?? [])
            bits |= Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: true), CultureInfo.InvariantCulture);
        return Enum.ToObject(enumType, bits);
    }

    private static IEnumerable<(string Name, long Bits)> SingleFlags(Type enumType)
        => Enum.GetNames(enumType)
            .Select(n => (Name: n, Bits: Convert.ToInt64(Enum.Parse(enumType, n), CultureInfo.InvariantCulture)))
            .Where(f => f.Bits != 0 && (f.Bits & (f.Bits - 1)) == 0);

    /// <summary>Tamaño en bytes legible («12,3 KB»), para los campos binarios.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:N1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):N1} MB",
    };

    public static string Caption(string name)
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

    /// <summary>Tipo de filtro del DataGrid para el campo.</summary>
    public static FilterFieldType FilterType(FieldMetadata field)
    {
        var type = Underlying(field);
        if (type == typeof(bool)) return FilterFieldType.Boolean;
        if (EnumMetadata.IsEnum(type)) return FilterFieldType.Enum;
        if (type == typeof(DateOnly)) return FilterFieldType.Date;
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return FilterFieldType.DateTime;
        if (IsNumeric(type)) return FilterFieldType.Number;
        return FilterFieldType.Text;
    }

    /// <summary>
    /// Opciones de un campo enumerado, por nombre (el valor que entiende <c>TableQuery</c>). En un <c>[Flags]</c>, solo los
    /// miembros de un bit, que son los que se marcan uno a uno.
    /// </summary>
    public static IReadOnlyList<SelectOption<string>> Options(FieldMetadata field)
    {
        var type = Underlying(field);
        if (!EnumMetadata.IsEnum(type)) return [];
        if (IsFlags(type))
            return [.. SingleFlags(type).Select(f => new SelectOption<string>(f.Name, MemberCaption(type, f.Name)))];
        // Los valores del entorno (también los que añaden las extensiones instaladas), sin los obsoletos.
        return [.. field.Enum!.Selectable.Select(v => new SelectOption<string>(v.Name, v.Caption))];
    }

    /// <summary>Control de la ficha: el fijado por el desarrollador o el que corresponde al tipo (<see cref="FieldControls.Resolve"/>).</summary>
    public static FieldControl Control(FieldMetadata field, PageFieldLayout layout) => FieldControls.Resolve(field, layout);

    /// <summary>Estilo con el que se pinta un valor como insignia: el calculado por la página, el fijo, el <c>[Style]</c> del miembro del enumerado o el estándar.</summary>
    public static FieldStyle Style(PageFieldLayout layout, TableEntity? entity, object? value)
    {
        if (layout.StyleSelector is not null && entity is not null)
            return layout.StyleSelector(entity);
        if (layout.Style is { } fixedStyle)
            return fixedStyle;
        if (value is IExtensibleEnum extensible)
            return extensible.Style;
        if (value is Enum member && !IsFlags(member.GetType()))
            return member.GetType().GetField(member.ToString(), BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<StyleAttribute>()?.Style ?? FieldStyle.Standard;
        return FieldStyle.Standard;
    }

    /// <summary>La variante de <c>BbBadge</c> de cada <see cref="FieldStyle"/>.</summary>
    public static BlazorBlueprint.Components.BadgeVariant BadgeVariant(FieldStyle style) => style switch
    {
        FieldStyle.StandardAccent => BlazorBlueprint.Components.BadgeVariant.Soft,
        FieldStyle.Strong => BlazorBlueprint.Components.BadgeVariant.Default,
        FieldStyle.Favorable => BlazorBlueprint.Components.BadgeVariant.SoftSuccess,
        FieldStyle.Unfavorable => BlazorBlueprint.Components.BadgeVariant.SoftDestructive,
        FieldStyle.Attention => BlazorBlueprint.Components.BadgeVariant.SoftWarning,
        FieldStyle.Ambiguous => BlazorBlueprint.Components.BadgeVariant.SoftInfo,
        FieldStyle.Subordinate => BlazorBlueprint.Components.BadgeVariant.Outline,
        _ => BlazorBlueprint.Components.BadgeVariant.Secondary,
    };

    /// <summary>Etiquetas de un campo de texto con <see cref="FieldControl.Tags"/>: separadas por comas.</summary>
    public static IReadOnlyList<string> Tags(object? value)
        => value is string text ? [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)] : [];

    /// <summary>URL <c>data:</c> de una imagen guardada en un campo binario (PNG, JPEG, GIF, WebP o SVG por su cabecera).</summary>
    public static string? ImageUrl(object? value) => value switch
    {
        string url when url.Length > 0 => url,
        byte[] { Length: > 0 } bytes => $"data:{ImageType(bytes)};base64,{Convert.ToBase64String(bytes)}",
        _ => null,
    };

    private static string ImageType(byte[] b)
    {
        if (b.Length > 3 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G') return "image/png";
        if (b.Length > 2 && b[0] == 0xFF && b[1] == 0xD8) return "image/jpeg";
        if (b.Length > 2 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F') return "image/gif";
        if (b.Length > 11 && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return "image/webp";
        if (b.Length > 4 && (b[0] == (byte)'<' || (b[0] == 0xEF && b[3] == (byte)'<'))) return "image/svg+xml";
        return "application/octet-stream";
    }

    /// <summary>La clave de la fila como texto («C001», o varias partes separadas por «·»); la empresa no se muestra, es la de la sesión.</summary>
    public static string Key(TableMetadata table, TableEntity entity)
    {
        // Sin clave propia (un usuario, un cliente de la API) la clave es el SystemId: se nombra la fila por su primer texto.
        if (!table.BusinessKey.Any() && table.Fields.FirstOrDefault(f => f.ClrType == typeof(string) && !f.IsSystem && !f.IsCalculated) is { } name
            && name.GetValue(entity) is string { Length: > 0 } text)
            return text;
        return string.Join(" · ", table.PrimaryKey.Where(k => k != table.CompanyField).Select(k => Text(k.GetValue(entity))));
    }
}
