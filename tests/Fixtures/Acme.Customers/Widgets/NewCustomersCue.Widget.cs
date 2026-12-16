using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("New this month")]
public class NewCustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.SystemCreatedAt, FilterOperator.DateIs, "ThisMonth")
        .Icon(Icon.UserPlus)
        .Description("Created this month")
        .OpensPage<CustomerList>();
}
