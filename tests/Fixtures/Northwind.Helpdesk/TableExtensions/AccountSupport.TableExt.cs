using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

/// <summary>
/// Fields the helpdesk adds to the CRM account without modifying the CRM (a table extension): they live in the companion
/// table <c>northwind_helpdesk.account</c> and are saved with the account.
/// </summary>
[ExtendsTable(typeof(Account))]
public class AccountSupport : TableExtension<Account>, IComputedFields<AccountSupport>
{
    [Field("support_tier"), Caption("Support Tier")]
    public SupportTier SupportTier { get; set; } = SupportTier.Basic;

    [MaxLength(80)]
    [Field("support_email"), Caption("Support E-Mail")]
    public string? SupportEmail { get; set; }

    [Field("support_until"), Caption("Support Until")]
    public DateOnly? SupportUntil { get; set; }

    // Relation and FlowFields in the table extension: the CRM account knows nothing about agents or tickets.
    [MaxLength(20)]
    [Field("support_agent"), Caption("Support Agent")]
    [TableRelation(typeof(Agent), DisplayField = nameof(Agent.Name))]
    public string? SupportAgent { get; set; }

    [Field("support_agent_email"), Caption("Agent E-Mail")]
    [Computed]
    public string? SupportAgentEmail { get; set; }

    [Field("open_tickets"), Caption("Open Tickets")]
    [Computed]
    public int OpenTickets { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(SupportEmail) && SupportEmail is { Length: > 0 } && !SupportEmail.Contains('@'))
            throw new FieldValidationException(nameof(SupportEmail), T("That does not look like an e-mail address."));
    }

    public static void Computed(ComputedBuilder<AccountSupport> c)
    {
        c.Field(x => x.SupportAgentEmail).Lookup<Agent>(a => a.Email, (x, a) => a.Code == x.SupportAgent);
        c.Field(x => x.OpenTickets).Count<Ticket>((x, t) => t.AccountNo == x.Base().No && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed);
    }
}
