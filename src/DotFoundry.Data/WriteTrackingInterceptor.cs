using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DotFoundry.Data;

/// <summary>
/// Apunta en <see cref="PlatformDbContext.WroteInTransaction"/> si la transacción en curso ya escribió (03/12/2026): un comando
/// que empieza (tras los comentarios) por <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>MERGE</c> o <c>TRUNCATE</c>. Al
/// empezar, confirmar o revertir la transacción vuelve a false. Sin estado propio: una instancia sirve a todos los contextos.
/// </summary>
public sealed class WriteTrackingInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    public static readonly WriteTrackingInterceptor Instance = new();

    private static readonly string[] Writes = ["INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE"];

    /// <summary>Si el texto del comando escribe: la primera palabra después de los comentarios <c>--</c> y los espacios.</summary>
    public static bool IsWrite(string? sql)
    {
        if (string.IsNullOrEmpty(sql)) return false;
        // EF Core guarda varias sentencias en un comando; basta con que alguna escriba.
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
