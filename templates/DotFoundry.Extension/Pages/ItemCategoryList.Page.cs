using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Template;

[Page(UsageCategory.Lists), Caption("Item Categories")]
public class ItemCategoryList : ListPage<ItemCategory>
{
    protected override void Build(ListBuilder<ItemCategory> list)
    {
        list.Column(c => c.Code).Width(120);
        list.Column(c => c.Description);
        list.Column(c => c.ItemCount);           // calculated: read-only, sorted and filtered in SQL
        list.CardPage<ItemCategoryCard>();
        list.OrderBy(c => c.Code);
    }
}
