using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Template;

/// <summary>Una tabla «padre»: los artículos apuntan a ella con [TableRelation] y ella cuenta sus artículos con un campo calculado.</summary>
[Table("item_category"), Caption("Item Category")]
public class ItemCategory : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    // Campo calculado (FlowField): cuántos artículos tienen esta categoría. No es columna; se calcula en la misma consulta.
    [Field("item_count"), Caption("Items")]
    [FlowField(FlowMethod.Count, typeof(Item))]
    [FlowFilter(nameof(Item.CategoryCode), Field = nameof(Code))]
    public int ItemCount { get; set; }

    public override void OnInsert() => TestField(Code, nameof(Code));
}
