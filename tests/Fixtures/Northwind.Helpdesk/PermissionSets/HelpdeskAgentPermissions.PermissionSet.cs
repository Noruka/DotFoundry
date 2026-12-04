using Northwind.Crm;
using DotFoundry.Security;

namespace Northwind.Helpdesk;

[PermissionSet("NW-HELPDESK-AGENT", "Northwind Helpdesk: agent")]
public sealed class HelpdeskAgentPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<Ticket>(TablePermission.Read | TablePermission.Insert | TablePermission.Modify)
        .Table<TicketMessage>(TablePermission.Read | TablePermission.Insert)
        .Table<SlaPolicy>(TablePermission.Read)
        .Table<Agent>(TablePermission.Read)
        .Table<AccountSupport>(TablePermission.Read)
        .Table<Account>(TablePermission.Read)
        .Table<Contact>(TablePermission.Read)
        .Table<Activity>(TablePermission.Read | TablePermission.Insert)
        .Page<TicketList>().Page<TicketCard>().Page<TicketMessagesPart>().Page<TicketSlaFactBox>().Page<TicketAccountFactBox>()
        .Page<AccountCard>().Page<AccountList>().Page<AgentList>();
}
