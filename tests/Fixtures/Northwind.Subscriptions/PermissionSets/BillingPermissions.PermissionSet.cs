using Northwind.Crm;
using DotFoundry.Security;

namespace Northwind.Subscriptions;

[PermissionSet("NW-BILLING", "Northwind Subscriptions: billing")]
public sealed class BillingPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .AllTables(TablePermission.All).AllPages().AllReports()
        .Table<Account>(TablePermission.Read).Page<AccountList>().Page<AccountCard>();
}
