using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// CRM setup, a single row per company: the series that number accounts and opportunities and the defaults for a new
/// opportunity. Edited at <c>/crm-setup</c>.
/// </summary>
[Table("crm_setup"), Caption("CRM Setup")]
public class CrmSetup : SetupTable, IValidations<CrmSetup>
{
    [MaxLength(20)]
    [Field("account_nos"), Caption("Account Nos.")]
    [NoSeriesCode]
    public string? AccountNos { get; set; }

    [MaxLength(20)]
    [Field("opportunity_nos"), Caption("Opportunity Nos.")]
    [NoSeriesCode]
    public string? OpportunityNos { get; set; }

    /// <summary>Months until the expected close of a new opportunity.</summary>
    [Field("default_close_months"), Caption("Default Close (months)")]
    public int DefaultCloseMonths { get; set; } = 1;

    /// <summary>The environment email account the CRM sends from; empty uses the default.</summary>
    [MaxLength(20), DotFoundry.Email.EmailAccountCode]
    [Field("email_account"), Caption("Email Account")]
    public string? EmailAccount { get; set; }

    public static void Validations(ValidationBuilder<CrmSetup> v)
    {
        v.RuleFor(x => x.DefaultCloseMonths).GreaterThanOrEqualTo(1).WithMessage(T("An opportunity closes at least one month ahead."));
    }
}
