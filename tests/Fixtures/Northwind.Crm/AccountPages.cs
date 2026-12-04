using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

[Page(UsageCategory.Lists), Caption("Accounts")]
[PageReport(typeof(SalesPipelineReport))]
[PageReport(typeof(AccountListReport))]
public class AccountList : ListPage<Account>
{
    protected override void Build(ListBuilder<Account> list)
    {
        list.Column(a => a.No).Width(110);
        list.Column(a => a.Name);
        list.Column(a => a.Type).Control(FieldControl.Badge).Width(140);
        list.Column(a => a.Industry);
        list.Column(a => a.City);
        list.Column(a => a.Owner);
        list.Column(a => a.OpenPipeline).Format("N0");
        list.Column(a => a.WonAmount).Format("N0");
        list.Column(a => a.LastActivity);
        list.FilterField(a => a.Country);
        list.FilterField(a => a.Tags);
        list.FilterField(a => a.HasOpenOpportunities);
        list.CardPage<AccountCard>();
        list.OrderBy(a => a.Name);
        list.Paging(PagingMode.Pages, 20);
        list.FactBox<AccountStatisticsFactBox>();
        list.FactBox<AccountContactsPart>().Caption("Contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Convert to customer", Icon = "badge-check", Promoted = true, Confirm = "Convert {count} account(s) to customers?", Permission = "Modify")]
    public void ConvertToCustomer(IQueryable<Account> selected, ActionContext<Account> context)
    {
        var converted = 0;
        foreach (var account in selected.Where(a => a.Type == AccountType.Prospect))
        {
            account.Type = AccountType.Customer;
            converted++;
        }
        context.Message(converted == 0 ? T("No prospects in the selection.") : T("{0} account(s) are customers now.", converted));
    }

    [PageAction("Hierarchy", Icon = "network", Area = ActionArea.Navigation)]
    public void OpenHierarchy(ActionContext<Account> context) => context.Open<AccountHierarchy>();

    [PageAction("Pipeline", Icon = "funnel", Area = ActionArea.Navigation)]
    public void OpenPipeline(ActionContext<Account> context) => context.Open<OpportunityList>();

    [PageAction("Pipeline summary", Icon = "chart-column", Area = ActionArea.Reports)]
    public void PipelineSummary(ActionContext<Account> context)
    {
        var open = context.Data.Query<Opportunity>().Where(o => !o.Closed);
        var total = open.Sum(o => (decimal?)o.Amount) ?? 0;
        var weighted = open.Sum(o => (decimal?)o.WeightedAmount) ?? 0;
        context.Message(T("{0} open opportunities: {1:N0} in total, {2:N0} weighted.", open.Count(), total, weighted));
    }
}

// Inserción diferida (DelayedInsert): la cuenta nueva no se numera ni se inserta al escribir el primer campo, sino al salir
// de la ficha o al añadir su primer contacto. Incrustable (13/11/2026): otra
// aplicación la abre de solo lectura con el enlace que da la acción embedLink de la API.
[Page(DelayedInsert = true, Access = PageAccess.Embedded), Caption("Account Card")]
[PageReport(typeof(SalesPipelineReport), Promoted = true)]
public class AccountCard : CardPage<Account>
{
    protected override void Build(CardBuilder<Account> card)
    {
        card.Layout(CardLayout.FastTabs);
        card.Group("General", g =>
        {
            g.Field(a => a.No);
            g.Field(a => a.Name).Importance(Importance.Promoted);
            g.Field(a => a.Type).Control(FieldControl.ToggleGroup).Importance(Importance.Promoted);
            g.Field(a => a.Industry);
            g.Field(a => a.ParentNo).Help("The account this one belongs to (a group or holding).");
            g.Field(a => a.Owner).Importance(Importance.Promoted);
            g.Field(a => a.Rating).Control(FieldControl.Rating).Range(0, 5);
            g.Field(a => a.Tags).Control(FieldControl.Tags).Placeholder("Add a tag…");
        });
        card.Group("Communication", g =>
        {
            g.Field(a => a.Email).Control(FieldControl.Email);
            g.Field(a => a.Phone).Control(FieldControl.Phone);
            g.Field(a => a.Website).Control(FieldControl.Url);
            g.Field(a => a.City);
            g.Field(a => a.Country).Control(FieldControl.Masked).Mask("AA").Help("Two-letter ISO code.");
        });
        card.Group("Company size", g =>
        {
            g.Collapsed();
            g.Field(a => a.Employees).Control(FieldControl.Stepper).Range(0, 1_000_000, 10);
            g.Field(a => a.AnnualRevenue).Control(FieldControl.Currency);
        });
        card.Group("Pipeline", g =>
        {
            g.Field(a => a.OpenPipeline).Format("N2").Importance(Importance.Promoted);
            g.Field(a => a.WonAmount).Format("N2");
            g.Field(a => a.OpportunityCount);
            g.Field(a => a.AverageDeal).Format("N2");
            g.Field(a => a.LastActivity);
        });
        card.Group("Notes", g =>
        {
            g.Columns(1).Collapsed();
            g.Field(a => a.Notes).Control(FieldControl.Markdown);
        });
        card.Part<AccountContactsPart>().Caption("Contacts").Link<Contact>(c => c.AccountNo, a => a.No);
        card.Part<AccountOpportunitiesPart>().Caption("Opportunities").Link<Opportunity>(o => o.AccountNo, a => a.No);
        card.Part<AccountActivitiesPart>().Caption("Activities").Link<Activity>(x => x.AccountNo, a => a.No);
        card.FactBox<AccountStatisticsFactBox>();
        // Sigue al contacto elegido en la subpágina de contactos (FromPart, 25/11/2026); sin fila elegida, lo pide.
        card.FactBox<ContactDetailsFactBox>().Caption("Selected contact").FromPart<AccountContactsPart>();
        // Los últimos cambios de la cuenta en un FactBox (registro de cambios, 20/11/2026).
        card.ChangeLog();
    }

    [PageAction("New opportunity", Icon = "circle-plus", Promoted = true, Permission = "northwind_crm.opportunity:Insert")]
    public async Task NewOpportunity(Account account, ActionContext<Account> context)
    {
        // El número lo da la serie «Opportunity Nos.» al añadir; los meses hasta el cierre, la configuración del CRM.
        var setup = await context.Data.SetupAsync<CrmSetup>();
        var opportunity = new Opportunity
        {
            AccountNo = account.No,
            Title = $"New deal with {account.Name}",
            Owner = account.Owner,
            ExpectedClose = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(setup.DefaultCloseMonths),
        };
        context.Data.Add(opportunity);
        context.Open<OpportunityCard>(opportunity);
    }

    /// <summary>
    /// Encola un correo de bienvenida a la cuenta en el buzón de la configuración del CRM (03/12/2026) y lo apunta en las
    /// actividades. Va en la transacción de la acción: si algo falla, ni correo ni actividad.
    /// </summary>
    [PageAction("Send welcome email", Icon = "mail", Promoted = true, Enabled = nameof(HasEmail), Permission = "Modify",
        Tooltip = "Queues a welcome email to the account; the email outbox sends it.")]
    public async Task SendWelcome(Account account, ActionContext<Account> context, DotFoundry.Email.IEmail email)
    {
        var setup = await context.Data.SetupAsync<CrmSetup>();
        var entry = await email.EnqueueAsync(new DotFoundry.Email.EmailMessage
        {
            To = [account.Email!],
            Subject = T("Welcome to Northwind, {0}", account.Name),
            Body = $"<p>{T("Hello {0},", account.Name)}</p><p>{T("Thank you for working with Northwind. Your account number is {0}.", account.No)}</p>",
            IsHtml = true,
            Source = account,
        }, setup.EmailAccount, context.CancellationToken);
        context.Data.Add(new Activity { AccountNo = account.No, Type = ActivityType.Email, Subject = T("Welcome email"), Done = true, Owner = context.User.DisplayName });
        context.Message(T("Welcome email {0} queued.", entry));
    }

    public bool HasEmail(Account account) => !string.IsNullOrWhiteSpace(account.Email);

    [PageAction("Log call", Icon = "phone", Promoted = true, Tooltip = "Adds a call done today to the activities")]
    public void LogCall(Account account, ActionContext<Account> context)
    {
        context.Data.Add(new Activity { AccountNo = account.No, Type = ActivityType.Call, Subject = "Call", Done = true, Owner = context.User.DisplayName });
        context.Message(T("Call with {0} logged.", account.Name));
    }
}

/// <summary>Los datos de contacto de una persona, para el panel derecho de la ficha de cuenta (sigue al contacto elegido).</summary>
[Page, Caption("Contact Details")]
public class ContactDetailsFactBox : FactBoxPage<Contact>
{
    protected override void Build(FactBoxBuilder<Contact> factBox)
    {
        factBox.Field(c => c.Name);
        factBox.Field(c => c.JobTitle);
        factBox.Field(c => c.Email);
        factBox.Field(c => c.Phone);
        factBox.Field(c => c.DecisionMaker);
    }
}

[Page, Caption("Account Statistics")]
public class AccountStatisticsFactBox : FactBoxPage<Account>
{
    protected override void Build(FactBoxBuilder<Account> factBox)
    {
        factBox.Field(a => a.Type);
        factBox.Field(a => a.OpenPipeline).Format("N2");
        factBox.Field(a => a.WonAmount).Format("N2");
        factBox.Field(a => a.OpportunityCount);
        factBox.Field(a => a.HasOpenOpportunities);
        factBox.Field(a => a.AverageDeal).Format("N2");
        factBox.Field(a => a.LastActivity);
        factBox.Field(a => a.ParentName);
        factBox.Field(a => a.Rating).Control(FieldControl.Rating);
    }
}

/// <summary>La jerarquía de cuentas (grupos, filiales) como árbol: un diagrama con <c>Parent</c> sobre la propia tabla.</summary>
[Page(UsageCategory.ReportsAndAnalysis, Access = PageAccess.Embedded), Caption("Account Hierarchy")]
public class AccountHierarchy : DiagramPage<Account>
{
    protected override void Build(DiagramBuilder<Account> diagram)
    {
        diagram.Title(a => a.Name);
        diagram.Subtitle(a => a.No);
        diagram.Icon("building-2");
        diagram.Badge(a => a.Type);
        diagram.Accent(a => a.Type);
        diagram.Field(a => a.City);
        diagram.Field(a => a.OpenPipeline).Format("N0");
        diagram.Parent(a => a.ParentNo);
        diagram.CardPage<AccountCard>();
        diagram.OrderBy(a => a.Name);
        diagram.Direction(DiagramDirection.TopToBottom);
        diagram.NodeSize(DiagramNodeSize.Wide);
        diagram.FactBox<AccountStatisticsFactBox>();
    }
}

/// <summary>La configuración del CRM (<c>/crm-setup</c>): siempre su única fila, sin New ni Delete.</summary>
[Page(UsageCategory.Administration), Caption("CRM Setup")]
public class CrmSetupPage : SetupPage<CrmSetup>
{
    protected override void Build(CardBuilder<CrmSetup> card)
    {
        card.Group("Numbering", g =>
        {
            g.Field(s => s.AccountNos).Help("Series that numbers new accounts.");
            g.Field(s => s.OpportunityNos).Help("Series that numbers new opportunities.");
        });
        card.Group("Opportunities", g => g.Field(s => s.DefaultCloseMonths).Control(FieldControl.Stepper).Range(1, 24));
        card.Group("Email", g => g.Field(s => s.EmailAccount).Help("The email account the CRM writes from. Empty: the default account of the environment."));
    }

    /// <summary>El asistente con los mismos valores, paso a paso (03/12/2026).</summary>
    [PageAction("Setup wizard", Icon = "wand-sparkles", Promoted = true, Area = ActionArea.Navigation)]
    public void OpenWizard(ActionContext<CrmSetup> context) => context.Open<CrmSetupWizard>();
}
