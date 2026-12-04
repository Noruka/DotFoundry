using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Page(UsageCategory.Documents), Caption("Sales Invoices")]
public class SalesInvoiceList : ListPage<SalesInvoice>
{
    protected override void Build(ListBuilder<SalesInvoice> list)
    {
        list.Column(i => i.No).Width(120);
        list.Column(i => i.CustomerNo).Width(140);
        list.Column(i => i.CustomerName);        // calculado (Lookup): se ordena y se filtra en SQL como cualquier otro
        list.Column(i => i.PostingDate);
        list.Column(i => i.Amount).Format("N2");
        list.Column(i => i.Open);
        list.CardPage<SalesInvoiceCard>();
        list.OrderBy(i => i.PostingDate, descending: true);
        list.Paging(PagingMode.Pages, 20);
    }
}

[Page, Caption("Sales Invoice Card")]
public class SalesInvoiceCard : CardPage<SalesInvoice>
{
    protected override void Build(CardBuilder<SalesInvoice> card)
    {
        card.Group("General", g =>
        {
            g.Field(i => i.No);
            g.Field(i => i.CustomerNo);          // lookup: Combobox con búsqueda paginada sobre Customer
            g.Field(i => i.CustomerName);        // calculado: solo lectura
            g.Field(i => i.PostingDate);
            g.Field(i => i.Open);
        });
        card.Group("Amounts", g => g.Field(i => i.Amount).Control(FieldControl.Currency));
    }
}
