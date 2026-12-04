using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Caption("Closing soon")]
public class ClosingSoonList : ListWidget<Opportunity>
{
    protected override void Build(ListWidgetBuilder<Opportunity> list)
    {
        list.Where(o => o.Closed, FilterOperator.IsFalse);
        list.Column(o => o.Title);
        list.Column(o => o.Amount).Format("N0");
        list.Column(o => o.ExpectedClose);
        list.OrderBy(o => o.ExpectedClose).Take(6);
    }
}
