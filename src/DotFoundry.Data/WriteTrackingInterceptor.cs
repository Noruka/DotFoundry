using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Data;

/// <summary>
/// Records in <see cref="PlatformDbContext.WroteInTransaction"/> whether the current transaction has already written: a
/// command that starts (after comments) with <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>MERGE</c> or <c>TRUNCATE</c>.
/// Starting, committing or rolling back the transaction resets it to false. Stateless: one instance serves all contexts.
/// </summary>
public sealed class WriteTrackingInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    public static readonly WriteTrackingInterceptor Instance = new();

    private static readonly string[] Writes = ["INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE"];

    /// <summary>Whether the command text writes: the first word after <c>--</c> comments and whitespace.</summary>
    public static bool IsWrite(string? sql)
    {
        if (string.IsNullOrEmpty(sql)) return false;
        // EF Core batches several statements in one command; it is enough that one of them writes.
        foreach (var statement in sql.Split(';'))
        {
            var text = statement.AsSpan().TrimStart();
            while (text.StartsWith("--"))
            {
                var end = text.IndexOf('\n');
                if (end < 0) { text = default; break; }
                text = text[(end + 1)..].TrimStart();
            }
            foreach (var write in Writes)
                if (text.StartsWith(write, StringComparison.OrdinalIgnoreCase) && (text.Length == write.Length || !char.IsLetterOrDigit(text[write.Length])))
                    return true;
        }
        return false;
    }

    private static void Track(DbCommand command, CommandEventData eventData)
    {
        if (eventData.Context is PlatformDbContext platform && command.Transaction is not null && IsWrite(command.CommandText))
            platform.WroteInTransaction = true;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    { Track(command, eventData); return result; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { Track(command, eventData); return ValueTask.FromResult(result); }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    { Track(command, eventData); return result; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { Track(command, eventData); return ValueTask.FromResult(result); }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    { Track(command, eventData); return result; }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    { Track(command, eventData); return ValueTask.FromResult(result); }

    private static void Reset(DbContext? context)
    {
        if (context is PlatformDbContext platform) platform.WroteInTransaction = false;
    }

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    { Reset(eventData.Context); return result; }

    public ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    { Reset(eventData.Context); return ValueTask.FromResult(result); }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Reset(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    { Reset(eventData.Context); return Task.CompletedTask; }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Reset(eventData.Context);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    { Reset(eventData.Context); return Task.CompletedTask; }
}
