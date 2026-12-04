using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

// Asistente «Set up CRM» (03/12/2026): las mismas opciones que la configuración del CRM, paso a paso, con un estado en
// memoria que solo se escribe en CrmSetup al terminar.

/// <summary>El estado del asistente: una tabla virtual sin origen, que no se guarda en ningún sitio.</summary>
[Table("crm_setup_wizard", Type = TableType.Virtual), Caption("Set up CRM")]
public class CrmSetupWizardState : TableEntity
{
    [MaxLength(20)]
    [Field("account_nos"), Caption("Account Nos.")]
    [NoSeriesCode]
    public string? AccountNos { get; set; }

    [MaxLength(20)]
    [Field("opportunity_nos"), Caption("Opportunity Nos.")]
    [NoSeriesCode]
    public string? OpportunityNos { get; set; }

    [Field("default_close_months"), Caption("Default Close (months)")]
    public int DefaultCloseMonths { get; set; } = 1;

    /// <summary>Si el CRM escribe correos: sin marcar, el paso del buzón no se muestra.</summary>
    [Field("send_email"), Caption("Send email from the CRM")]
    public bool SendEmail { get; set; }

    [MaxLength(20), DotFoundry.Email.EmailAccountCode]
    [Field("email_account"), Caption("Email Account")]
    public string? EmailAccount { get; set; }
}

/// <summary>
/// Configura el CRM en cuatro pasos: bienvenida, numeración, oportunidades y correo (solo si el CRM envía correos). Abre
/// con los valores actuales de <see cref="CrmSetup"/> y al terminar los escribe y abre la configuración.
/// </summary>
[Page(UsageCategory.Tasks), Caption("Set up CRM")]
public class CrmSetupWizard : WizardPage<CrmSetupWizardState>
{
    protected override void Build(WizardBuilder<CrmSetupWizardState> wizard)
    {
        wizard.Step("Welcome", s => s
            .Icon("sparkles")
            .Text("This guide sets up the CRM: how accounts and opportunities are numbered, when a new opportunity is expected to close and which email account the CRM writes from.")
            .Text("Nothing is saved until you finish."));
        wizard.Step("Numbering", s =>
        {
            s.Icon("list-ordered").Description("Number series");
            s.Field(x => x.AccountNos).Help("Series that numbers new accounts.");
            s.Field(x => x.OpportunityNos).Help("Series that numbers new opportunities.");
            s.Validate(x => string.IsNullOrEmpty(x.AccountNos) ? "Choose the series for accounts." : null);
        });
        wizard.Step("Opportunities", s =>
        {
            s.Icon("handshake").Description("Defaults");
            s.Field(x => x.DefaultCloseMonths).Control(FieldControl.Stepper).Range(1, 24);
            s.Field(x => x.SendEmail);
        });
        wizard.Step("Email", s =>
        {
            s.Icon("mail").Optional().When(x => x.SendEmail);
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
