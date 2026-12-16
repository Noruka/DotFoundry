using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

[Page(UsageCategory.Lists), Caption("Accounts")]
[PageReport(typeof(SalesPipelineReport))]
[PageReport(typeof(AccountListReport))]
public class AccountList : ListPage<Account>
{
    protected override void Build(ListBuilder<Account> list)
    {
        list.Column(a => a.No).Width(110);
        list.Column(a => a.Name);
        list.Column(a => a.Type).Control(FieldControl.Badge).Width(140);
        list.Column(a => a.Industry);
        list.Column(a => a.City);
        list.Column(a => a.Owner);
        list.Column(a => a.OpenPipeline).Format("N0");
        list.Column(a => a.WonAmount).Format("N0");
        list.Column(a => a.LastActivity);
        list.FilterField(a => a.Country);
        list.FilterField(a => a.Tags);
        list.FilterField(a => a.HasOpenOpportunities);
        list.CardPage<AccountCard>();
        list.OrderBy(a => a.Name);
        list.Paging(PagingMode.Pages, 20);
        list.FactBox<AccountStatisticsFactBox>();
        list.FactBox<AccountContactsPart>().Caption("Contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Convert to customer", Icon = Icon.BadgeCheck, Promoted = true, Confirm = "Convert {count} account(s) to customers?", Permission = "Modify")]
    public void ConvertToCustomer(IQueryable<Account> selected, ActionContext<Account> context)
    {
        var converted = 0;
        foreach (var account in selected.Where(a => a.Type == AccountType.Prospect))
        {
            account.Type = AccountType.Customer;
            converted++;
        }
        context.Message(converted == 0 ? T("No prospects in the selection.") : T("{0} account(s) are customers now.", converted));
    }

    [PageAction("Hierarchy", Icon = Icon.Network, Area = ActionArea.Navigation)]
    public void OpenHierarchy(ActionContext<Account> context) => context.Open<AccountHierarchy>();

    [PageAction("Pipeline", Icon = Icon.Funnel, Area = ActionArea.Navigation)]
    public void OpenPipeline(ActionContext<Account> context) => context.Open<OpportunityList>();

    [PageAction("Pipeline summary", Icon = Icon.ChartColumn, Area = ActionArea.Reports)]
    public void PipelineSummary(ActionContext<Account> context)
    {
        var open = context.Data.Query<Opportunity>().Where(o => !o.Closed);
        var total = open.Sum(o => (decimal?)o.Amount) ?? 0;
        var weighted = open.Sum(o => (decimal?)o.WeightedAmount) ?? 0;
        context.Message(T("{0} open opportunities: {1:N0} in total, {2:N0} weighted.", open.Count(), total, weighted));
    }
}
