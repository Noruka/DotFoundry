using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotFoundry.Runtime.Telemetry;

/// <summary>
/// Which publisher endpoints platform staff allow (<see cref="ExtensionTelemetrySetting"/>): read from the control plane and
/// cached for a short while, so every process applies a change within half a minute. Singleton.
/// </summary>
public sealed class ExtensionTelemetrySettings(EnvironmentRegistry registry, IServiceScopeFactory scopes, ILogger<ExtensionTelemetrySettings> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private (IReadOnlyList<ExtensionTelemetrySetting> Rows, DateTime ReadAt)? _snapshot;
    private int _refreshing;

    /// <summary>The setting that allows sending the extension's telemetry to that endpoint, or null if it is not allowed.</summary>
    public ExtensionTelemetrySetting? Allowed(string extensionId, Uri endpoint)
    {
        var text = endpoint.ToString();
        return Rows().FirstOrDefault(r => r.SendToPublisher && string.Equals(r.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase) && r.Endpoint == text);
    }

    public async Task<IReadOnlyList<ExtensionTelemetrySetting>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        return await context.Set<ExtensionTelemetrySetting>().AsNoTracking().OrderBy(r => r.ExtensionId).ThenBy(r => r.Endpoint).ToListAsync(cancellationToken);
    }

    /// <summary>Allows or stops sending the extension's telemetry to that endpoint.</summary>
    public async Task<ExtensionTelemetrySetting> SaveAsync(string extensionId, string endpoint, bool send, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        ExtensionTelemetrySetting? saved = null;
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<ExtensionTelemetrySetting>().FirstOrDefaultAsync(r => r.ExtensionId == extensionId && r.Endpoint == endpoint, cancellationToken);
            if (row is null)
            {
                row = new ExtensionTelemetrySetting { ExtensionId = extensionId, Endpoint = endpoint };
                db.Add(row);
            }
            row.SendToPublisher = send;
            saved = row;
        }, cancellationToken);
        Invalidate();
        logger.LogInformation("Telemetry of {Extension} to {Endpoint}: {State}.", extensionId, endpoint, send ? "allowed" : "stopped");
        return saved!;
    }

    /// <summary>Forgets the cached settings, so this process applies a change at once.</summary>
    public void Invalidate() => _snapshot = null;

    private IReadOnlyList<ExtensionTelemetrySetting> Rows()
    {
        var snapshot = _snapshot;
        if (snapshot is { } s)
        {
            // A stale list is used while a fresh one is read in the background: sending an event never waits for it.
            if (DateTime.UtcNow - s.ReadAt >= Lifetime && Interlocked.Exchange(ref _refreshing, 1) == 0)
                _ = Detached(async () =>
                {
                    try { _snapshot = (await ListAsync(), DateTime.UtcNow); }
                    catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException) { logger.LogWarning(ex, "The extension telemetry settings could not be read; using the previous ones."); }
                    finally { Interlocked.Exchange(ref _refreshing, 0); }
                });
            return s.Rows;
        }
        IReadOnlyList<ExtensionTelemetrySetting> rows;
        try
        {
            rows = Detached(() => ListAsync()).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The extension telemetry settings could not be read; nothing is sent to publishers for now.");
            rows = [];
        }
        _snapshot = (rows, DateTime.UtcNow);
        return rows;
    }

    /// <summary>
    /// Runs the read outside the caller's execution context: the caller may be extension code with an open
    /// <see cref="TelemetryContext"/>, whose database signals must not see the platform's own read.
    /// </summary>
    private static Task<T> Detached<T>(Func<Task<T>> read)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(read);
    }

    private static Task Detached(Func<Task> work)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }

    private PlatformDbContext Control(AsyncServiceScope scope) => registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
}
