using DotFoundry.Pages;
using DotFoundry.Reports;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

// DelayedInsert: a new account is numbered and inserted when the user leaves the card or adds its first contact, not
// when the first field is typed. Embeddable: another application opens it read-only with the link from the API's
// embedLink action.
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
        // Follows the contact selected in the contacts part; with no row selected it prompts for one.
        card.FactBox<ContactDetailsFactBox>().Caption("Selected contact").FromPart<AccountContactsPart>();
        card.ChangeLog();
    }

    [PageAction("New opportunity", Icon = Icon.CirclePlus, Promoted = true, Permission = "northwind_crm.opportunity:Insert")]
    public async Task NewOpportunity(Account account, ActionContext<Account> context)
    {
        // The "Opportunity Nos." series assigns the number on insert; the months to close come from the CRM setup.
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
    /// Queues a welcome email to the account from the CRM setup's email account and logs it as an activity. Both run in
    /// the action's transaction: if anything fails, neither the email nor the activity is kept.
    /// </summary>
    [PageAction("Send welcome email", Icon = Icon.Mail, Promoted = true, Enabled = nameof(HasEmail), Permission = "Modify",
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

    [PageAction("Log call", Icon = Icon.Phone, Promoted = true, Tooltip = "Adds a call done today to the activities")]
    public void LogCall(Account account, ActionContext<Account> context)
    {
        context.Data.Add(new Activity { AccountNo = account.No, Type = ActivityType.Call, Subject = "Call", Done = true, Owner = context.User.DisplayName });
        context.Message(T("Call with {0} logged.", account.Name));
    }
}
