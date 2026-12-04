using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page, Caption("Contacts")]
public class AccountContactsPart : ListPartPage<Contact>
{
    protected override void Build(ListBuilder<Contact> list)
    {
        list.Column(c => c.Name);
        list.Column(c => c.JobTitle);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.DecisionMaker).Width(120);
        list.CardPage<ContactCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.Pages, 10);
    }
}
