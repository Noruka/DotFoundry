using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Page, Caption("Customer Link Card")]
public class CustomerLinkCard : CardPage<CustomerLink>
{
    protected override void Build(CardBuilder<CustomerLink> card)
    {
        card.Group("General", g =>
        {
            g.Field(l => l.FromNo);          // lookup with search over customers
            g.Field(l => l.ToNo);
            g.Field(l => l.Kind).Control(FieldControl.ToggleGroup);
            g.Field(l => l.Description).FullWidth();
        });
    }
}
