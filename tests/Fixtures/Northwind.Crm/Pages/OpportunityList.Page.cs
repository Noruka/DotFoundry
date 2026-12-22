using DotFoundry.Events;
using DotFoundry.Linq;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

[Page(UsageCategory.Lists), Caption("Opportunities")]
public class OpportunityList : ListPage<Opportunity>, IAfterGetRecord<Opportunity>
{
    /// <summary>Days left to the expected close (negative when past), computed per row as the list loads.</summary>
    [PageVariable, Caption("Days to Close")]
    public int? DaysToClose { get; set; }

    public Task OnAfterGetRecordAsync(Opportunity opportunity, RecordContext context)
    {
        DaysToClose = opportunity.Closed || opportunity.ExpectedClose is not { } close ? null : close.DayNumber - context.Today.DayNumber;
        return Task.CompletedTask;
    }

    protected override void Build(ListBuilder<Opportunity> list)
    {
        list.Column(o => o.No).Width(130);
        list.Column(o => o.Title);
        list.Column(o => o.AccountName);
        list.Column(o => o.Stage).Control(FieldControl.Badge).Width(130);
        list.Column(o => o.Amount).Format("N0").Total();
        list.Column(o => o.Probability).Control(FieldControl.Progress).Width(120).Total(TotalKind.Average);
        list.Column(o => o.WeightedAmount).Format("N0").Total();
        list.Column(o => o.ExpectedClose).Style<Opportunity>(o => o.IsOverdue(DateOnly.FromDateTime(DateTime.UtcNow)) ? FieldStyle.Unfavorable : FieldStyle.Standard);
        list.Variable(() => DaysToClose).Width(120);
        list.Column(o => o.Owner);
        list.FilterField(o => o.Closed);
        // In "Edit list" a closed opportunity cannot be changed (the server checks it too).
        list.Editable(o => !o.Closed);
        list.View("Open", v => v.Where(o => o.Closed, "No"));
        list.View("Overdue", v => v.Where(o => o.Closed, "No").Where(o => o.ExpectedClose, "..t-1D"));
        list.View("Closing this month", v => v.Where(o => o.Closed, "No").Where(o => o.ExpectedClose, "-CM..CM"));
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
        // Below the table, a row for the selected opportunity: its activities and a summary side by side; the left pane
        // shows its account statistics.
        list.Content(c => c.Row("Selected", r =>
        {
            r.Part<OpportunityActivitiesPart>().Caption("Activities").Span(8).Link<Activity>(a => a.OpportunityNo, o => o.No);
            r.Group("Summary", g =>
            {
                g.Field(o => o.Stage);
                g.Field(o => o.ExpectedClose);
                g.Field(o => o.WeightedAmount).Format("N0");
                g.Field(o => o.Owner);
            }).Columns(1).Span(4);
        }));
        list.Start(s => s.Part<AccountStatisticsFactBox>().Caption("Account").Link<Account>(a => a.No, o => o.AccountNo));
    }

    [PageAction("Advance stage", Icon = Icon.ChevronsRight, Promoted = true, Permission = "Modify", ShortcutKey = "F8")]
    public void Advance(IQueryable<Opportunity> selected)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var opportunity in selected.Where(o => !o.Closed))
            if (opportunity.Stage < OpportunityStage.Negotiation)
                opportunity.MoveTo(opportunity.Stage + 1, today);
    }

    [PageAction("Mark as won", Icon = Icon.Trophy, Group = "Close", Confirm = "Close {count} opportunity(ies) as won?", Permission = "Modify")]
    public async Task MarkWon(IQueryable<Opportunity> selected, ActionContext<Opportunity> context, IEventPublisher events)
        => await OpportunityClosing.WinAsync(selected.ToList(), context, events);

    [PageAction("Mark as lost", Icon = Icon.CircleX, Group = "Close", Destructive = true, Permission = "Modify")]
    public void MarkLost(IQueryable<Opportunity> selected, LoseOptions options) => OpportunityClosing.Lose(selected.ToList(), options);

    /// <summary>Over every open opportunity, with a progress window: Cancel stops it and undoes what it had changed.</summary>
    [PageAction("Reset probabilities", Icon = Icon.RefreshCw, Permission = "Modify", ShortcutKey = "F9",
        Tooltip = "Gives every open opportunity the default probability of its stage.")]
    public async Task ResetProbabilities(ActionContext<Opportunity> context)
    {
        var numbers = await context.Data.Query<Opportunity>().Where(o => !o.Closed).OrderBy(o => o.No).Select(o => o.No).ToListAsync();
        using var progress = context.OpenProgress(T("Resetting probabilities"), numbers.Count);
        var changed = 0;
        // In blocks: one query and one save for every 50 rows, and the window moves on while they run.
        foreach (var block in numbers.Chunk(50))
        {
            foreach (var opportunity in await context.Data.Query<Opportunity>().Where(o => block.Contains(o.No)).OrderBy(o => o.No).ToListAsync())
            {
                progress.Increment(opportunity.No);
                var probability = Opportunity.DefaultProbability(opportunity.Stage);
                if (opportunity.Probability == probability) continue;
                opportunity.Probability = probability;
                opportunity.Recalculate();
                changed++;
            }
        }
        context.Message(T("{0} opportunities updated.", changed));
    }

    [PageAction("Forecast", Icon = Icon.ChartLine, Area = ActionArea.Reports)]
    public void Forecast(ActionContext<Opportunity> context, IPipelineForecast forecast)
    {
        var next = forecast.NextMonths(context.Data.Query<Opportunity>(), 3);
        context.Message(string.Join(" · ", next.Select(m => T("{0:MMM yyyy}: {1:N0}", m.Month, m.Weighted))));
    }
}
