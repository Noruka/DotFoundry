using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Storage;

/// <summary>What a cleanup pass removed in an environment.</summary>
public sealed record StorageCleanupResult(int Attachments, int MediaFiles, int Objects);

/// <summary>
/// Daily storage cleanup across all environments: attachments whose record no longer exists (deleted via SQL or from
/// another system), <c>[Media]</c> field files no row references any more, and store objects without a row in
/// <c>dotfoundry.stored_file</c> (an upload whose transaction rolled back, or an already deleted file). Recent items
/// (<see cref="EffectiveFileStorage.OrphanGraceHours"/>) are spared: they may be about to be saved.
/// </summary>
public sealed class StorageCleanup(EnvironmentRegistry registry, FileStores stores, IServiceScopeFactory scopes, TimeProvider time, ILogger<StorageCleanup> logger)
{
    public const string RecurringJobId = "dotfoundry:storage-cleanup";

    /// <summary>Cleans every loaded environment (the recurring job).</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var runtime in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                var result = await CleanAsync(runtime, cancellationToken);
                logger.LogInformation("Storage cleanup of {Environment}: {Attachments} attachments, {Media} media files and {Objects} objects removed.",
                    runtime.Name, result.Attachments, result.MediaFiles, result.Objects);
            }
            catch (Exception ex) when (ex is StorageException or Npgsql.NpgsqlException)
            {
                logger.LogError(ex, "Storage cleanup of {Environment} failed.", runtime.Name);
            }
        }
    }

    /// <summary>One pass over an environment.</summary>
    public async Task<StorageCleanupResult> CleanAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken = default)
    {
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        return await CleanAsync(factory, EnvironmentFileStores.For(stores, runtime), cancellationToken);
    }

    /// <summary>
    /// One pass over the database of <paramref name="factory"/> (no company filter: all of them) and the environment prefix
    /// of every store it uses: an object is kept only while a row says it is in that store.
    /// </summary>
    public async Task<StorageCleanupResult> CleanAsync(IDbContextFactory<PlatformDbContext> factory, EnvironmentFileStores fileStores, CancellationToken cancellationToken = default)
    {
        var cutoff = time.GetUtcNow().AddHours(-stores.Settings.Current.OrphanGraceHours);
        int attachments = 0, media = 0;
        Dictionary<Guid, string> alive;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            context.CurrentCompany = null;
            var model = context.Metadata;
            if (model.FindTable(typeof(StoredFile)) is not { } files)
                return new(0, 0, 0);
            var filesTable = Quote(files.Schema, files.Name);
            var tables = model.Tables.Where(t => !t.IsExtension && t.IsStored && t.ClrType != typeof(StoredFile)).ToList();

            // Attachments whose record no longer exists.
            var withAttachments = await context.Set<StoredFile>().IgnoreQueryFilters().Where(f => f.RecordId != null && f.TableName != null)
                .Select(f => f.TableName!).Distinct().ToListAsync(cancellationToken);
            foreach (var table in tables.Where(t => withAttachments.Contains(t.QualifiedName)))
            {
                // Identifiers come from metadata and are quoted; values go as parameters.
                var sql = $"delete from {filesTable} f where f.table_name = {{0}} and f.record_id is not null and not exists (select 1 from {Quote(table.Schema, table.Name)} r where r.system_id = f.record_id)";
                attachments += await context.Database.ExecuteSqlRawAsync(sql, [table.QualifiedName], cancellationToken);
            }

            // [Media] field files no row references any more (including table extension fields).
            foreach (var table in tables)
            {
                foreach (var field in table.MediaFields)
                {
                    var sql = $"delete from {filesTable} f where f.table_name = {{0}} and f.field_name = {{1}} and f.record_id is null and f.system_created_at < {{2}} " +
                        $"and not exists (select 1 from {Quote(field.Owner.Schema, field.Owner.Name)} r where r.{Quote(field.Name)} = f.id)";
                    media += await context.Database.ExecuteSqlRawAsync(sql, [table.QualifiedName, field.Key, cutoff], cancellationToken);
                }
            }
            alive = (await context.Set<StoredFile>().IgnoreQueryFilters().Select(f => new { f.Id, f.Storage }).ToListAsync(cancellationToken))
                .ToDictionary(f => f.Id, f => fileStores.Normalize(f.Storage));
        }

        // Objects without a row in each store: also a copy left in a store the file no longer records (a migration that
        // could not delete its source).
        var objects = 0;
        var prefix = FileStorage.EnvironmentPrefix(fileStores.Database) + "files/";
        var codes = alive.Values.Append(fileStores.Normalize((await fileStores.ActiveAsync(cancellationToken)).Code)).ToHashSet(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            IBlobStore store;
            try
            {
                store = fileStores.ForFile(code);
            }
            catch (StorageException ex)
            {
                logger.LogWarning("Storage cleanup of {Database} skipped store {Store}: {Reason}", fileStores.Database, code, ex.Message);
                continue;
            }
            var orphans = new List<string>();
            await foreach (var blob in store.ListAsync(prefix, cancellationToken))
            {
                if (blob.LastModified >= cutoff) continue;
                if (Guid.TryParseExact(blob.Key[prefix.Length..], "N", out var id) && alive.TryGetValue(id, out var holder) && holder == code) continue;
                orphans.Add(blob.Key);
            }
            foreach (var key in orphans)
            {
                await store.DeleteAsync(key, cancellationToken);
                objects++;
            }
        }
        return new(attachments, media, objects);
    }

    private static string Quote(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
