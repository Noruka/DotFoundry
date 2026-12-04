using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Profile("NW SUPPORT", Caption = "Support agent"), Caption("Support Agent")]
public class SupportAgentRoleCenter : RoleCenter
{
    protected override void Build(RoleCenterBuilder roleCenter)
    {
        roleCenter.Widget<NewTicketsCue>();
        roleCenter.Widget<OpenTicketsCue>();
        roleCenter.Widget<BreachedTicketsCue>();
        roleCenter.Widget<ResolvedThisWeekCue>();
        roleCenter.Widget<OldestTicketsList>().Size(6, 8);
        roleCenter.Widget<TicketsByPriorityChart>().Size(3, 8);
        roleCenter.Widget<TicketsByChannelChart>().Size(3, 8);
    }
}
