using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Credit limit")]
public class CreditLimitCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Sum(c => c.CreditLimit)
        .Format("N0")
        .Icon(Icon.Wallet)
        .Description("Total granted")
        .OpensPage<CustomerList>();
}
