using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// Sets up the CRM in four steps: welcome, numbering, opportunities and email (only if the CRM sends email). Opens
/// with the current values of <see cref="CrmSetup"/>, and on finish writes them and opens the setup page.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Set up CRM")]
public class CrmSetupWizard : WizardPage<CrmSetupWizardState>
{
    protected override void Build(WizardBuilder<CrmSetupWizardState> wizard)
    {
        wizard.Step("Welcome", s => s
            .Icon(Icon.Sparkles)
            .Text("This guide sets up the CRM: how accounts and opportunities are numbered, when a new opportunity is expected to close and which email account the CRM writes from.")
            .Text("Nothing is saved until you finish."));
        wizard.Step("Numbering", s =>
        {
            s.Icon(Icon.ListOrdered).Description("Number series");
            s.Field(x => x.AccountNos).Help("Series that numbers new accounts.");
            s.Field(x => x.OpportunityNos).Help("Series that numbers new opportunities.");
            s.Validate(x => string.IsNullOrEmpty(x.AccountNos) ? "Choose the series for accounts." : null);
        });
        wizard.Step("Opportunities", s =>
        {
            s.Icon(Icon.Handshake).Description("Defaults");
            s.Field(x => x.DefaultCloseMonths).Control(FieldControl.Stepper).Range(1, 24);
            s.Field(x => x.SendEmail);
        });
        wizard.Step("Email", s =>
        {
            s.Icon(Icon.Mail).Optional().When(x => x.SendEmail);
            s.Field(x => x.EmailAccount).Help("The email account the CRM writes from. Empty: the default account of the environment.");
        });
        wizard.FinishCaption("Save setup");
    }

    protected override async Task OnOpenAsync(CrmSetupWizardState state, WizardContext context)
    {
        var setup = await context.Data.SetupAsync<CrmSetup>();
        state.AccountNos = setup.AccountNos;
        state.OpportunityNos = setup.OpportunityNos;
        state.DefaultCloseMonths = setup.DefaultCloseMonths;
        state.EmailAccount = setup.EmailAccount;
        state.SendEmail = !string.IsNullOrEmpty(setup.EmailAccount);
    }

    protected override Task OnNextAsync(string step, CrmSetupWizardState state, WizardContext context)
    {
        if (step == "Opportunities" && state.DefaultCloseMonths is < 1 or > 24)
            throw new PlatformException(T("An opportunity closes between one and 24 months ahead."));
        return Task.CompletedTask;
    }

    protected override async Task FinishAsync(CrmSetupWizardState state, WizardContext context)
    {
        var setup = await context.Data.SetupAsync<CrmSetup>();
        setup.AccountNos = state.AccountNos;
        setup.OpportunityNos = state.OpportunityNos;
        setup.DefaultCloseMonths = state.DefaultCloseMonths;
        setup.EmailAccount = state.SendEmail ? state.EmailAccount : null;
        await context.Data.SaveChangesAsync(context.CancellationToken);
        context.Message(T("The CRM is set up."));
        context.Open<CrmSetupPage>();
    }
}
