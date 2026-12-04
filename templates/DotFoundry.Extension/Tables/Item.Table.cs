using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Template;

/// <summary>A table: a C# class with attributes. The physical name goes in [Table] and [Field]; the platform creates the schema.</summary>
[Table("item"), Caption("Item")]
public class Item : TableEntity
{
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    // Default values of a new row come from C#; there is no Init hook.
    [Field("unit_price"), Caption("Unit Price")]
    public decimal UnitPrice { get; set; }

    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    // TableRelation: foreign key to item_category, shown as a searchable dropdown on the card. Optional (string?).
    [MaxLength(20)]
    [Field("category_code"), Caption("Category Code")]
    [TableRelation(typeof(ItemCategory), DisplayField = nameof(ItemCategory.Description), OnDelete = RelationDelete.SetNull)]
    public string? CategoryCode { get; set; }

    public override void OnInsert() => TestField(No, nameof(No));

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(UnitPrice) && UnitPrice < 0)
            throw new FieldValidationException(nameof(UnitPrice), T("The unit price cannot be negative."));
    }
}
