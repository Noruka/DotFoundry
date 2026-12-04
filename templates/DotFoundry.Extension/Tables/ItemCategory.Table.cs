using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Template;

/// <summary>A parent table: items point to it with [TableRelation], and it counts its items with a calculated field.</summary>
[Table("item_category"), Caption("Item Category")]
public class ItemCategory : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    // FlowField: how many items have this category. It is not a column; it is calculated in the same query.
    [Field("item_count"), Caption("Items")]
    [FlowField(FlowMethod.Count, typeof(Item))]
    [FlowFilter(nameof(Item.CategoryCode), Field = nameof(Code))]
    public int ItemCount { get; set; }

    public override void OnInsert() => TestField(Code, nameof(Code));
}
