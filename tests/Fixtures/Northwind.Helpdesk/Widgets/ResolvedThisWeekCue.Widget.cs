using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Caption("Resolved this week")]
public class ResolvedThisWeekCue : CueWidget<Ticket>
{
    protected override void Build(CueBuilder<Ticket> cue) => cue
        .Where(t => t.ResolvedAt, FilterOperator.DateIs, "ThisWeek").Icon(Icon.CircleCheck).Description("Good job").OpensPage<TicketList>();
}
