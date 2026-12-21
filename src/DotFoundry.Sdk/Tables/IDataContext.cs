namespace DotFoundry.Tables;

/// <summary>
/// Data access inside an action, a subscriber, a job or a table hook (<see cref="TableEntity.OnInsertAsync"/>…): LINQ
/// queries over any installed table, reads by key, inserts and deletes. It is the action's unit of work: changes to the
/// queried entities are saved when it ends, without calling anything else. Queries see pending changes: before running
/// one, anything added or changed but not yet written is saved within the same transaction, so
/// <see cref="SaveChangesAsync"/> is not needed between a change and the query that counts it.
/// </summary>
public interface IDataContext
{
    /// <summary>Query over a table; the returned rows are tracked and their changes are saved when the action ends.</summary>
    IQueryable<TEntity> Query<TEntity>() where TEntity : TableEntity;

    /// <summary>
    /// The rows of a query (<see cref="Queries.QueryDefinition{TRow}"/>) with filters set before reading it: on a filter
    /// field, before grouping (<c>f =&gt; f.Set(r =&gt; r.PostingDateFilter, "-CY..CY")</c>); on a column, after.
    /// Without filters, the same as <see cref="Query{TEntity}()"/>. The rows are not tracked: a query is read-only.
    /// </summary>
    IQueryable<TRow> Query<TRow>(Action<Queries.QueryFilters<TRow>> filters) where TRow : Queries.QueryRow
        => throw new NotSupportedException("Queries are not available here.");

    /// <summary>
    /// The row with that primary key (the values in the order of the <c>[Key]</c> fields, without the company); if it does
    /// not exist, a <see cref="PlatformException"/> with the standard text ("The Plan does not exist. Identification fields
    /// and values: Code='X'"). The row is tracked and comes with its table extensions.
    /// </summary>
    Task<TEntity> GetAsync<TEntity>(params object?[] key) where TEntity : TableEntity;

    /// <summary>Like <see cref="GetAsync{TEntity}"/>, but returns null if the row does not exist.</summary>
    Task<TEntity?> FindAsync<TEntity>(params object?[] key) where TEntity : TableEntity;

    /// <summary>
    /// The row of a setup table (<see cref="SetupTable"/>); if it does not exist yet, it is created with the C# defaults
    /// and inserted with the unit of work.
    /// </summary>
    Task<TSetup> SetupAsync<TSetup>() where TSetup : SetupTable, new();

    /// <summary>Inserts a new row when the action ends (goes through <see cref="TableEntity.OnInsert"/>).</summary>
    void Add<TEntity>(TEntity entity) where TEntity : TableEntity;

    /// <summary>Deletes a row when the action ends (goes through <see cref="TableEntity.OnDelete"/>).</summary>
    void Remove<TEntity>(TEntity entity) where TEntity : TableEntity;

    /// <summary>Writes pending changes without closing the transaction (queries already do this; useful to see a generated id).</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The row as it was stored before the current change: in <see cref="TableEntity.OnModifyAsync"/>,
    /// <see cref="TableEntity.OnDeleteAsync"/> and in before/after-write subscribers, what was in the database when the
    /// save started; outside a save, the last read or written state of that row. Null if the row is new or no longer
    /// exists. It is an untracked copy with the stored fields (no calculated fields or table extensions): a table extension
    /// asks for its own with its own row (<c>data.OriginalAsync(row.Extension&lt;X&gt;())</c>).
    /// </summary>
    Task<TEntity?> OriginalAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity;

    /// <summary>
    /// Loads the table extension rows (<see cref="ExtendsTableAttribute"/>) of a row read with <see cref="Query{TEntity}()"/>,
    /// to read or write their fields with <see cref="TableEntity.Extension{TExtension}"/>. An action's current row already
    /// has them.
    /// </summary>
    Task LoadExtensionsAsync(TableEntity entity, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves pending changes, commits the transaction and opens another one on the same context: the work done so far
    /// persists even if what follows fails. Tracked rows stay tracked and locks are released (including those of
    /// <see cref="LockTable{TEntity}"/>). Refused with <see cref="PlatformException"/> inside a save (the
    /// <see cref="TableEntity.OnInsertAsync"/>… hooks and table event subscribers), a field validation and the shared
    /// transaction of an API deep insert. A process that commits in batches must be resumable.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// From here until the end of the transaction (or the next <see cref="CommitAsync"/>), every read of the table locks
    /// the rows it returns (<c>SELECT … FOR UPDATE</c>): <see cref="Query{TEntity}()"/>, <see cref="FindAsync{TEntity}"/>
    /// and <see cref="GetAsync{TEntity}"/>, which re-reads the tracked copy locked if it has no changes.
    /// </summary>
    void LockTable<TEntity>() where TEntity : TableEntity;

    /// <summary>
    /// Validates a field from code, along the same path as the card: assigns the value and runs the <c>OnBeforeValidate</c>
    /// subscribers, the table's rules for that field (<see cref="IValidations{TEntity}"/>), its <c>OnChange</c> reactions
    /// and the <c>OnAfterValidate</c> subscribers. If any of them throws or a rule fails, the row gets its previous values
    /// back and the exception propagates. Page rules do not run. Runs in the caller's transaction.
    /// </summary>
    Task ValidateAsync<TEntity, TValue>(TEntity entity, System.Linq.Expressions.Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity;

    /// <summary>
    /// Runs every rule of the row's table and its table extensions (<see cref="IValidations{TEntity}"/>) without saving or
    /// throwing, and returns what failed: <c>var result = await data.CheckAsync(row); if (!result.IsValid) …</c>.
    /// </summary>
    Task<ValidationResult> CheckAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity
        => throw new NotSupportedException("Checking rules is not available here.");

    /// <summary>
    /// Computes the calculated fields of a row read with <see cref="Query{TEntity}()"/>, which arrive uncomputed: its
    /// FlowFields and its computed fields (<see cref="ComputedAttribute"/>). Without fields, all of them; with fields, only
    /// those (<c>x =&gt; x.Balance</c>). A calculated field whose source table the acting user cannot read stays
    /// uncomputed, as in the list.
    /// </summary>
    Task CalcFieldsAsync<TEntity>(TEntity entity, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity;

    /// <summary>
    /// Like <see cref="CalcFieldsAsync{TEntity}(TEntity, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/> for
    /// several rows: FlowFields and <c>Sql</c> computed fields in a single query, and in-memory ones with one <c>Batch</c>
    /// for all.
    /// </summary>
    Task CalcFieldsAsync<TEntity>(IReadOnlyList<TEntity> entities, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity;

    /// <summary>
    /// Renames a stored row: changes its key (the values in the order of the <c>[Key]</c> fields, without the company) and
    /// that of the rows referencing it, in the caller's transaction. Goes through <see cref="TableEntity.OnRenameAsync"/>
    /// and the <c>OnBeforeRename</c>/<c>OnAfterRename</c> events, not through <see cref="TableEntity.OnModifyAsync"/>.
    /// Fails with <see cref="PlatformException"/> if the table cannot be renamed or a row with the new key already exists.
    /// </summary>
    Task RenameAsync<TEntity>(TEntity entity, params object?[] newKey) where TEntity : TableEntity;

    /// <summary>
    /// Runs <paramref name="work"/> protected: if it throws, what it did is undone (in the database, back to a savepoint
    /// taken before it, and in the tracked rows, which get their previous values and state back) and the error is returned
    /// instead of thrown, so the caller goes on. Pending changes from before are saved first. It can be nested. Inside,
    /// <see cref="CommitAsync"/> is refused (<c>DF0601</c>). A cancellation and a transient database failure (<c>DF0530</c>)
    /// are not caught: they are undone and propagate. Any other unexpected exception is returned as an error with an id,
    /// logged like an action's.
    /// </summary>
    /// <example>
    /// <code>
    /// foreach (var order in orders)
    /// {
    ///     var result = await data.TryRunAsync(() => ReleaseAsync(order));
    ///     if (!result.Succeeded) failed.Add((order.No, result.Message!));
    /// }
    /// </code>
    /// </example>
    Task<RunResult> TryRunAsync(Func<Task> work, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This data context cannot run protected work.");

    /// <summary>
    /// Runs <paramref name="work"/> collecting errors instead of stopping at the first one: <c>TestField</c>, the field
    /// rules checked when saving and <see cref="ErrorCollector.Report(UserError)"/> note their error and go on. When it
    /// ends with errors, throws <see cref="CollectedErrorsException"/> with all of them, which rolls back the action. See
    /// <see cref="ErrorCollector.CollectAsync"/>.
    /// </summary>
    Task CollectErrorsAsync(Func<Task> work) => ErrorCollector.CollectAsync(work);
}

/// <summary>What <see cref="IDataContext.TryRunAsync"/> returns: whether the work succeeded and, if not, its error.</summary>
public sealed record RunResult(PlatformException? Error)
{
    /// <summary>The result of work that did not throw.</summary>
    public static RunResult Success { get; } = new((PlatformException?)null);

    public bool Succeeded => Error is null;

    /// <summary>The error's text, or null if the work succeeded.</summary>
    public string? Message => Error?.Message;
}
