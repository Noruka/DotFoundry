using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Wizard state: a virtual table with no source that is never stored.</summary>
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

    /// <summary>Whether the CRM sends email; when cleared, the mailbox step is hidden.</summary>
    [Field("send_email"), Caption("Send email from the CRM")]
    public bool SendEmail { get; set; }

    [MaxLength(20), DotFoundry.Email.EmailAccountCode]
    [Field("email_account"), Caption("Email Account")]
    public string? EmailAccount { get; set; }
}
