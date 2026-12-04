using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

[Caption("Customers")]
public class CustomersCue : CueWidget<Customer>
{
    protected override void Build(CueBuilder<Customer> cue) => cue
        .Icon("users")
        .Description("All customers")
        .OpensPage<CustomerList>();
}
