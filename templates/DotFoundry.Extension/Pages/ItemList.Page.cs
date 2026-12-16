using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Template;

/// <summary>A list: columns over the data grid, always paged (pages or infinite scrolling).</summary>
[Page(UsageCategory.Lists), Caption("Items")]
public class ItemList : ListPage<Item>
{
    protected override void Build(ListBuilder<Item> list)
    {
        list.Column(i => i.No).Width(120);
        list.Column(i => i.Description);
        list.Column(i => i.UnitPrice).Format("N2");
        list.Column(i => i.CategoryCode);
        list.Column(i => i.Blocked);
        list.CardPage<ItemCard>();
        list.OrderBy(i => i.No);
        list.Paging(PagingMode.Pages, 20);
    }

    // An action on the selection, with its own button in the bar (Promoted) and a confirmation.
    // The rows of IQueryable<Item> are tracked: changes to them are saved when the action ends.
    [PageAction("Block", Icon = Icon.Ban, Promoted = true, Confirm = "Block {count} item(s)?")]
    public void Block(IQueryable<Item> selected)
    {
        foreach (var item in selected)
            item.Blocked = true;
    }
}
