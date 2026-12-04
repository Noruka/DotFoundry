using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// El registro de cambios para el código de una extensión y de la plataforma (<see cref="IChangeLog"/>): el historial de una
/// fila en el entorno de la sesión y el vaciado de la cola.
/// </summary>
public sealed class ChangeLogService(IDbContextFactory<PlatformDbContext> factory, IMetadataModelProvider models, ChangeLogQueue queue, ChangeLogRetention retention) : IChangeLog
{
    /// <summary>El modelo del entorno de la sesión.</summary>
    public MetadataModel Model => models.Current;

    public async Task<IReadOnlyList<ChangeLogRecord>> HistoryAsync(TableEntity row, int take = 100, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var model = context.Metadata;
        if (model.FindTable(typeof(ChangeLogEntry)) is null || model.FindTable(row.GetType()) is not { } table) return [];
        var target = table.Extends ?? table;
        var entries = await context.Set<ChangeLogEntry>().AsNoTracking()
            .Where(e => e.TableName == target.QualifiedName && e.RecordId == row.SystemId)
            .OrderByDescending(e => e.ChangedAt).ThenByDescending(e => e.EntryId)
            .Take(Math.Clamp(take, 1, 10_000))
            .ToListAsync(cancellationToken);
        return entries.Select(e => ToRecord(target, e)).ToList();
    }

    public Task FlushAsync(CancellationToken cancellationToken = default) => queue.FlushAsync(cancellationToken);

    /// <summary>Borra ya, en el entorno de la sesión, las entradas de más de <paramref name="retentionDays"/> días.</summary>
    public Task<int> DeleteOlderThanAsync(int retentionDays, CancellationToken cancellationToken = default)
        => retention.CleanAsync(factory, retentionDays, cancellationToken);

    /// <summary>Una entrada como la ve el código: el caption del campo en el idioma de quien pregunta, si el campo sigue existiendo.</summary>
    public static ChangeLogRecord ToRecord(TableMetadata table, ChangeLogEntry entry)
    {
        var field = entry.FieldName.Length == 0 ? null : ChangeLogValues.FindField(table, entry.FieldName);
        return new ChangeLogRecord(entry.ChangedAt, entry.TypeOfChange, entry.FieldName.Length == 0 ? null : entry.FieldName, field?.Caption,
            entry.OldValue, entry.NewValue, entry.UserId, entry.UserCode.Length == 0 ? null : entry.UserCode, entry.Origin);
    }
}

public static class ChangeLogServiceCollectionExtensions
{
    /// <summary>
    /// Registra el registro de cambios: la cola del proceso (que los <c>DbContext</c> de los entornos reciben como
    /// <see cref="IChangeLogSink"/>), <see cref="IChangeLog"/> para el código, la retención y, con <paramref name="runWriter"/>,
    /// el servicio de fondo que escribe la cola (sin él, la escribe quien llame a <see cref="IChangeLog.FlushAsync"/>).
    /// </summary>
    public static IServiceCollection AddDotFoundryChangeLog(this IServiceCollection services, bool runWriter, ChangeLogOptions? options = null)
    {
        services.AddSingleton(options ?? new ChangeLogOptions());
        services.AddSingleton<ChangeLogQueue>();
        services.AddSingleton<IChangeLogSink>(provider => provider.GetRequiredService<ChangeLogQueue>());
        services.AddScoped<ChangeLogService>();
        services.AddScoped<IChangeLog>(provider => provider.GetRequiredService<ChangeLogService>());
        services.AddSingleton<ChangeLogRetention>();
        if (runWriter)
            services.AddHostedService<ChangeLogWriter>();
        return services;
    }
}

/// <summary>Cuándo se pinta el FactBox del registro de cambios: el entorno tiene la tabla y quien actúa la puede leer.</summary>
public static class ChangeLogFactBox
{
    public static bool Allowed(MetadataModel model, IPermissions permissions)
        => model.FindTable(typeof(ChangeLogEntry)) is not null && permissions.Can(typeof(ChangeLogEntry), TablePermission.Read);
}
