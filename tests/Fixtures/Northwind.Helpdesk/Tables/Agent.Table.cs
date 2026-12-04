using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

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

    /// <summary>The platform user that works as this agent; used by "Assign to me" and the "My tickets" view.</summary>
    [UserCode, MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string? UserCode { get; set; }

    [Field("team"), Caption("Team")]
    public SupportTeam Team { get; set; } = SupportTeam.FirstLine;

    [Field("active"), Caption("Active")]
    public bool Active { get; set; } = true;

    /// <summary>Agent photo: a file in the environment's storage ([Media]), not bytes in the row.</summary>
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
