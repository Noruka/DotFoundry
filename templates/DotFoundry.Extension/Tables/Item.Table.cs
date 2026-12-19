using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Template;

/// <summary>
/// A table: a C# class that derives from TableEntity. Its public properties are the fields: the physical names come from
/// the C# names in snake_case (item, unit_price) and the captions from the names split into words ("Unit Price").
/// [Table], [Field] and [Caption] are only needed for something else. The platform creates the schema.
/// </summary>
public class Item : TableEntity
{
    [Key, MaxLength(20), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    public string Description { get; set; } = string.Empty;

    // Default values of a new row come from C#; there is no Init hook.
    public decimal UnitPrice { get; set; }

    public bool Blocked { get; set; }

    // TableRelation: foreign key to item_category, shown as a searchable dropdown on the card. Optional (string?).
    [MaxLength(20)]
    [TableRelation(typeof(ItemCategory), DisplayField = nameof(ItemCategory.Description), OnDelete = RelationDelete.SetNull)]
    public string? CategoryCode { get; set; }

    public override void OnInsert() => TestField(No);

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(UnitPrice) && UnitPrice < 0)
            throw new FieldValidationException(nameof(UnitPrice), T("The unit price cannot be negative."));
    }
}
