using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Page, Caption("Sales Invoice Card")]
public class SalesInvoiceCard : CardPage<SalesInvoice>
{
    protected override void Build(CardBuilder<SalesInvoice> card)
    {
        card.Group("General", g =>
        {
            g.Field(i => i.No);
            g.Field(i => i.CustomerNo);          // lookup: Combobox with paged search over Customer
            g.Field(i => i.CustomerName);        // FlowField: read-only
            g.Field(i => i.PostingDate);
            g.Field(i => i.Open);
        });
        card.Group("Amounts", g => g.Field(i => i.Amount).Control(FieldControl.Currency));
    }
}
