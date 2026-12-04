using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

/// <summary>
/// A support ticket, numbered by PostgreSQL. The due date comes from the account's SLA policy (an <c>OnBeforeInsert</c>
/// subscriber that reads other tables); the SLA job flags overdue tickets.
/// </summary>
[Table("ticket"), Caption("Ticket")]
public class Ticket : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(150)]
    [Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name))]
    public string AccountNo { get; set; } = string.Empty;

    [Field("contact_no"), Caption("Contact No.")]
    [TableRelation(typeof(Contact), DisplayField = nameof(Contact.Name), OnDelete = RelationDelete.SetNull)]
    public int? ContactNo { get; set; }

    [Field("priority"), Caption("Priority")]
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;

    [Field("status"), Caption("Status")]
    public TicketStatus Status { get; set; } = TicketStatus.New;

    /// <summary>Statuses of a finished ticket; any other status is open.</summary>
    public static readonly TicketStatus[] Done = [TicketStatus.Resolved, TicketStatus.Closed];

    /// <summary>"Open" in filter syntax, for FlowFields, widgets and views.</summary>
    public const string OpenFilter = "<>Resolved&<>Closed";

    /// <summary>Whether it is neither resolved nor closed. No column: in a query, filter by status (<c>!Ticket.Done.Contains(t.Status)</c>).</summary>
    public bool IsOpen => !Done.Contains(Status);

    /// <summary>Former boolean copy of the status; <c>[Obsoleted(Removed)]</c> drops the column.</summary>
    [Field("is_open"), Obsoleted(ObsoleteState.Removed, "Use Status: the open tickets are filtered with Ticket.OpenFilter.")]
    public bool IsOpenColumn { get; set; }

    [Field("channel"), Caption("Channel")]
    public TicketChannel Channel { get; set; } = TicketChannel.Email;

    [MaxLength(20)]
    [Field("agent_code"), Caption("Agent")]
    [TableRelation(typeof(Agent), DisplayField = nameof(Agent.Name), OnDelete = RelationDelete.SetNull)]
    public string? AgentCode { get; set; }

    [MaxLength(200)]
    [Field("categories"), Caption("Categories")]
    public string? Categories { get; set; }

    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    [Field("opened_at"), Caption("Opened At")]
    public DateTimeOffset OpenedAt { get; set; }

    [Field("first_response_due"), Caption("First Response Due")]
    public DateTimeOffset? FirstResponseDue { get; set; }

    [Field("due_at"), Caption("Resolution Due")]
    public DateTimeOffset? DueAt { get; set; }

    [Field("first_response_at"), Caption("First Response")]
    public DateTimeOffset? FirstResponseAt { get; set; }

    [Field("resolved_at"), Caption("Resolved At")]
    public DateTimeOffset? ResolvedAt { get; set; }

    [Field("breached"), Caption("SLA Breached")]
    public bool Breached { get; set; }

    [Field("satisfaction"), Caption("Satisfaction")]
    public int Satisfaction { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    [MaxLength(80)]
    [Field("agent_name"), Caption("Agent Name")]
    [FlowField(FlowMethod.Lookup, typeof(Agent), nameof(Agent.Name))]
    [FlowFilter(nameof(Agent.Code), Field = nameof(AgentCode))]
    public string? AgentName { get; set; }

    /// <summary>The assigned agent's user; the "%me" filter (my tickets) uses it.</summary>
    [UserCode, MaxLength(50)]
    [Field("agent_user"), Caption("Agent User")]
    [FlowField(FlowMethod.Lookup, typeof(Agent), nameof(Agent.UserCode))]
    [FlowFilter(nameof(Agent.Code), Field = nameof(AgentCode))]
    public string? AgentUser { get; set; }

    [Field("message_count"), Caption("Messages")]
    [FlowField(FlowMethod.Count, typeof(TicketMessage))]
    [FlowFilter(nameof(TicketMessage.TicketNo), Field = nameof(No))]
    public int MessageCount { get; set; }

    /// <summary>Changes the status and keeps the resolution date consistent.</summary>
    public void SetStatus(TicketStatus status, DateTimeOffset now)
    {
        Status = status;
        ResolvedAt = IsOpen ? null : ResolvedAt ?? now;
        if (!IsOpen) Breached = Breached && DueAt < ResolvedAt;
    }

    public override void OnInsert()
    {
        TestField(Subject, nameof(Subject));
        TestField(AccountNo, nameof(AccountNo));
    }

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(Status):
                SetStatus(Status, DateTimeOffset.UtcNow);
                break;
            case nameof(Satisfaction) when Satisfaction is < 0 or > 5:
                throw new FieldValidationException(nameof(Satisfaction), T("Rate from 0 to 5 stars."));
            case nameof(Satisfaction) when Satisfaction > 0 && IsOpen:
                throw new FieldValidationException(nameof(Satisfaction), T("Only resolved tickets are rated."));
        }
    }
}
