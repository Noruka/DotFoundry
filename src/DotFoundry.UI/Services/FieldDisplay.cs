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
/// How a field is displayed and edited based on its .NET type: a cell's text, the DataGrid filter type, an enum's
/// options and the card control when the developer leaves <see cref="FieldControl.Default"/>.
/// Uses the current thread's culture.
/// </summary>
public static class FieldDisplay
{
    /// <summary>
    /// The currency passed to <c>BbCurrencyInput</c> to type and read amounts with the separators of the user's region:
    /// the component formats with its currency's culture, not the circuit's. The currency whose format matches the
    /// region is chosen; failing that, its country's; with no known region, USD.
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
    /// A field value's text, with its table properties: empty for 0 with <c>[BlankZero]</c> and, if the page gives no
    /// format, the decimals of <c>[DecimalPlaces]</c>.
    /// </summary>
    public static string Text(FieldMetadata field, object? value, string? format = null)
    {
        if (field.BlankZero && value is not null && IsNumeric(value.GetType()) && Convert.ToDecimal(value, CultureInfo.InvariantCulture) == 0)
            return string.Empty;
        return Text(value, format ?? field.DecimalPlaces?.Format);
    }

    /// <summary>Text of a cell or a read-only value.</summary>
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
    /// Text of an enum value: the member's <c>[Caption]</c> or its name split into words ("GovernmentBody" →
    /// "Government Body"). For a <c>[Flags]</c> enum, the set values separated by commas, and empty for zero.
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

    /// <summary>
    /// Caption of an enum member by name: <c>[Caption]</c> if present; otherwise the name split into words.
    /// </summary>
    public static string MemberCaption(Type enumType, string name)
        => DotFoundry.Globalization.Translations.Of(enumType.Assembly, enumType.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<CaptionAttribute>()?.Key ?? Caption(name));

    public static bool IsFlags(Type type) => type.IsEnum && type.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Bit names of a <c>[Flags]</c> value (single-bit members only, no zero or combinations).</summary>
    public static IReadOnlyList<string> FlagNames(Type enumType, Enum? value)
    {
        if (value is null) return [];
        var bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return [.. SingleFlags(enumType).Where(f => (bits & f.Bits) == f.Bits).Select(f => f.Name)];
    }

    /// <summary>The <c>[Flags]</c> value resulting from setting the bits with those names.</summary>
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

    /// <summary>Human-readable size in bytes ("12.3 KB"), for binary fields.</summary>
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

    /// <summary>DataGrid filter type for the field.</summary>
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
    /// Options of an enum field, by name (the value <c>TableQuery</c> understands). For <c>[Flags]</c>, only the
    /// single-bit members, which are the ones checked one by one.
    /// </summary>
    public static IReadOnlyList<SelectOption<string>> Options(FieldMetadata field)
    {
        var type = Underlying(field);
        if (!EnumMetadata.IsEnum(type)) return [];
        if (IsFlags(type))
            return [.. SingleFlags(type).Select(f => new SelectOption<string>(f.Name, MemberCaption(type, f.Name)))];
        // The environment's values (including those added by installed extensions), without obsolete ones.
        return [.. field.Enum!.Selectable.Select(v => new SelectOption<string>(v.Name, v.Caption))];
    }

    /// <summary>
    /// Card control: the one set by the developer or the one matching the type (<see cref="FieldControls.Resolve"/>).
    /// </summary>
    public static FieldControl Control(FieldMetadata field, PageFieldLayout layout) => FieldControls.Resolve(field, layout);

    /// <summary>
    /// Style for rendering a value as a badge: computed by the page, fixed, the enum member's <c>[Style]</c>, or
    /// standard.
    /// </summary>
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

    /// <summary>The <c>BbBadge</c> variant for each <see cref="FieldStyle"/>.</summary>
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

    /// <summary>Tags of a text field with <see cref="FieldControl.Tags"/>: comma-separated.</summary>
    public static IReadOnlyList<string> Tags(object? value)
        => value is string text ? [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)] : [];

    /// <summary>
    /// <c>data:</c> URL of an image stored in a binary field (PNG, JPEG, GIF, WebP or SVG by its header).
    /// </summary>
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

    /// <summary>
    /// The row's key as text ("C001", or several parts separated by "·"); the company is not shown, it is the
    /// session's.
    /// </summary>
    public static string Key(TableMetadata table, TableEntity entity)
    {
        // Without an own key (a user, an API client) the key is the SystemId: the row is named by its first text field.
        if (!table.BusinessKey.Any() && table.Fields.FirstOrDefault(f => f.ClrType == typeof(string) && !f.IsSystem && !f.IsCalculated) is { } name
            && name.GetValue(entity) is string { Length: > 0 } text)
            return text;
        return string.Join(" · ", table.PrimaryKey.Where(k => k != table.CompanyField).Select(k => Text(k.GetValue(entity))));
    }
}
