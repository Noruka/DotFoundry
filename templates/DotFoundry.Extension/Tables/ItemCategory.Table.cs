using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Template;

/// <summary>A parent table: items point to it with [TableRelation], and it counts its items with a calculated field.</summary>
public class ItemCategory : TableEntity, IComputedFields<ItemCategory>
{
    [Key, MaxLength(20)]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    public string Description { get; set; } = string.Empty;

    // FlowField: how many items have this category. It is not a column; it is calculated in the same query.
    [Caption("Items")]
    [Computed]
    public int ItemCount { get; set; }

    public override void OnInsert() => TestField(Code);

    public static void Computed(ComputedBuilder<ItemCategory> c)
    {
        c.Field(x => x.ItemCount).Count<Item>((x, i) => i.CategoryCode == x.Code);
    }
}
