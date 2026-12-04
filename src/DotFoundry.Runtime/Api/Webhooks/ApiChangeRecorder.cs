using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// Apunta en <see cref="ApiChange"/> los cambios de las tablas que tienen alguna suscripción activa, dentro de la misma
/// transacción que los produce (lo llama <c>EventDispatcher.AfterSaveAsync</c>): un cambio revertido nunca se avisa y uno
/// confirmado nunca se pierde. Sin suscripciones no escribe nada. Las tablas suscritas de cada entorno se guardan en memoria
/// unos segundos; <see cref="Invalidate"/> las olvida al crear o borrar una suscripción en esta instancia (las demás
/// instancias del host las releen al caducar).
/// </summary>
public sealed class ApiChangeRecorder(TimeProvider time)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, (HashSet<string> Tables, DateTimeOffset LoadedAt)> _subscribed = new(StringComparer.Ordinal);

    /// <summary>Olvida las tablas suscritas de la base de datos de un entorno.</summary>
    public void Invalidate(string database) => _subscribed.TryRemove(database, out _);

    public async Task RecordAsync(PlatformDbContext context, IReadOnlyList<EntityChange> changes, CancellationToken cancellationToken)
    {
        if (changes.All(c => c.Entity is ApiChange or ApiSubscription)) return;
        var model = context.Metadata;
        if (model.FindTable(typeof(ApiChange)) is null) return;
        var database = context.Database.GetDbConnection().Database;
        var now = time.GetUtcNow();
        if (!_subscribed.TryGetValue(database, out var cached) || now - cached.LoadedAt > CacheFor)
        {
            var tables = await context.Set<ApiSubscription>().AsNoTracking()
                .Where(s => s.Status == ApiSubscriptionStatus.Active && s.ExpirationDateTime > now)
                .Select(s => s.TableName).Distinct().ToListAsync(cancellationToken);
            cached = (tables.ToHashSet(StringComparer.Ordinal), now);
            _subscribed[database] = cached;
        }
        if (cached.Tables.Count == 0) return;

        foreach (var change in changes)
        {
            if (change.Entity is ApiChange or ApiSubscription) continue;
            var table = model.FindTable(change.Entity.GetType());
            if (table is null) continue;
            // Un cambio en la fila de una extensión de tabla es un cambio de la fila que extiende (misma SystemId).
            var target = table.Extends ?? table;
            if (!cached.Tables.Contains(target.QualifiedName)) continue;
            var type = (change.State, table.Extends) switch
            {
                (EntityState.Deleted, null) => ApiChangeType.Deleted,
                (EntityState.Added, null) => ApiChangeType.Created,
                (EntityState.Deleted, _) => (ApiChangeType?)null,  // la base también se borra (o se quitó solo la extensión: no se ve en la API)
                _ => ApiChangeType.Updated,
            };
            if (type is null) continue;
            context.Add(new ApiChange
            {
                TableName = target.QualifiedName,
                RowId = change.Entity.SystemId,
                Company = target.DataPerCompany ? change.Entity.CompanyName : null,
                ChangeType = type.Value,
                ChangedAt = now,
            });
        }
    }
}
