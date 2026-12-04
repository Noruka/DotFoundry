using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// The change log for extension and platform code (<see cref="IChangeLog"/>): a row's history in the session's
/// environment and flushing the queue.
/// </summary>
public sealed class ChangeLogService(IDbContextFactory<PlatformDbContext> factory, IMetadataModelProvider models, ChangeLogQueue queue, ChangeLogRetention retention) : IChangeLog
{
    /// <summary>The session environment's model.</summary>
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

    /// <summary>Deletes now, in the session's environment, entries older than <paramref name="retentionDays"/> days.</summary>
    public Task<int> DeleteOlderThanAsync(int retentionDays, CancellationToken cancellationToken = default)
        => retention.CleanAsync(factory, retentionDays, cancellationToken);

    /// <summary>An entry as code sees it: the field caption in the caller's language, if the field still exists.</summary>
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
    /// Registers the change log: the process queue (which environment <c>DbContext</c>s receive as
    /// <see cref="IChangeLogSink"/>), <see cref="IChangeLog"/> for code, retention and, with <paramref name="runWriter"/>, the
    /// background service that writes the queue (without it, whoever calls <see cref="IChangeLog.FlushAsync"/> writes it).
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

/// <summary>When the change log FactBox is rendered: the environment has the table and the actor can read it.</summary>
public static class ChangeLogFactBox
{
    public static bool Allowed(MetadataModel model, IPermissions permissions)
        => model.FindTable(typeof(ChangeLogEntry)) is not null && permissions.Can(typeof(ChangeLogEntry), TablePermission.Read);
}
