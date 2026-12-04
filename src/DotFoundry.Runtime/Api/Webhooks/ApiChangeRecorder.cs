using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// Records in <see cref="ApiChange"/> the changes to tables that have an active subscription, inside the same transaction
/// that produces them (called by <c>EventDispatcher.AfterSaveAsync</c>): a rolled-back change is never notified and a
/// committed one is never lost. Without subscriptions it writes nothing. Each environment's subscribed tables are cached
/// for a few seconds; <see cref="Invalidate"/> clears them when a subscription is created or deleted on this instance
/// (other host instances reload them when the cache expires).
/// </summary>
public sealed class ApiChangeRecorder(TimeProvider time)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, (HashSet<string> Tables, DateTimeOffset LoadedAt)> _subscribed = new(StringComparer.Ordinal);

    /// <summary>Forgets the subscribed tables of an environment's database.</summary>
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
            // A change in a table extension row is a change to the row it extends (same SystemId).
            var target = table.Extends ?? table;
            if (!cached.Tables.Contains(target.QualifiedName)) continue;
            var type = (change.State, table.Extends) switch
            {
                (EntityState.Deleted, null) => ApiChangeType.Deleted,
                (EntityState.Added, null) => ApiChangeType.Created,
                (EntityState.Deleted, _) => (ApiChangeType?)null,  // the base row is deleted too (or only the extension was removed: not visible in the API)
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
