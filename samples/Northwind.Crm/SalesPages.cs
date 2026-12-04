using DotFoundry.Events;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

// ---- Contactos ----

[Page(UsageCategory.Lists), Caption("Contacts")]
public class ContactList : ListPage<Contact>
{
    protected override void Build(ListBuilder<Contact> list)
    {
        list.Column(c => c.No).Width(90);
        list.Column(c => c.Name);
        list.Column(c => c.AccountName);
        list.Column(c => c.JobTitle);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.Phone).Control(FieldControl.Phone);
        list.Column(c => c.DecisionMaker).Width(120);
        list.FilterField(c => c.OptedOut);
        list.CardPage<ContactCard>();
        list.OrderBy(c => c.Name);
    }

    /// <summary>Baja de comunicaciones comerciales (RGPD) de los contactos seleccionados.</summary>
    [PageAction("Opt out", Icon = "mail-x", Confirm = "Stop marketing e-mails to {count} contact(s)?", Group = "Privacy")]
    public void OptOut(IQueryable<Contact> selected)
    {
        foreach (var contact in selected) contact.OptedOut = true;
    }
}

[Page, Caption("Contact Card")]
public class ContactCard : CardPage<Contact>
{
    protected override void Build(CardBuilder<Contact> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.No);
            g.Field(c => c.Name);
            g.Field(c => c.AccountNo);
            g.Field(c => c.JobTitle);
            g.Field(c => c.DecisionMaker).Control(FieldControl.Checkbox);
        });
        card.Group("Communication", g =>
        {
            g.Field(c => c.Email).Control(FieldControl.Email);
            g.Field(c => c.Phone).Control(FieldControl.Phone);
            g.Field(c => c.OptedOut).Help("The contact asked not to receive marketing communications.");
        });
    }
}

[Page, Caption("Contacts")]
public class AccountContactsPart : ListPartPage<Contact>
{
    protected override void Build(ListBuilder<Contact> list)
    {
        list.Column(c => c.Name);
        list.Column(c => c.JobTitle);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.DecisionMaker).Width(120);
        list.CardPage<ContactCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.Pages, 10);
    }
}

// ---- Oportunidades ----

/// <summary>Un evento de integración que publica el CRM al ganar una oportunidad; Suscripciones lo escucha para abrir una prueba.</summary>
public sealed record OpportunityWon(string OpportunityNo, string AccountNo, decimal Amount) : IIntegrationEvent;

[Page(UsageCategory.Lists), Caption("Opportunities")]
public class OpportunityList : ListPage<Opportunity>, IAfterGetRecord<Opportunity>
{
    /// <summary>Días que faltan para el cierre previsto (negativos si ya pasó), calculados por fila al cargar la lista.</summary>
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
        // En «Edit list» una oportunidad cerrada no se cambia (el servidor también lo comprueba).
        list.Editable(o => !o.Closed);
        list.View("Open", v => v.Where(o => o.Closed, "No"));
        list.View("Overdue", v => v.Where(o => o.Closed, "No").Where(o => o.ExpectedClose, "..t-1D"));
        list.View("Closing this month", v => v.Where(o => o.Closed, "No").Where(o => o.ExpectedClose, "-CM..CM"));
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
        // Debajo de la tabla (25/11/2026), lo de la oportunidad seleccionada en una fila: sus actividades y un resumen, lado a
        // lado; en el panel izquierdo, las estadísticas de su cuenta.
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

    [PageAction("Advance stage", Icon = "chevrons-right", Promoted = true, Permission = "Modify")]
    public void Advance(IQueryable<Opportunity> selected)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var opportunity in selected.Where(o => !o.Closed))
            if (opportunity.Stage < OpportunityStage.Negotiation)
                opportunity.MoveTo(opportunity.Stage + 1, today);
    }

    [PageAction("Mark as won", Icon = "trophy", Group = "Close", Confirm = "Close {count} opportunity(ies) as won?", Permission = "Modify")]
    public async Task MarkWon(IQueryable<Opportunity> selected, ActionContext<Opportunity> context, IEventPublisher events)
        => await OpportunityClosing.WinAsync(selected.ToList(), context, events);

    [PageAction("Mark as lost", Icon = "circle-x", Group = "Close", Destructive = true, Permission = "Modify")]
    public void MarkLost(IQueryable<Opportunity> selected, LoseOptions options) => OpportunityClosing.Lose(selected.ToList(), options);

    [PageAction("Forecast", Icon = "chart-line", Area = ActionArea.Reports)]
    public void Forecast(ActionContext<Opportunity> context, IPipelineForecast forecast)
    {
        var next = forecast.NextMonths(context.Data.Query<Opportunity>(), 3);
        context.Message(string.Join(" · ", next.Select(m => T("{0:MMM yyyy}: {1:N0}", m.Month, m.Weighted))));
    }
}

/// <summary>
/// El embudo de ventas como tablero (punto 5): una columna por etapa; soltar una tarjeta en otra etapa la valida como la
/// ficha (la probabilidad y el ponderado la siguen). Negociación admite como mucho 8 oportunidades a la vez.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Sales Pipeline")]
public class OpportunityPipeline : KanbanPage<Opportunity>
{
    protected override void Build(KanbanBuilder<Opportunity> board)
    {
        board.Column(o => o.Stage).Limit(OpportunityStage.Negotiation, 8);
        board.Title(o => o.Title).Subtitle(o => o.AccountName);
        board.Field(o => o.ExpectedClose);
        board.Badge(o => o.Amount).Format("N0");
        board.OrderBy(o => o.ExpectedClose);
        board.CardPage<OpportunityCard>();
        board.FactBox<AccountStatisticsFactBox>().Link<Account>(a => a.No, o => o.AccountNo);
    }
}

/// <summary>
/// Las oportunidades de quien la abre (03/12/2026, <see cref="IOnOpenPage"/>): el filtro del comercial está oculto y no se
/// quita; el de «abiertas» se ve en la columna y se puede quitar.
/// </summary>
[Page(UsageCategory.Lists), Caption("My Opportunities")]
public class MyOpportunityList : ListPage<Opportunity>, IOnOpenPage
{
    public Task OnOpenPageAsync(OpenPageContext context)
    {
        context.SetFilter<Opportunity>(o => o.Owner, context.User.UserCode ?? "''");
        context.SetDefaultFilter<Opportunity>(o => o.Closed, "No");
        return Task.CompletedTask;
    }

    protected override void Build(ListBuilder<Opportunity> list)
    {
        list.Column(o => o.No).Width(130);
        list.Column(o => o.Title);
        list.Column(o => o.AccountName);
        list.Column(o => o.Stage).Control(FieldControl.Badge).Width(130);
        list.Column(o => o.Amount).Format("N0").Total();
        list.Column(o => o.ExpectedClose);
        list.Column(o => o.Closed);
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
    }
}

/// <summary>
/// La ficha de una oportunidad, con los triggers de página (03/12/2026): una nueva nace del comercial que la crea y con el
/// cierre previsto a un mes (<see cref="IOnNewRecord{TEntity}"/>); al salir sin importe pregunta
/// (<see cref="IOnQueryClosePage{TEntity}"/>); el título se propone con «…» (<c>AssistEdit</c>); la vista compacta es estado
/// de la página (<see cref="PageStateAttribute"/>) que esconde las actividades pendientes.
/// </summary>
[Page, Caption("Opportunity Card")]
public class OpportunityCard : CardPage<Opportunity>, IAfterGetRecord<Opportunity>, IOnNewRecord<Opportunity>, IOnQueryClosePage<Opportunity>
{
    /// <summary>La vista compacta: se conserva mientras la ficha está abierta.</summary>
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

    /// <summary>El «…» del título: tres propuestas a partir de la cuenta.</summary>
    public async Task SuggestTitle(Opportunity opportunity, PageContext context)
    {
        var account = (await context.Data.FindAsync<Account>(opportunity.AccountNo))?.Name ?? opportunity.AccountNo;
        string[] titles = [T("New business – {0}", account), T("Renewal – {0}", account), T("Upsell – {0}", account)];
        if (await context.StrMenuAsync(titles, 0, T("Choose a title for the opportunity")) is { } chosen)
            opportunity.Title = titles[chosen];
    }

    [PageAction("Compact view", Icon = "minimize-2", Visible = nameof(IsFull))]
    public void CompactView() => Compact = true;

    [PageAction("Full view", Icon = "maximize-2", Visible = nameof(IsCompact))]
    public void FullView() => Compact = false;

    /// <summary>Mover a otra etapa eligiéndola en un menú a mitad de la acción.</summary>
    [PageAction("Move to stage", Icon = "list-ordered", Permission = "Modify", Enabled = nameof(IsOpen))]
    public async Task MoveToStage(Opportunity opportunity, ActionContext<Opportunity> context)
    {
        if (await context.StrMenuAsync<OpportunityStage>(T("Choose the new stage"), opportunity.Stage) is { } stage)
            opportunity.MoveTo(stage, DateOnly.FromDateTime(DateTime.UtcNow));
    }

    [PageVariable, Caption("Open Activities")]
    public int OpenActivities { get; set; }

    /// <summary>Lee otra tabla por fila (la ficha solo tiene una): las actividades pendientes de la oportunidad.</summary>
    public Task OnAfterGetRecordAsync(Opportunity opportunity, RecordContext context)
    {
        OpenActivities = context.Data.Query<Activity>().Count(a => a.OpportunityNo == opportunity.No && !a.Done);
        return Task.CompletedTask;
    }

    /// <summary>Solo una oportunidad abierta se puede ganar.</summary>
    public bool IsOpen(Opportunity opportunity) => !opportunity.Closed;

    protected override void Build(CardBuilder<Opportunity> card)
    {
        // Una oportunidad cerrada es de solo lectura (el Editable de la página); el servidor rechaza el cambio.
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

    [PageAction("Mark as won", Icon = "trophy", Promoted = true, Permission = "Modify", Enabled = nameof(IsOpen))]
    public async Task MarkWon(Opportunity opportunity, ActionContext<Opportunity> context, IEventPublisher events)
    {
        // Una pregunta a mitad de la acción, antes de escribir nada (después ya no se puede).
        if (opportunity.Amount == 0 && !await context.ConfirmAsync(T("The opportunity has no amount. Mark it as won anyway?"), false))
            return;
        await OpportunityClosing.WinAsync([opportunity], context, events);
    }
}

[Page, Caption("Opportunities")]
public class AccountOpportunitiesPart : ListPartPage<Opportunity>
{
    protected override void Build(ListBuilder<Opportunity> list)
    {
        list.Column(o => o.No).Width(130);
        list.Column(o => o.Title);
        list.Column(o => o.Stage).Control(FieldControl.Badge);
        list.Column(o => o.Amount).Format("N0").Total();
        list.Column(o => o.ExpectedClose);
        list.ShowCount();
        list.CardPage<OpportunityCard>();
        list.OrderBy(o => o.ExpectedClose);
        list.Paging(PagingMode.Pages, 10);
    }
}

/// <summary>Cierre de oportunidades compartido por la lista y la ficha: cierra, avisa y publica <see cref="OpportunityWon"/>.</summary>
internal static class OpportunityClosing
{
    /// <summary>Cierra como perdidas las que siguen abiertas, con la fecha de cierre de las opciones.</summary>
    public static void Lose(IReadOnlyList<Opportunity> opportunities, LoseOptions options)
    {
        foreach (var opportunity in opportunities.Where(o => !o.Closed))
            opportunity.MoveTo(OpportunityStage.Lost, options.ClosedOn);
    }

    public static async Task WinAsync(IReadOnlyList<Opportunity> opportunities, ActionContext<Opportunity> context, IEventPublisher events)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var won = 0;
        foreach (var opportunity in opportunities.Where(o => !o.Closed))
        {
            opportunity.MoveTo(OpportunityStage.Won, today);
            var account = context.Data.Query<Account>().First(a => a.No == opportunity.AccountNo);
            if (account.Type == AccountType.Prospect) account.Type = AccountType.Customer;
            await events.PublishAsync(new OpportunityWon(opportunity.No, opportunity.AccountNo, opportunity.Amount), context.CancellationToken);
            won++;
        }
        context.Message(won == 0 ? T("Nothing to close: the opportunities were already closed.") : T("{0} opportunity(ies) won. Congratulations!", won));
    }
}

// ---- Actividades: se crean en línea, como las líneas de un documento ----

[Page(UsageCategory.Tasks, DelayedInsert = true), Caption("Activities")]
public class ActivityList : ListPage<Activity>
{
    protected override void Build(ListBuilder<Activity> list)
    {
        list.Column(a => a.EntryNo).Width(90);
        list.Column(a => a.Date).Width(130);
        list.Column(a => a.Type).Width(120);
        list.Column(a => a.AccountNo).Width(200);
        list.Column(a => a.RelatedType).Width(140);
        list.Column(a => a.RelatedNo).Width(160);
        list.Column(a => a.Subject);
        list.Column(a => a.Owner);
        list.Column(a => a.Done).Width(90);
        list.OrderBy(a => a.Date, descending: true);
    }

    [PageAction("Mark done", Icon = "check", Promoted = true)]
    public void MarkDone(IQueryable<Activity> selected)
    {
        foreach (var activity in selected) activity.Done = true;
    }
}

[Page(DelayedInsert = true), Caption("Activities")]
public class AccountActivitiesPart : ListPartPage<Activity>
{
    protected override void Build(ListBuilder<Activity> list)
    {
        list.Column(a => a.Date).Width(130);
        list.Column(a => a.Type).Width(120);
        list.Column(a => a.Subject);
        list.Column(a => a.Done).Width(90);
        list.OrderBy(a => a.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}

[Page(DelayedInsert = true), Caption("Activities")]
public class OpportunityActivitiesPart : ListPartPage<Activity>
{
    protected override void Build(ListBuilder<Activity> list)
    {
        list.Column(a => a.Date).Width(130);
        list.Column(a => a.Type).Width(110);
        list.Column(a => a.Subject);
        list.Column(a => a.Done).Width(80);
        list.OrderBy(a => a.Date, descending: true);
        list.Paging(PagingMode.Pages, 10);
    }
}
