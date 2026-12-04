using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Template;

/// <summary>Una tabla: una clase C# con atributos. El nombre físico va en [Table] y [Field]; el esquema lo crea la plataforma.</summary>
[Table("item"), Caption("Item")]
public class Item : TableEntity
{
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    // Valor por defecto de una fila nueva: C#, sin gancho Init.
    [Field("unit_price"), Caption("Unit Price")]
    public decimal UnitPrice { get; set; }

    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    // Relación (TableRelation): clave foránea a item_category, desplegable con búsqueda en la ficha. Opcional (string?).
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
