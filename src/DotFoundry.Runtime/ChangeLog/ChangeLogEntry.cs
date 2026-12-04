using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// A change log entry: which row of which table changed, when, by whom and how. One table per environment with the company
/// in a column (system and shared tables have no company). Written in the background by <see cref="ChangeLogQueue"/> with
/// <c>COPY</c>, never EF Core: the application never inserts, changes or deletes entries (retention removes old ones with
/// plain SQL).
/// </summary>
[Table("change_log_entry", DataPerCompany = false), Caption("Change Log Entry"), NoChangeLog]
[Index(nameof(TableName), nameof(RecordId), nameof(ChangedAt))]
[Index(nameof(ChangedAt))]
public class ChangeLogEntry : TableEntity
{
    /// <summary>The key: a v7 Guid, ordered by capture time.</summary>
    [Key]
    [Field("entry_id"), Caption("Entry ID")]
    public Guid EntryId { get; set; }

    [Field("changed_at"), Caption("Date and Time")]
    public DateTimeOffset ChangedAt { get; set; }

    [Field("user_id"), Caption("User ID")]
    public Guid UserId { get; set; }

    [MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string UserCode { get; set; } = string.Empty;

    [Field("origin"), Caption("Origin")]
    public ChangeLogOrigin Origin { get; set; }

    /// <summary>The row's company; empty for a shared table.</summary>
    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string Company { get; set; } = string.Empty;

    /// <summary>The table, as <c>schema.table</c>; a table extension field is logged under the extended table.</summary>
    [MaxLength(130)]
    [Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>The row's <c>SystemId</c>: it does not change even if the key does.</summary>
    [Field("record_id"), Caption("Record ID")]
    public Guid RecordId { get; set; }

    /// <summary>The row's key as text, such as <c>No.=C0001</c>.</summary>
    [MaxLength(250)]
    [Field("primary_key"), Caption("Primary Key")]
    public string PrimaryKey { get; set; } = string.Empty;

    [Field("type_of_change"), Caption("Type of Change")]
    public ChangeLogType TypeOfChange { get; set; }

    /// <summary>The field by physical name (<c>schema.field</c> for a table extension field); empty on insert or delete.</summary>
    [MaxLength(130)]
    [Field("field_name"), Caption("Field")]
    public string FieldName { get; set; } = string.Empty;

    [Field("old_value"), Caption("Old Value")]
    public string? OldValue { get; set; }

    [Field("new_value"), Caption("New Value")]
    public string? NewValue { get; set; }

    /// <summary>On delete, all the row's fields (physical name → value as invariant text).</summary>
    [Field("snapshot"), Caption("Deleted Record")]
    public JsonDocument? Snapshot { get; set; }

    /// <summary>Entries from the same save share this value.</summary>
    [Field("transaction_id"), Caption("Transaction ID")]
    public Guid TransactionId { get; set; }

    public override void OnInsert() => throw new PlatformException(T("Change log entries are written by the platform and cannot be added by hand."));

    public override void OnModify() => throw new PlatformException(T("Change log entries cannot be changed."));

    public override void OnDelete() => throw new PlatformException(T("Change log entries cannot be deleted one by one; old entries are removed by the retention period in Change Log Setup."));
}

/// <summary>The environment's change log setup: how many days entries are kept.</summary>
[Table("change_log_setup", DataPerCompany = false), Caption("Change Log Setup")]
public class ChangeLogSetup : SetupTable
{
    /// <summary>Days entries are kept; 0 means forever. The daily cleanup deletes older ones.</summary>
    [MinValue(0)]
    [Field("retention_days"), Caption("Retention Period (Days)")]
    public int RetentionDays { get; set; } = ChangeLogDefaults.RetentionDays;
}

public static class ChangeLogDefaults
{
    /// <summary>One year unless configured otherwise.</summary>
    public const int RetentionDays = 365;
}
