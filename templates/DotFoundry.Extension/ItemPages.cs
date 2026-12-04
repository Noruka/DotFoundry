using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Template;

/// <summary>Lista: columnas sobre el Data Grid, siempre paginada (páginas o desplazamiento infinito).</summary>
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

    // Una acción sobre la selección: botón propio en la barra (Promoted), con
    // confirmación. Las filas que devuelve IQueryable<Item> se rastrean: lo que se les cambie se guarda al terminar.
    [PageAction("Block", Icon = "ban", Promoted = true, Confirm = "Block {count} item(s)?")]
    public void Block(IQueryable<Item> selected)
    {
        foreach (var item in selected)
            item.Blocked = true;
    }
}

/// <summary>Ficha: grupos de campos con CRUD.</summary>
[Page, Caption("Item Card")]
public class ItemCard : CardPage<Item>
{
    protected override void Build(CardBuilder<Item> card)
    {
        card.Group("General", g =>
        {
            g.Field(i => i.No);
            g.Field(i => i.Description);
            g.Field(i => i.CategoryCode);
            g.Field(i => i.Blocked);
        });
        card.Group("Pricing", g => g.Field(i => i.UnitPrice).Control(FieldControl.Currency));
    }

    // Una acción sobre la fila de la ficha (la ficha guarda antes sus cambios) que además abre la lista encima.
    [PageAction("Toggle blocked", Icon = "ban", Promoted = true)]
    public void ToggleBlocked(Item item, ActionContext<Item> context)
    {
        item.Blocked = !item.Blocked;
        context.Message(item.Blocked ? T("Item blocked.") : T("Item unblocked."));
    }

    [PageAction("All items", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenList(ActionContext<Item> context) => context.Open<ItemList>();
}

[Page(UsageCategory.Lists), Caption("Item Categories")]
public class ItemCategoryList : ListPage<ItemCategory>
{
    protected override void Build(ListBuilder<ItemCategory> list)
    {
        list.Column(c => c.Code).Width(120);
        list.Column(c => c.Description);
        list.Column(c => c.ItemCount);           // calculado: solo lectura, se ordena y filtra en SQL
        list.CardPage<ItemCategoryCard>();
        list.OrderBy(c => c.Code);
    }
}

[Page, Caption("Item Category Card")]
public class ItemCategoryCard : CardPage<ItemCategory>
{
    protected override void Build(CardBuilder<ItemCategory> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.Code);
            g.Field(c => c.Description);
            g.Field(c => c.ItemCount);
        });
    }
}
