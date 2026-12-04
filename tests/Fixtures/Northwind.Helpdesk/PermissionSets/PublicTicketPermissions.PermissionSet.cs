using Northwind.Crm;
using DotFoundry.Security;

namespace Northwind.Helpdesk;

/// <summary>What the Anonymous role needs for the public form: insert tickets and open that page.</summary>
[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>()
        // For the SLA the subscriber computes on ticket creation; never for reading from the page.
        .Indirect<Account>(TablePermission.Read).Indirect<SlaPolicy>(TablePermission.Read);
}
