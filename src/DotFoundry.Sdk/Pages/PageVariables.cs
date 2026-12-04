using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Page variable, computed when each record is read: a public property of the page class computed per row
/// (<see cref="IAfterGetRecord{TEntity}"/>) and shown as a read-only column or field with
/// <c>Variable(() =&gt; Property)</c>. It does not exist in the database, so it cannot be sorted or filtered by (use
/// calculated fields for that).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PageVariableAttribute : Attribute;

/// <summary>
/// What the code that computes a page's variables receives: the platform data access (read-only: changes are not
/// saved), the user, today's date and cancellation.
/// </summary>
public sealed class RecordContext(IDataContext data, ICurrentUser user, DateTimeOffset now, CancellationToken cancellationToken)
{
    public IDataContext Data { get; } = data;
    public ICurrentUser User { get; } = user;

    /// <summary>Now, from the platform clock (<c>TimeProvider</c>), in UTC.</summary>
    public DateTimeOffset Now { get; } = now;

    /// <summary>Today's date.</summary>
    public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

    public CancellationToken CancellationToken { get; } = cancellationToken;
}

/// <summary>
/// The page computes its variables per row: the runtime calls it with each row of the range it loads (a page of the
/// list, the card's or FactBox's row) and stores the value of each <see cref="PageVariableAttribute"/> for that row.
/// Before each row the variables return to their initial value. On a card it runs again every time a field is saved.
/// </summary>
public interface IAfterGetRecord<in TEntity> where TEntity : TableEntity
{
    Task OnAfterGetRecordAsync(TEntity record, RecordContext context);
}

/// <summary>
/// A single call with all rows of the range before <see cref="IAfterGetRecord{TEntity}.OnAfterGetRecordAsync"/>, to read
/// other tables with one query instead of one per row (and keep the result in private fields of the page).
/// </summary>
public interface IAfterGetRecords<TEntity> where TEntity : TableEntity
{
    Task OnAfterGetRecordsAsync(IReadOnlyList<TEntity> records, RecordContext context);
}
