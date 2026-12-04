using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Storage;

/// <summary>Lo que quitó una pasada de limpieza en un entorno.</summary>
public sealed record StorageCleanupResult(int Attachments, int MediaFiles, int Objects);

/// <summary>
/// Limpieza diaria del almacenamiento (15/10/2026), en todos los entornos: adjuntos cuyo registro ya no existe (borrado por
/// SQL o desde otro sistema), archivos de campos <c>[Media]</c> que ya no referencia ninguna fila y objetos del almacén sin
/// fila en <c>dotfoundry.stored_file</c> (una subida cuya transacción se revirtió, o un archivo ya borrado). Lo reciente
/// (<see cref="StorageOptions.OrphanGraceHours"/>) se respeta: puede estar a punto de guardarse.
/// </summary>
public sealed class StorageCleanup(EnvironmentRegistry registry, IBlobStore blobs, StorageOptions options, IServiceScopeFactory scopes, TimeProvider time, ILogger<StorageCleanup> logger)
{
    public const string RecurringJobId = "dotfoundry:storage-cleanup";

    /// <summary>Limpia todos los entornos cargados (el job recurrente).</summary>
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

    /// <summary>Una pasada sobre un entorno.</summary>
    public async Task<StorageCleanupResult> CleanAsync(EnvironmentRuntime runtime, CancellationToken cancellationToken = default)
    {
        await using var scope = runtime.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        return await CleanAsync(factory, runtime.DatabaseName, cancellationToken);
    }

    /// <summary>Una pasada sobre la base de datos de <paramref name="factory"/> (sin empresa: todas) y el prefijo de <paramref name="database"/>.</summary>
    public async Task<StorageCleanupResult> CleanAsync(IDbContextFactory<PlatformDbContext> factory, string database, CancellationToken cancellationToken = default)
    {
        var cutoff = time.GetUtcNow().AddHours(-options.OrphanGraceHours);
        int attachments = 0, media = 0;
        HashSet<Guid> alive;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            context.CurrentCompany = null;
            var model = context.Metadata;
            if (model.FindTable(typeof(StoredFile)) is not { } files)
                return new(0, 0, 0);
            var filesTable = Quote(files.Schema, files.Name);
            var tables = model.Tables.Where(t => !t.IsExtension && t.IsStored && t.ClrType != typeof(StoredFile)).ToList();

            // Adjuntos cuyo registro ya no existe.
            var withAttachments = await context.Set<StoredFile>().IgnoreQueryFilters().Where(f => f.RecordId != null && f.TableName != null)
                .Select(f => f.TableName!).Distinct().ToListAsync(cancellationToken);
            foreach (var table in tables.Where(t => withAttachments.Contains(t.QualifiedName)))
            {
                // Los identificadores salen de los metadatos y van entrecomillados; los valores, como parámetros.
                var sql = $"delete from {filesTable} f where f.table_name = {{0}} and f.record_id is not null and not exists (select 1 from {Quote(table.Schema, table.Name)} r where r.system_id = f.record_id)";
                attachments += await context.Database.ExecuteSqlRawAsync(sql, [table.QualifiedName], cancellationToken);
            }

            // Archivos de campos [Media] que ya no referencia ninguna fila (también los de un campo de extensión de tabla).
            foreach (var table in tables)
            {
                foreach (var field in table.MediaFields)
                {
                    var sql = $"delete from {filesTable} f where f.table_name = {{0}} and f.field_name = {{1}} and f.record_id is null and f.system_created_at < {{2}} " +
                        $"and not exists (select 1 from {Quote(field.Owner.Schema, field.Owner.Name)} r where r.{Quote(field.Name)} = f.id)";
                    media += await context.Database.ExecuteSqlRawAsync(sql, [table.QualifiedName, field.Key, cutoff], cancellationToken);
                }
            }
            alive = (await context.Set<StoredFile>().IgnoreQueryFilters().Select(f => f.Id).ToListAsync(cancellationToken)).ToHashSet();
        }

        // Objetos sin fila.
        var objects = 0;
        var prefix = FileStorage.EnvironmentPrefix(database) + "files/";
        var orphans = new List<string>();
        await foreach (var blob in blobs.ListAsync(prefix, cancellationToken))
        {
            if (blob.LastModified >= cutoff) continue;
            if (Guid.TryParseExact(blob.Key[prefix.Length..], "N", out var id) && alive.Contains(id)) continue;
            orphans.Add(blob.Key);
        }
        foreach (var key in orphans)
        {
            await blobs.DeleteAsync(key, cancellationToken);
            objects++;
        }
        return new(attachments, media, objects);
    }

    private static string Quote(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
