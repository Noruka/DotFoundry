using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Page, Caption("Customer Contact Card")]
public class CustomerContactCard : CardPage<CustomerContact>
{
    protected override void Build(CardBuilder<CustomerContact> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.CustomerNo);
            g.Field(c => c.Name);
            g.Field(c => c.Email);
            g.Field(c => c.Phone);
            g.Field(c => c.Primary);
        });
    }
}
