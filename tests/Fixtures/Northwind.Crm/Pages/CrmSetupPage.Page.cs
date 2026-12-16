using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>CRM setup (<c>/crm-setup</c>): always its single row, with no New or Delete.</summary>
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

    /// <summary>The wizard with the same values, step by step.</summary>
    [PageAction("Setup wizard", Icon = Icon.WandSparkles, Promoted = true, Area = ActionArea.Navigation)]
    public void OpenWizard(ActionContext<CrmSetup> context) => context.Open<CrmSetupWizard>();
}
