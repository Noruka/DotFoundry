namespace DotFoundry.Tables;

/// <summary>
/// Excludes a table or a field from the change log. The change log is always on for every PostgreSQL table of every
/// extension: this attribute is the only way to exclude something, for telemetry tables, queues or fields that change
/// constantly (the last number used in a series). On a virtual table or on a field that is not stored (calculated,
/// FlowFilter, page variable) it does nothing and is error <c>DF0281</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class NoChangeLogAttribute : Attribute;

/// <summary>What happened to the row in a change log entry.</summary>
public enum ChangeLogType
{
    /// <summary>The row was inserted (one entry per row, without values: the row itself has them).</summary>
    Insertion,
    /// <summary>A field changed: one entry per field, with the old and the new value.</summary>
    Modification,
    /// <summary>The row was deleted: one entry with a snapshot of all its fields.</summary>
    Deletion,
}

/// <summary>Who made the change: a signed-in person, an API client (M2M) or a system process.</summary>
public enum ChangeLogOrigin
{
    User,
    [Caption("API client")] ApiClient,
    System,
}

/// <summary>
/// An entry in a row's history (<see cref="IChangeLog.HistoryAsync"/>). Values are text in invariant format (ISO 8601
/// dates, decimal point, enum name); <see cref="FieldCaption"/> is in the user's language if the field still exists.
/// </summary>
public sealed record ChangeLogRecord(
    DateTimeOffset ChangedAt,
    ChangeLogType Type,
    string? Field,
    string? FieldCaption,
    string? OldValue,
    string? NewValue,
    Guid UserId,
    string? UserCode,
    ChangeLogOrigin Origin);

/// <summary>
/// The change log for an extension's code (resolved through dependency injection). Entries are written in the
/// background, in another transaction, about a second after the save: <see cref="FlushAsync"/> waits for pending entries
/// to be written (for a report or a test that needs to see them right away).
/// </summary>
public interface IChangeLog
{
    /// <summary>A row's changes, newest first, up to <paramref name="take"/>.</summary>
    Task<IReadOnlyList<ChangeLogRecord>> HistoryAsync(TableEntity row, int take = 100, CancellationToken cancellationToken = default);

    /// <summary>Writes now the entries waiting in this process's queue.</summary>
    Task FlushAsync(CancellationToken cancellationToken = default);
}
