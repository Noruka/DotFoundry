using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>Una base de datos guardada: la papelera de un entorno borrado o la copia de una producción antes de actualizarla.</summary>
public sealed record EnvironmentSnapshot(string Database, SnapshotKind Kind, string Source, DateTimeOffset CreatedAt, string? Reason);

public enum SnapshotKind
{
    /// <summary>La base de un entorno borrado, con otro nombre.</summary>
    Trash,

    /// <summary>Una copia de la base de producción hecha antes de actualizar una extensión.</summary>
    Backup,
}

/// <summary>
/// Que un error no sea definitivo (hallazgo 8 del informe de solidez, 03/12/2026). Borrar un entorno no elimina su base: la
/// cambia de nombre (<c>{prefijo}t…</c>) y mueve sus archivos a ese nombre. Antes de actualizar una extensión en un
/// entorno de producción se hace una copia de su base (<c>{prefijo}b…</c>, <c>create database … template …</c>, que
/// corta un instante las conexiones del entorno). Cada base guardada lleva en su comentario de PostgreSQL de dónde viene y
/// cuándo se hizo; el job diario las elimina pasados <see cref="PlatformOptions.SnapshotRetentionDays"/> días. Restaurar es
/// a mano (docs/entornos.md, «Papelera y copias»).
/// </summary>
public sealed class EnvironmentSnapshots(EnvironmentRegistry registry, PlatformOptions options, TimeProvider time, ILogger<EnvironmentSnapshots> logger,
    Storage.IBlobStore? blobs = null)
{
    public const string RecurringJobId = "dotfoundry:environment-snapshots";
    private const string CommentPrefix = "dotfoundry:";

    /// <summary>Copia la base de un entorno de producción antes de cambiarlo; si no se puede, lanza con <c>DF0388</c>.</summary>
    public async Task<string> BackupAsync(EnvironmentRuntime environment, string reason, CancellationToken cancellationToken = default)
    {
        var source = new NpgsqlConnectionStringBuilder(environment.ConnectionString).Database!;
        var name = NameFor("backup", source);
        try
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(environment.ConnectionString));
            await using var admin = await OpenAdminAsync(cancellationToken);
            // Una sesión puede volver a conectarse entre el corte y la copia: se reintenta unas veces.
            for (var attempt = 1; ; attempt++)
            {
                await TerminateAsync(admin, source, cancellationToken);
                try
                {
                    await ExecuteAsync(admin, $"create database {Quote(name)} template {Quote(source)}", cancellationToken);
                    break;
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ObjectInUse && attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
                }
            }
            await CommentAsync(admin, name, SnapshotKind.Backup, source, reason, cancellationToken);
            logger.LogInformation("Environment {Environment} backed up to {Database} before {Reason}.", environment.Name, name, reason);
            return name;
        }
        catch (Exception ex) when (ex is NpgsqlException)
        {
            throw new InvalidOperationException($"The environment {environment.Name} could not be backed up before {reason}, so nothing was changed: {ex.GetBaseException().Message} ({HardeningErrors.SnapshotFailed})", ex);
        }
    }

    /// <summary>Lleva a la papelera la base de un entorno que se borra (y sus archivos); no hace nada si la base no existe.</summary>
    public async Task<string?> TrashAsync(string database, CancellationToken cancellationToken = default)
    {
        await using var admin = await OpenAdminAsync(cancellationToken);
        if (!await ExistsAsync(admin, database, cancellationToken)) return null;
        var name = NameFor("trash", database);
        await TerminateAsync(admin, database, cancellationToken);
        await ExecuteAsync(admin, $"alter database {Quote(database)} rename to {Quote(name)}", cancellationToken);
        await CommentAsync(admin, name, SnapshotKind.Trash, database, null, cancellationToken);
        if (blobs is not null)
        {
            await blobs.CopyPrefixAsync(Storage.FileStorage.EnvironmentPrefix(database), Storage.FileStorage.EnvironmentPrefix(name), cancellationToken);
            await blobs.DeletePrefixAsync(Storage.FileStorage.EnvironmentPrefix(database), cancellationToken);
        }
        logger.LogInformation("Database {Database} moved to the trash as {Trash}.", database, name);
        return name;
    }

    /// <summary>Las bases guardadas del servidor.</summary>
    public async Task<IReadOnlyList<EnvironmentSnapshot>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var admin = await OpenAdminAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(
            "select datname, shobj_description(oid, 'pg_database') from pg_database where shobj_description(oid, 'pg_database') like @prefix", admin);
        cmd.Parameters.AddWithValue("prefix", CommentPrefix + "%");
        var list = new List<EnvironmentSnapshot>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            // Solo las de esta instalación (bases de su prefijo): otra que comparta el servidor tiene las suyas.
            if (Parse(reader.GetString(0), reader.GetString(1)) is { } snapshot && snapshot.Source.StartsWith(options.EnvironmentDatabasePrefix, StringComparison.OrdinalIgnoreCase))
                list.Add(snapshot);
        return [.. list.OrderBy(s => s.CreatedAt)];
    }

    /// <summary>El job diario: elimina lo guardado hace más de los días de retención.</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task PurgeAsync(CancellationToken cancellationToken)
    {
        var limit = time.GetUtcNow().AddDays(-Math.Max(0, options.SnapshotRetentionDays));
        foreach (var snapshot in (await ListAsync(cancellationToken)).Where(s => s.CreatedAt < limit))
        {
            try
            {
                await using (var admin = await OpenAdminAsync(cancellationToken))
                    await ExecuteAsync(admin, $"drop database if exists {Quote(snapshot.Database)} with (force)", cancellationToken);
                if (blobs is not null && snapshot.Kind == SnapshotKind.Trash)
                    await blobs.DeletePrefixAsync(Storage.FileStorage.EnvironmentPrefix(snapshot.Database), cancellationToken);
                logger.LogInformation("{Kind} {Database} of {Source} removed after {Days} days.", snapshot.Kind, snapshot.Database, snapshot.Source, options.SnapshotRetentionDays);
            }
            catch (Exception ex) when (ex is NpgsqlException or Storage.StorageException or IOException)
            {
                logger.LogError(ex, "{Kind} {Database} could not be removed.", snapshot.Kind, snapshot.Database);
            }
        }
    }

    /// <summary>
    /// Nombre de una base guardada: prefijo, <c>t</c> (papelera) o <c>b</c> (copia), fecha y una huella, sin guion bajo
    /// detrás del prefijo, así que no coincide con ningún entorno (<c>{prefijo}{cliente}_{entorno}</c>). Cabe en los 63
    /// caracteres de PostgreSQL acortando el prefijo si hace falta.
    /// </summary>
    private string NameFor(string kind, string source)
    {
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source + Guid.NewGuid())))[..8];
        var tail = $"{kind[0]}{time.GetUtcNow():yyMMddHHmmss}{hash}";
        var prefix = options.EnvironmentDatabasePrefix.ToLowerInvariant();
        return (prefix.Length + tail.Length > 63 ? prefix[..(63 - tail.Length)] : prefix) + tail;
    }

    private static EnvironmentSnapshot? Parse(string database, string comment)
    {
        // dotfoundry:{tipo}|{origen}|{fecha ISO}|{motivo}
        var parts = comment[CommentPrefix.Length..].Split('|', 4);
        if (parts.Length < 3 || !Enum.TryParse<SnapshotKind>(parts[0], ignoreCase: true, out var kind)
            || !DateTimeOffset.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
            return null;
        return new EnvironmentSnapshot(database, kind, parts[1], at, parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null);
    }

    private async Task CommentAsync(NpgsqlConnection admin, string database, SnapshotKind kind, string source, string? reason, CancellationToken cancellationToken)
    {
        var text = $"{CommentPrefix}{kind.ToString().ToLowerInvariant()}|{source}|{time.GetUtcNow():O}|{reason?.Replace('|', '/')}";
        await ExecuteAsync(admin, $"comment on database {Quote(database)} is '{text.Replace("'", "''")}'", cancellationToken);
    }

    private async Task<NpgsqlConnection> OpenAdminAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(registry.ControlConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("select 1 from pg_database where datname = @name", admin);
        cmd.Parameters.AddWithValue("name", database);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task TerminateAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("select pg_terminate_backend(pid) from pg_stat_activity where datname = @name and pid <> pg_backend_pid()", admin);
        cmd.Parameters.AddWithValue("name", database);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(NpgsqlConnection admin, string sql, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(sql, admin);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
