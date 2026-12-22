using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// Opportunity card with page triggers: a new one belongs to the user who creates it and closes in a month
/// (<see cref="IOnNewRecord{TEntity}"/>); leaving with no amount asks first (<see cref="IOnQueryClosePage{TEntity}"/>);
/// the title is suggested with "…" (<c>AssistEdit</c>); the compact view is page state
/// (<see cref="PageStateAttribute"/>) that hides the open activities.
/// </summary>
[Page, Caption("Opportunity Card")]
public class OpportunityCard : CardPage<Opportunity>, IAfterGetRecord<Opportunity>, IOnNewRecord<Opportunity>, IOnQueryClosePage<Opportunity>
{
    /// <summary>Compact view; kept while the card is open.</summary>
    [PageState]
    public bool Compact { get; set; }

    public bool IsCompact() => Compact;
    public bool IsFull() => !Compact;

    public Task OnNewRecordAsync(Opportunity opportunity, Opportunity? previous, PageContext context)
    {
        opportunity.Owner = context.User.UserCode;
        opportunity.ExpectedClose = context.Today.AddDays(30);
        return Task.CompletedTask;
    }

    public async Task<bool> OnQueryClosePageAsync(Opportunity? opportunity, PageContext context)
        => opportunity is not { Closed: false, Amount: 0 } || await context.ConfirmAsync(T("This opportunity has no amount. Leave it like this?"), false);

    /// <summary>The title's "…" button: three suggestions based on the account.</summary>
    public async Task SuggestTitle(Opportunity opportunity, PageContext context)
    {
        var account = (await context.Data.FindAsync<Account>(opportunity.AccountNo))?.Name ?? opportunity.AccountNo;
        string[] titles = [T("New business – {0}", account), T("Renewal – {0}", account), T("Upsell – {0}", account)];
        if (await context.StrMenuAsync(titles, 0, T("Choose a title for the opportunity")) is { } chosen)
            opportunity.Title = titles[chosen];
    }

    [PageAction("Compact view", Icon = Icon.Minimize2, Visible = nameof(IsFull))]
    public void CompactView() => Compact = true;

    [PageAction("Full view", Icon = Icon.Maximize2, Visible = nameof(IsCompact))]
    public void FullView() => Compact = false;

    /// <summary>Moves to another stage picked from a menu in the middle of the action.</summary>
    [PageAction("Move to stage", Icon = Icon.ListOrdered, Permission = "Modify", Enabled = nameof(IsOpen), ShortcutKey = "F8")]
    public async Task MoveToStage(Opportunity opportunity, ActionContext<Opportunity> context)
    {
        if (await context.StrMenuAsync<OpportunityStage>(T("Choose the new stage"), opportunity.Stage) is { } stage)
            opportunity.MoveTo(stage, DateOnly.FromDateTime(DateTime.UtcNow));
    }

    [PageVariable, Caption("Open Activities")]
    public int OpenActivities { get; set; }

    /// <summary>Reads another table per row (the card has only one): the opportunity's open activities.</summary>
    public Task OnAfterGetRecordAsync(Opportunity opportunity, RecordContext context)
    {
        OpenActivities = context.Data.Query<Activity>().Count(a => a.OpportunityNo == opportunity.No && !a.Done);
        return Task.CompletedTask;
    }

    /// <summary>Only an open opportunity can be won.</summary>
    public bool IsOpen(Opportunity opportunity) => !opportunity.Closed;

    protected override void Build(CardBuilder<Opportunity> card)
    {
        // The server rejects changes to a closed opportunity as well.
        card.Editable(o => !o.Closed, "This opportunity is closed and can no longer be changed.");
        card.Group("General", g =>
        {
            g.Field(o => o.No);
            g.Field(o => o.Title).AssistEdit(nameof(SuggestTitle));
            g.Field(o => o.AccountNo);
            g.Field(o => o.ContactNo);
            g.Field(o => o.Owner);
            g.Field(o => o.ExpectedClose);
        });
        card.Group("Stage", g =>
        {
            g.Description("Changing the stage resets the probability to its default.");
            g.Field(o => o.Stage).Control(FieldControl.ToggleGroup).FullWidth();
            g.Field(o => o.Amount).Control(FieldControl.Currency);
            g.Field(o => o.Probability).Control(FieldControl.Slider).Range(0, 100, 5);
            g.Field(o => o.WeightedAmount).Format("N2").ReadOnly();
            g.Field(o => o.Closed).ReadOnly();
            g.Field(o => o.ClosedOn).ReadOnly().Visible((Opportunity o) => o.Closed);
            g.Variable(() => OpenActivities).Visible(nameof(IsFull));
        });
        card.Part<OpportunityActivitiesPart>().Caption("Activities").Link<Activity>(a => a.OpportunityNo, o => o.No).Link<Activity>(a => a.AccountNo, o => o.AccountNo);
    }

    [PageAction("Mark as won", Icon = Icon.Trophy, Promoted = true, Permission = "Modify", Enabled = nameof(IsOpen), ShortcutKey = "F9")]
    public async Task MarkWon(Opportunity opportunity, ActionContext<Opportunity> context, IEventPublisher events)
    {
        // Ask before writing anything: a confirmation is no longer possible after the first write.
        if (opportunity.Amount == 0 && !await context.ConfirmAsync(T("The opportunity has no amount. Mark it as won anyway?"), false))
            return;
        await OpportunityClosing.WinAsync([opportunity], context, events);
    }
}
