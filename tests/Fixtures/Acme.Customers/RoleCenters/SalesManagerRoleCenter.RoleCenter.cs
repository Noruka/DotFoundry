using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// The sales manager's home page; the default profile of the sample tenant. It places the extension's widgets
/// (<c>Widgets/</c>): each widget is a class with attributes, like a page, and any user can add them to their home page
/// even if their Role Center does not include them.
/// </summary>
[Profile("SALES MANAGER", Caption = "Sales Manager", IsDefault = true), Caption("Sales Manager")]
public class SalesManagerRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<CustomersCue>();
        roleCenter.Widget<BlockedCustomersCue>();
        roleCenter.Widget<NewCustomersCue>();
        roleCenter.Widget<CreditLimitCue>();
        roleCenter.Widget<LatestCustomersList>().Size(5, 7);
        roleCenter.Widget<CustomersByKindChart>().Size(4, 7);
        roleCenter.Widget<SalesLinks>().Size(3, 7);
        roleCenter.Widget<CreditByKindChart>().Size(6, 7);
        roleCenter.Widget<SalesByYearChart>().Size(6, 7);
    }
}
