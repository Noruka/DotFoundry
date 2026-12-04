using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using DotFoundry.Data;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>Límites de la cola del registro de cambios.</summary>
public sealed class ChangeLogOptions
{
    /// <summary>Lotes (guardados confirmados) que caben en la cola antes de que entregar uno espere.</summary>
    public int Capacity { get; init; } = 10_000;

    /// <summary>Cuánto espera un guardado a que haya sitio en la cola llena; pasado ese tiempo, el lote va al log de la aplicación.</summary>
    public TimeSpan EnqueueTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Cada cuánto escribe el servicio de fondo lo que haya en la cola.</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Intentos de escribir un lote antes de llevarlo al log de la aplicación.</summary>
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Largo máximo de un valor anterior o nuevo; lo que pasa se corta (un texto enriquecido enorme no llena la tabla).</summary>
    public int MaxValueLength { get; init; } = 8_000;
}

/// <summary>
/// La cola del registro de cambios del proceso (20/11/2026). Los guardados confirmados entregan aquí sus entradas
/// (<see cref="IChangeLogSink"/>) y <see cref="ChangeLogWriter"/> las escribe cada segundo con <c>COPY</c> binario, agrupadas
/// por base de datos, en otra conexión y otra transacción: el guardado del usuario no espera ni falla por el registro. Si la
/// base del entorno o la tabla ya no existen (entorno borrado, extensión del sistema aún sin sincronizar), el lote se descarta
/// con un aviso; cualquier otro error se reintenta y, agotados los intentos, el lote va al log de la aplicación.
/// </summary>
public sealed class ChangeLogQueue(ChangeLogOptions options, ILogger<ChangeLogQueue> logger) : IChangeLogSink
{
    /// <summary>La tabla, siempre en el esquema de la extensión del sistema.</summary>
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

    /// <summary>Si hay algo esperando a escribirse.</summary>
    public bool HasPending => _channel.Reader.Count > 0 || _retry.Count > 0;

    /// <summary>
    /// Escribe ya todo lo que hay en la cola (y lo que esperaba reintento). Si el servicio de fondo está escribiendo, espera a
    /// que termine; lo que no se pueda escribir queda para el siguiente intento.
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
                    // El entorno ya no existe o su base aún no tiene la tabla: no hay dónde escribirlo.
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

    /// <summary>Espera hasta que haya algo en la cola.</summary>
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
                // Columnas de sistema: la entrada es su propia SystemId y la crea quien hizo el cambio.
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

    /// <summary>Lo que no se puede escribir no se pierde en silencio: va entero al log de la aplicación.</summary>
    private void Drop(ChangeLogBatch batch, string reason) =>
        logger.LogError("Change log entries not written ({Reason}): {Entries}", reason, JsonSerializer.Serialize(batch.Items));
}

/// <summary>El servicio de fondo que vacía la cola del registro de cambios cada segundo y lo que quede al parar.</summary>
public sealed class ChangeLogWriter(ChangeLogQueue queue, ChangeLogOptions options, TimeProvider time, ILogger<ChangeLogWriter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!queue.HasPending && !await queue.WaitToReadAsync(stoppingToken)) break;
                // Un segundo para juntar los guardados de alrededor en un solo COPY.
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The change log writer failed.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // Lo que quede, antes de que el proceso termine.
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
