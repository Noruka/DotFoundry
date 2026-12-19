# Permission sets in code

**English** · [Español](../es/sdk/permissions.md)

Users get permissions through roles, and roles through permission sets. An extension declares its own permission sets
in code, so the administrator only has to assign them to roles; it can also give its code indirect permissions that
apply only while that code runs. How users, roles and checks work is in [Security](../security.md).

```csharp
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All).AllPages();                            // this extension's
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
```

A set also grants **indirect** permissions: `permissions.Indirect<CustLedgerEntry>(TablePermission.Read |
TablePermission.Insert)` only applies inside the code that declares it with `[IndirectPermission]`:

```csharp
[IndirectPermission<CustLedgerEntry>(TablePermission.Insert | TablePermission.Read)]
[PageAction("Post", Area = ActionArea.Process)]
public async Task PostAsync(ActionContext<SalesInvoice> context, IDataContext data) { … }
```

An extension's code reads and writes with the permissions of whoever is acting plus those indirect ones (actions,
subscribers, jobs and table hooks; `[IndirectPermission]` on the class applies to all its methods and on a table to its
hooks); installation and upgrade steps can do everything. Details in [security](../security.md#permissions-in-code).

When the extension is installed or upgraded, the set appears on the **Permission sets** page as a **system** set (it is
not edited or deleted by hand; a new version updates it in place) and the administrator assigns it to roles.
`AllTables`/`AllPages` cover the tables (companions too) and pages of the extension itself; a table or page that does not
exist is `DF0055`. A set created by hand with the same code is not touched (a warning is left in the log).
