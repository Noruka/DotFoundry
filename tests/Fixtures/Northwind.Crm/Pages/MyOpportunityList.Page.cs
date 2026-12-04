using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>
/// The opportunities of the user who opens the page (<see cref="IOnOpenPage"/>): the owner filter is hidden and cannot be
/// removed; the "open" filter shows on its column and can be removed.
/// </summary>
[Page(UsageCategory.Lists), Caption("My Opportunities")]
public class MyOpportunityList : ListPage<Opportunity>, IOnOpenPage
{
    public Task OnOpenPageAsync(OpenPageContext context)
    {
        context.SetFilter<Opportunity>(o => o.Owner, context.User.UserCode ?? "''");
        context.SetDefaultFilter<Opportunity>(o => o.Closed, "No");
        return Task.CompletedTask;
    }

    protected override void Build(ListBuilder<Opportunity> list)
    {
        list.Column(o => o.No).Width(130);
        list.Column(o => o.Title);
        list.Column(o => o.AccountName);
        list.Column(o => o.Stage).Control(FieldControl.Badge).Width(130);
        list.Column(o => o.Amount).Format("N0").Total();
        list.Column(o => o.ExpectedClose);
        list.Column(o => o.Closed);
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
    }
}
