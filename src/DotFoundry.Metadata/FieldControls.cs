using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>
/// Which Blazor Blueprint control renders each field and which controls each .NET type supports. The compiler uses it to
/// validate <c>Control(...)</c> (DF0040/DF0041) and the UI to resolve <see cref="FieldControl.Default"/>.
/// </summary>
public static class FieldControls
{
    /// <summary>Display-only controls: not editable on the card even if the field is editable.</summary>
    public static bool IsReadOnlyControl(FieldControl control) => control is FieldControl.Badge or FieldControl.Progress or FieldControl.Barcode or FieldControl.QrCode;

    /// <summary>Controls that take the full width of the group on their own.</summary>
    public static bool IsWide(FieldControl control) => control is FieldControl.Textarea or FieldControl.RichText or FieldControl.Markdown or FieldControl.Image or FieldControl.File or FieldControl.Preview;

    public static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    public static bool IsNumeric(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    public static bool IsInteger(Type type) => type == typeof(int) || type == typeof(long) || type == typeof(short);

    public static bool IsDate(Type type) => type == typeof(DateOnly) || type == typeof(DateTime) || type == typeof(DateTimeOffset);

    public static bool IsFlagsEnum(Type type) => type.IsEnum && type.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>The control that renders the field: the one the developer set, or the one matching the .NET type.</summary>
    public static FieldControl Resolve(FieldMetadata field, PageFieldLayout layout)
    {
        // A secret is always edited as a password, whatever the page declares.
        if (field.IsSecret)
            return FieldControl.Password;
        if (layout.Control != FieldControl.Default)
            return layout.Control;
        if (layout.Style is not null || layout.StyleSelector is not null)
            return FieldControl.Badge;
        return Default(field);
    }

    /// <summary>Default control of a field based on its type and relation.</summary>
    public static FieldControl Default(FieldMetadata field)
    {
        if (field.IsSecret) return FieldControl.Password;
        if (field.Relations.Count > 0 || field.IsUserCode) return FieldControl.Lookup;
        if (field.IsMedia) return FieldControl.File;
        var type = Underlying(field.ClrType);
        if (type == typeof(bool)) return FieldControl.Switch;
        if (IsFlagsEnum(type)) return FieldControl.MultiSelect;
        if (EnumMetadata.IsEnum(type)) return FieldControl.Select;
        if (type == typeof(TimeOnly)) return FieldControl.Time;
        if (IsDate(type)) return FieldControl.Date;
        if (IsNumeric(type)) return FieldControl.Number;
        if (type == typeof(byte[])) return FieldControl.File;
        if (type == typeof(System.Text.Json.JsonDocument)) return FieldControl.Textarea;
        return FieldControl.Text;
    }

    /// <summary>Whether <paramref name="control"/> can render a value of type <paramref name="clrType"/>.</summary>
    public static bool Accepts(FieldControl control, Type clrType, bool hasRelation = false, bool isMedia = false)
    {
        var type = Underlying(clrType);
        // A [Media] field is a Guid pointing to a stored file: it only renders as file, image or text.
        if (isMedia) return control is FieldControl.Default or FieldControl.File or FieldControl.Image or FieldControl.Preview or FieldControl.Text;
        return control switch
        {
            FieldControl.Default => true,
            FieldControl.Text or FieldControl.Badge => true,
            FieldControl.Textarea => type == typeof(string) || type == typeof(System.Text.Json.JsonDocument),
            FieldControl.Tags or FieldControl.Color or FieldControl.Masked or FieldControl.Email or FieldControl.Url
                or FieldControl.Phone or FieldControl.Password or FieldControl.RichText or FieldControl.Markdown or FieldControl.Barcode
                or FieldControl.QrCode => type == typeof(string),
            FieldControl.Number or FieldControl.Currency or FieldControl.Slider or FieldControl.Progress => IsNumeric(type),
            FieldControl.Stepper => IsInteger(type) || type == typeof(decimal) || type == typeof(double),
            FieldControl.Rating => IsInteger(type) || type == typeof(double) || type == typeof(decimal),
            FieldControl.Date => IsDate(type),
            FieldControl.Time => type == typeof(TimeOnly),
            FieldControl.Switch or FieldControl.Checkbox => type == typeof(bool),
            FieldControl.Select or FieldControl.Radio or FieldControl.ToggleGroup => EnumMetadata.IsEnum(type) && !IsFlagsEnum(type),
            FieldControl.MultiSelect => IsFlagsEnum(type),
            FieldControl.Lookup => hasRelation,
            FieldControl.File => type == typeof(byte[]),
            FieldControl.Image => type == typeof(byte[]) || type == typeof(string),
            _ => false,
        };
    }

    /// <summary>Checks the control and its options for a page field and adds DF0040/DF0041 to <paramref name="errors"/>.</summary>
    public static void Validate(TableMetadata table, PageFieldLayout layout, string pageName, List<MetadataError> errors, IReadOnlyList<FieldMetadata>? variables = null)
    {
        var where = $"{pageName}.{layout.Property.Name}";
        var found = layout.IsVariable ? variables?.FirstOrDefault(v => v.Property.Name == layout.Property.Name) : table.FindField(layout.Property.Name);
        if (found is not { } field)
            return; // Already reported by page validation.

        var type = Underlying(field.ClrType);
        if (layout.Control == FieldControl.Preview && !field.IsMedia)
        {
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Field '{layout.Property.Name}' of page '{pageName}' uses the Preview control, which needs a [Media] field.", where));
            return;
        }
        if (!Accepts(layout.Control, field.ClrType, field.Relations.Count > 0 || field.IsUserCode, field.IsMedia))
        {
            errors.Add(new(MetadataErrorCodes.InvalidControl, $"Field '{layout.Property.Name}' of page '{pageName}' is a {TypeName(field.ClrType)} and cannot use the {layout.Control} control.", where));
            return;
        }

        var control = Resolve(field, layout);
        if (layout.Range is { } range)
        {
            if (!IsNumeric(type))
                errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' has a Range but is not numeric.", where));
            else if (range.Min >= range.Max || range.Step <= 0)
                errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' has an invalid Range: Min must be less than Max and Step positive.", where));
            // The table rules on save: a slider or counter offering values the table rejects is an error.
            else if ((field.MinValue is { } min && range.Min < Convert.ToDouble(min, System.Globalization.CultureInfo.InvariantCulture))
                || (field.MaxValue is { } max && range.Max > Convert.ToDouble(max, System.Globalization.CultureInfo.InvariantCulture)))
                errors.Add(new(MetadataErrorCodes.PageRangeOutsideTable,
                    $"Field '{layout.Property.Name}' of page '{pageName}' has Range({range.Min}, {range.Max}), outside the table's limits ({field.MinValue?.ToString() ?? "-∞"} to {field.MaxValue?.ToString() ?? "∞"}).", where));
        }
        if (layout.Mask is not null)
        {
            if (type != typeof(string))
                errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' has a Mask but is not a string.", where));
            else if (string.IsNullOrWhiteSpace(layout.Mask))
                errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' has an empty Mask.", where));
        }
        if (control == FieldControl.Masked && layout.Mask is null)
            errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' uses the Masked control and needs Mask(\"...\").", where));
        if ((layout.Style is not null || layout.StyleSelector is not null) && control != FieldControl.Badge)
            errors.Add(new(MetadataErrorCodes.InvalidControlOptions, $"Field '{layout.Property.Name}' of page '{pageName}' has a Style but uses the {control} control; only Badge shows styles.", where));
    }

    private static string TypeName(Type type) => Nullable.GetUnderlyingType(type) is { } inner ? $"{inner.Name}?" : type.Name;
}
