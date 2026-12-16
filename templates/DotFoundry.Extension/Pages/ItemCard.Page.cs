using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Template;

/// <summary>A card: groups of fields with CRUD.</summary>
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

    // An action on the card's row (the card saves its changes first).
    [PageAction("Toggle blocked", Icon = Icon.Ban, Promoted = true)]
    public void ToggleBlocked(Item item, ActionContext<Item> context)
    {
        item.Blocked = !item.Blocked;
        context.Message(item.Blocked ? T("Item blocked.") : T("Item unblocked."));
    }

    [PageAction("All items", Icon = Icon.Rows3, Area = ActionArea.Navigation)]
    public void OpenList(ActionContext<Item> context) => context.Open<ItemList>();
}
