using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

/// <summary>A message in a ticket conversation (customer reply or internal note). Written inline.</summary>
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
