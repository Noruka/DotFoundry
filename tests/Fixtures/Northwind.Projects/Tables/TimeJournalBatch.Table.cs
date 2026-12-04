using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>A time journal batch: each team or week writes to its own.</summary>
[Table("time_journal_batch"), Caption("Time Journal Batch")]
public class TimeJournalBatch : TableEntity
{
    [Key, MaxLength(20)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }
}
