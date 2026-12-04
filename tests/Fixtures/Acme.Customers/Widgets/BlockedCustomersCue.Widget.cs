using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Blocked customers")]
public class BlockedCustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Where(c => c.Blocked, FilterOperator.IsTrue)
        .Icon("ban")
        .Description("Need attention")
        .OpensPage<CustomerList>();
}
