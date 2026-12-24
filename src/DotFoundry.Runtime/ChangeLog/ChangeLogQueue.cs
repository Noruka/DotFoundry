using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using DotFoundry.Data;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>Change log queue limits.</summary>
public sealed class ChangeLogOptions
{
    /// <summary>Batches (committed saves) that fit in the queue before handing one over has to wait.</summary>
    public int Capacity { get; init; } = 10_000;

    /// <summary>How long a save waits for room in a full queue; after that, the batch goes to the application log.</summary>
    public TimeSpan EnqueueTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often the background service writes what is in the queue.</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Attempts to write a batch before sending it to the application log.</summary>
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Maximum length of an old or new value; longer values are truncated (a huge rich text does not fill the table).</summary>
    public int MaxValueLength { get; init; } = 8_000;
}

/// <summary>
/// The process-wide change log queue. Committed saves hand their entries over here (<see cref="IChangeLogSink"/>) and
/// <see cref="ChangeLogWriter"/> writes them every second with binary <c>COPY</c>, grouped by database, on another
/// connection and transaction: the user's save neither waits for nor fails because of the log. If the environment's
/// database or the table no longer exists (deleted environment, system extension not yet synchronized), the batch is
/// discarded with a warning; any other error is retried and, once attempts run out, the batch goes to the application log.
/// </summary>
public sealed class ChangeLogQueue(ChangeLogOptions options, ILogger<ChangeLogQueue> logger) : IChangeLogSink
{
    /// <summary>The table, always in the system extension's schema.</summary>
    internal const string QualifiedTable = "\"dotfoundry\".\"change_log_entry\"";

    private const string Columns = "entry_id, changed_at, user_id, user_code, origin, company, table_name, record_id, primary_key, type_of_change, " +
        "field_name, old_value, new_value, snapshot, transaction_id, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by";

    private readonly Channel<ChangeLogBatch> _channel = Channel.CreateBounded<ChangeLogBatch>(new BoundedChannelOptions(options.Capacity)
    {
        SingleReader = false,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly List<(ChangeLogBatch Batch, int Attempts)> _retry = [];

    public bool IsAvailable(MetadataModel model) => model.FindTable(typeof(ChangeLogEntry)) is not null;

    public async ValueTask EnqueueAsync(ChangeLogBatch batch, CancellationToken cancellationToken = default)
    {
        if (batch.Items.Count == 0) return;
        if (_channel.Writer.TryWrite(batch)) return;
        using var timeout = new CancellationTokenSource(options.EnqueueTimeout);
        try
        {
            await _channel.Writer.WriteAsync(batch, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Drop(batch, "the change log queue is full");
        }
    }

    /// <summary>Whether anything is waiting to be written.</summary>
    public bool HasPending => _channel.Reader.Count > 0 || _retry.Count > 0;

    /// <summary>
    /// Writes everything in the queue now (including what was waiting for a retry). If the background service is writing, waits
    /// for it to finish; whatever cannot be written is left for the next attempt.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _writing.WaitAsync(cancellationToken);
        try
        {
            var work = _retry.ToList();
            _retry.Clear();
            while (_channel.Reader.TryRead(out var batch))
                work.Add((batch, 0));
            if (work.Count == 0) return;

            foreach (var group in work.GroupBy(w => w.Batch.ConnectionString))
            {
                var items = group.SelectMany(w => w.Batch.Items).ToList();
                try
                {
                    await WriteAsync(group.Key, items, cancellationToken);
                }
                catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.InvalidCatalogName or PostgresErrorCodes.UndefinedTable)
                {
                    // The environment no longer exists or its database does not have the table yet: nowhere to write it.
                    logger.LogWarning("Discarding {Count} change log entries: {Reason}.", items.Count, ex.MessageText);
                }
                catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
                {
                    foreach (var (batch, attempts) in group)
                    {
                        if (attempts + 1 >= options.MaxAttempts)
                            Drop(batch, ex.Message);
                        else
                            _retry.Add((batch, attempts + 1));
                    }
                    logger.LogWarning(ex, "Writing {Count} change log entries failed; they will be retried.", items.Count);
                }
            }
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Waits until there is something in the queue.</summary>
    internal ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken) => _channel.Reader.WaitToReadAsync(cancellationToken);

    private async Task WriteAsync(string connectionString, IReadOnlyList<ChangeLogItem> items, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var writer = await connection.BeginBinaryImportAsync($"COPY {QualifiedTable} ({Columns}) FROM STDIN (FORMAT BINARY)", cancellationToken))
        {
            foreach (var item in items)
            {
                await writer.StartRowAsync(cancellationToken);
                await writer.WriteAsync(item.EntryId, NpgsqlDbType.Uuid, cancellationToken);
                await writer.WriteAsync(item.ChangedAt.ToUniversalTime(), NpgsqlDbType.TimestampTz, cancellationToken);
                await writer.WriteAsync(item.UserId, NpgsqlDbType.Uuid, cancellationToken);
                await writer.WriteAsync(Cut(item.UserCode, 50), NpgsqlDbType.Varchar, cancellationToken);
                await writer.WriteAsync((int)item.Origin, NpgsqlDbType.Integer, cancellationToken);
                await writer.WriteAsync(Cut(item.Company, 30), NpgsqlDbType.Varchar, cancellationToken);
                await writer.WriteAsync(Cut(item.TableName, 130), NpgsqlDbType.Varchar, cancellationToken);
                await writer.WriteAsync(item.RecordId, NpgsqlDbType.Uuid, cancellationToken);
                await writer.WriteAsync(Cut(item.PrimaryKey, 250), NpgsqlDbType.Varchar, cancellationToken);
                await writer.WriteAsync((int)item.Type, NpgsqlDbType.Integer, cancellationToken);
                await writer.WriteAsync(Cut(item.FieldName, 130), NpgsqlDbType.Varchar, cancellationToken);
                await WriteNullableAsync(writer, Cut(item.OldValue, options.MaxValueLength), NpgsqlDbType.Text, cancellationToken);
                await WriteNullableAsync(writer, Cut(item.NewValue, options.MaxValueLength), NpgsqlDbType.Text, cancellationToken);
                await WriteNullableAsync(writer, item.Snapshot, NpgsqlDbType.Jsonb, cancellationToken);
                await writer.WriteAsync(item.TransactionId, NpgsqlDbType.Uuid, cancellationToken);
                // System columns: the entry is its own SystemId and is created by whoever made the change.
                await writer.WriteAsync(item.EntryId, NpgsqlDbType.Uuid, cancellationToken);
                await writer.WriteAsync(item.ChangedAt.ToUniversalTime(), NpgsqlDbType.TimestampTz, cancellationToken);
                await writer.WriteAsync(item.UserId, NpgsqlDbType.Uuid, cancellationToken);
                await writer.WriteAsync(item.ChangedAt.ToUniversalTime(), NpgsqlDbType.TimestampTz, cancellationToken);
                await writer.WriteAsync(item.UserId, NpgsqlDbType.Uuid, cancellationToken);
            }
            await writer.CompleteAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static Task WriteNullableAsync(NpgsqlBinaryImporter writer, string? value, NpgsqlDbType type, CancellationToken cancellationToken)
        => value is null ? writer.WriteNullAsync(cancellationToken) : writer.WriteAsync(value, type, cancellationToken);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    private static string? Cut(string? value, int length) => value is null || value.Length <= length ? value : value[..length];

    /// <summary>What cannot be written is not silently lost: it goes in full to the application log.</summary>
    private void Drop(ChangeLogBatch batch, string reason) =>
        logger.LogError("Change log entries not written ({Reason}): {Entries}", reason, JsonSerializer.Serialize(batch.Items));
}

/// <summary>The background service that drains the change log queue every second, and whatever is left on shutdown.</summary>
public sealed class ChangeLogWriter(ChangeLogQueue queue, ChangeLogOptions options, TimeProvider time, ILogger<ChangeLogWriter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!queue.HasPending && !await queue.WaitToReadAsync(stoppingToken)) break;
                // One second to gather nearby saves into a single COPY.
                await Task.Delay(options.FlushInterval, time, stoppingToken);
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await queue.FlushAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The change log writer failed.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // Whatever is left, before the process exits.
        try
        {
            await queue.FlushAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Flushing the change log on shutdown failed.");
        }
    }
}
