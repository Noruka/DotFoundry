using System.ComponentModel.DataAnnotations;
using Northwind.Crm;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

public enum SupportTier
{
    [Style(FieldStyle.Subordinate)] Basic,
    [Style(FieldStyle.StandardAccent)] Business,
    [Style(FieldStyle.Strong)] Premium,
}

public enum TicketPriority
{
    [Style(FieldStyle.Subordinate)] Low,
    [Style(FieldStyle.Standard)] Normal,
    [Style(FieldStyle.Attention)] High,
    [Style(FieldStyle.Unfavorable)] Urgent,
}

public enum TicketStatus
{
    [Style(FieldStyle.Ambiguous)] New,
    [Style(FieldStyle.StandardAccent)] Open,
    [Caption("Waiting on customer"), Style(FieldStyle.Attention)] Pending,
    [Style(FieldStyle.Favorable)] Resolved,
    [Style(FieldStyle.Subordinate)] Closed,
}

public enum TicketChannel
{
    [Caption("E-mail")] Email,
    Phone,
    Portal,
    Chat,
}

public enum SupportTeam
{
    [Caption("First line")] FirstLine,
    [Caption("Second line")] SecondLine,
    Engineering,
}

/// <summary>
/// Los campos que el helpdesk añade a la cuenta del CRM sin tocarlo (una extensión de tabla): viven en la tabla
/// compañera <c>northwind_helpdesk.account</c> y se guardan con la cuenta.
/// </summary>
[ExtendsTable(typeof(Account))]
public class AccountSupport : TableExtension<Account>
{
    [Field("support_tier"), Caption("Support Tier")]
    public SupportTier SupportTier { get; set; } = SupportTier.Basic;

    [MaxLength(80)]
    [Field("support_email"), Caption("Support E-Mail")]
    public string? SupportEmail { get; set; }

    [Field("support_until"), Caption("Support Until")]
    public DateOnly? SupportUntil { get; set; }

    // Relación y campos calculados en la extensión de tabla: la cuenta del CRM no sabe nada de agentes ni de tickets.
    [MaxLength(20)]
    [Field("support_agent"), Caption("Support Agent")]
    [TableRelation(typeof(Agent), DisplayField = nameof(Agent.Name))]
    public string? SupportAgent { get; set; }

    [Field("support_agent_email"), Caption("Agent E-Mail")]
    [FlowField(FlowMethod.Lookup, typeof(Agent), nameof(Agent.Email))]
    [FlowFilter(nameof(Agent.Code), Field = nameof(SupportAgent))]
    public string? SupportAgentEmail { get; set; }

    [Field("open_tickets"), Caption("Open Tickets")]
    [FlowField(FlowMethod.Count, typeof(Ticket))]
    [FlowFilter(nameof(Ticket.AccountNo), Field = nameof(Account.No))]
    [FlowFilter(nameof(Ticket.Status), Filter = Ticket.OpenFilter)]
    public int OpenTickets { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(SupportEmail) && SupportEmail is { Length: > 0 } && !SupportEmail.Contains('@'))
            throw new FieldValidationException(nameof(SupportEmail), T("That does not look like an e-mail address."));
    }
}

/// <summary>Acuerdo de nivel de servicio: horas de primera respuesta y de resolución por nivel de soporte y prioridad.</summary>
[Table("sla_policy"), Caption("SLA Policy")]
public class SlaPolicy : TableEntity
{
    [Key]
    [Field("tier"), Caption("Support Tier")]
    public SupportTier Tier { get; set; }

    [Key]
    [Field("priority"), Caption("Priority")]
    public TicketPriority Priority { get; set; }

    [Field("first_response_hours"), Caption("First Response (h)")]
    public int FirstResponseHours { get; set; } = 8;

    [Field("resolution_hours"), Caption("Resolution (h)")]
    public int ResolutionHours { get; set; } = 48;

    public override void OnValidate(string fieldName)
    {
        if (FirstResponseHours <= 0 || ResolutionHours <= 0)
            throw new FieldValidationException(fieldName, T("The hours must be greater than zero."));
        if (ResolutionHours < FirstResponseHours)
            throw new FieldValidationException(fieldName, T("The resolution time cannot be shorter than the first response."));
    }
}

[Table("agent"), Caption("Agent")]
public class Agent : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    /// <summary>El usuario de la plataforma que trabaja como este agente: lo que usan «Assign to me» y la vista «My tickets».</summary>
    [UserCode, MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string? UserCode { get; set; }

    [Field("team"), Caption("Team")]
    public SupportTeam Team { get; set; } = SupportTeam.FirstLine;

    [Field("active"), Caption("Active")]
    public bool Active { get; set; } = true;

    /// <summary>Foto del agente: un archivo del almacenamiento del entorno ([Media]), no bytes en la fila.</summary>
    [Media]
    [Field("photo"), Caption("Photo")]
    public Guid? Photo { get; set; }

    [Field("open_tickets"), Caption("Open Tickets")]
    [FlowField(FlowMethod.Count, typeof(Ticket))]
    [FlowFilter(nameof(Ticket.AgentCode), Field = nameof(Code))]
    [FlowFilter(nameof(Ticket.Status), Filter = Ticket.OpenFilter)]
    public int OpenTickets { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(Name, nameof(Name));
    }
}

/// <summary>
/// Un ticket de soporte, numerado por PostgreSQL. El vencimiento sale de la política de SLA de la cuenta (un suscriptor de
/// <c>OnBeforeInsert</c> que lee otras tablas); el job del SLA marca los vencidos.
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

    /// <summary>Estados de un ticket terminado; abierto es cualquier otro.</summary>
    public static readonly TicketStatus[] Done = [TicketStatus.Resolved, TicketStatus.Closed];

    /// <summary>«Abierto» con la sintaxis de filtros, para campos calculados, widgets y vistas.</summary>
    public const string OpenFilter = "<>Resolved&<>Closed";

    /// <summary>Si no está resuelto ni cerrado. Sin columna: en una consulta se filtra por el estado (<c>!Ticket.Done.Contains(t.Status)</c>).</summary>
    public bool IsOpen => !Done.Contains(Status);

    /// <summary>La copia booleana de antes (15/10/2026): la columna se borra con <c>[Obsoleted(Removed)]</c>.</summary>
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

    /// <summary>El usuario del agente asignado: con él se filtra «%me» (mis tickets).</summary>
    [UserCode, MaxLength(50)]
    [Field("agent_user"), Caption("Agent User")]
    [FlowField(FlowMethod.Lookup, typeof(Agent), nameof(Agent.UserCode))]
    [FlowFilter(nameof(Agent.Code), Field = nameof(AgentCode))]
    public string? AgentUser { get; set; }

    [Field("message_count"), Caption("Messages")]
    [FlowField(FlowMethod.Count, typeof(TicketMessage))]
    [FlowFilter(nameof(TicketMessage.TicketNo), Field = nameof(No))]
    public int MessageCount { get; set; }

    /// <summary>Cambia de estado y deja coherente la fecha de resolución.</summary>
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

/// <summary>Un mensaje de la conversación de un ticket (respuesta al cliente o nota interna). Se escriben en línea.</summary>
[Table("ticket_message"), Caption("Ticket Message")]
public class TicketMessage : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Field("ticket_no"), Caption("Ticket No.")]
    [TableRelation(typeof(Ticket), DisplayField = nameof(Ticket.Subject), OnDelete = RelationDelete.Cascade)]
    public int TicketNo { get; set; }

    [Field("from_agent"), Caption("From Agent")]
    public bool FromAgent { get; set; } = true;

    [Field("internal"), Caption("Internal Note")]
    public bool Internal { get; set; }

    [MaxLength(80)]
    [Field("author"), Caption("Author")]
    public string? Author { get; set; }

    [MaxLength(2000)]
    [Field("body"), Caption("Message")]
    public string Body { get; set; } = string.Empty;

    public override void OnInsert()
    {
        TestField(TicketNo, nameof(TicketNo));
        TestField(Body, nameof(Body));
    }
}
