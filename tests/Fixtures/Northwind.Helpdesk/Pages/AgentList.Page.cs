using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Page(UsageCategory.Administration), Caption("Agents")]
public class AgentList : ListPage<Agent>
{
    protected override void Build(ListBuilder<Agent> list)
    {
        list.Column(a => a.Photo).Control(FieldControl.Image).Width(70);
        list.Column(a => a.Code).Width(110);
        list.Column(a => a.Name);
        list.Column(a => a.Email).Control(FieldControl.Email);
        list.Column(a => a.UserCode).Width(130);
        list.Column(a => a.Team);
        list.Column(a => a.Active).Width(90);
        list.Column(a => a.OpenTickets).Width(130);
        list.CardPage<AgentCard>();
        list.OrderBy(a => a.Name);
    }
}
