using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Page, Caption("Agent Card")]
public class AgentCard : CardPage<Agent>
{
    protected override void Build(CardBuilder<Agent> card)
    {
        card.Group("General", g =>
        {
            g.Field(a => a.Code);
            g.Field(a => a.Name);
            g.Field(a => a.Email).Control(FieldControl.Email);
            g.Field(a => a.UserCode).Help("The platform user that works as this agent: «Assign to me» and «My tickets» use it.");
            g.Field(a => a.Team).Control(FieldControl.Radio);
            g.Field(a => a.Active).Control(FieldControl.Switch);
            g.Field(a => a.OpenTickets);
            g.Field(a => a.Photo).Control(FieldControl.Image);
        });
    }
}
