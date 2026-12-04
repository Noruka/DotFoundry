using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page, Caption("Opportunities")]
public class AccountOpportunitiesPart : ListPartPage<Opportunity>
{
    protected override void Build(ListBuilder<Opportunity> list)
    {
        list.Column(o => o.No).Width(130);
        list.Column(o => o.Title);
        list.Column(o => o.Stage).Control(FieldControl.Badge);
        list.Column(o => o.Amount).Format("N0").Total();
        list.Column(o => o.ExpectedClose);
        list.ShowCount();
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
        list.Paging(PagingMode.Pages, 10);
    }
}
