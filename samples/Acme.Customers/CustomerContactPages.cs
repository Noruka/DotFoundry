using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// Subpágina de lista de contactos: se coloca en la ficha del cliente (contenido) y en el panel lateral de la lista de
/// clientes, enlazada por <c>CustomerNo = Customer.No</c>. Un contacto nuevo creado desde ella nace con ese número.
/// </summary>
[Page, Caption("Contacts")]
public class CustomerContactsPart : ListPartPage<CustomerContact>
{
    protected override void Build(ListBuilder<CustomerContact> list)
    {
        list.Column(c => c.Name);
        list.Column(c => c.Email);
        list.Column(c => c.Phone).Width(140);
        list.Column(c => c.Primary).Width(90);
        list.CardPage<CustomerContactCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.Pages, 10);
    }
}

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

/// <summary>FactBox con los datos de crédito del cliente actual (la misma tabla que la página anfitriona: el registro en curso).</summary>
[Page, Caption("Customer Details")]
public class CustomerDetailsFactBox : FactBoxPage<Customer>
{
    protected override void Build(FactBoxBuilder<Customer> factBox)
    {
        factBox.Field(c => c.Status);                                   // insignia con el estilo del valor
        factBox.Field(c => c.Kind);
        factBox.Field(c => c.CreditLimit).Format("N2");
        factBox.Field(c => c.Satisfaction).Control(FieldControl.Progress);
        factBox.Field(c => c.Blocked);
        factBox.Field(c => c.CustomerSince);
        factBox.Field(c => c.LastContactAt);
        factBox.Field(c => c.No).Caption("Barcode").Control(FieldControl.Barcode);   // Code 128 del número de cliente
        factBox.Field(c => c.Website).Control(FieldControl.QrCode);
    }
}
