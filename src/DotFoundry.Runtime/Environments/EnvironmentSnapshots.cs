using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>A saved database: the trash of a deleted environment or a copy of production taken before an update.</summary>
public sealed record EnvironmentSnapshot(string Database, SnapshotKind Kind, string Source, DateTimeOffset CreatedAt, string? Reason);

public enum SnapshotKind
{
    /// <summary>The database of a deleted environment, renamed.</summary>
    Trash,

    /// <summary>A copy of the production database taken before an extension update.</summary>
    Backup,
}

/// <summary>
/// Makes mistakes recoverable. Deleting an environment does not drop its database: it renames it
/// (<c>{prefix}t…</c>) and moves its files to that name. Before an extension is updated in a production environment its
/// database is copied (<c>{prefix}b…</c>, <c>create database … template …</c>, which briefly cuts the environment's
/// connections). Each saved database records its origin and creation time in its PostgreSQL comment; the daily job drops
/// them after <see cref="PlatformOptions.SnapshotRetentionDays"/> days, and with the last trash of an environment its
/// database role. Only the platform connects to a saved database (a deleted environment's role can no longer sign in). Restoring is manual
/// (docs/environments.md, "Recycle bin and backups").
/// </summary>
public sealed class EnvironmentSnapshots(EnvironmentRegistry registry, PlatformOptions options, TimeProvider time, ILogger<EnvironmentSnapshots> logger,
    Storage.FileStores? stores = null)
{
    public const string RecurringJobId = "dotfoundry:environment-snapshots";
    private const string CommentPrefix = "dotfoundry:";

    /// <summary>Copies the database of a production environment before changing it; throws <c>DF0388</c> if it cannot.</summary>
    public async Task<string> BackupAsync(EnvironmentRuntime environment, string reason, CancellationToken cancellationToken = default)
    {
        var source = new NpgsqlConnectionStringBuilder(environment.ConnectionString).Database!;
        var name = NameFor("backup", source);
        try
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(environment.ConnectionString));
            await using var admin = await OpenAdminAsync(cancellationToken);
            // A session can reconnect between the disconnect and the copy, so retry a few times.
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
            // A new database lets PUBLIC connect: without this, any environment role could open the copy.
            await registry.Roles.RevokePublicConnectAsync(name, cancellationToken);
            logger.LogInformation("Environment {Environment} backed up to {Database} before {Reason}.", environment.Name, name, reason);
            return name;
        }
        catch (Exception ex) when (ex is NpgsqlException)
        {
            throw new InvalidOperationException($"The environment {environment.Name} could not be backed up before {reason}, so nothing was changed: {ex.GetBaseException().Message} ({HardeningErrors.SnapshotFailed})", ex);
        }
    }

    /// <summary>Moves the database (and its files) of an environment being deleted to the trash; no-op if it does not exist.</summary>
    public async Task<string?> TrashAsync(string database, CancellationToken cancellationToken = default)
    {
        await using var admin = await OpenAdminAsync(cancellationToken);
        if (!await ExistsAsync(admin, database, cancellationToken)) return null;
        var external = await ExternalStoresAsync(database, cancellationToken);
        var name = NameFor("trash", database);
        await TerminateAsync(admin, database, cancellationToken);
        await ExecuteAsync(admin, $"alter database {Quote(database)} rename to {Quote(name)}", cancellationToken);
        await CommentAsync(admin, name, SnapshotKind.Trash, database, null, cancellationToken);
        foreach (var store in external)
        {
            await store.CopyPrefixAsync(Storage.FileStorage.EnvironmentPrefix(database), Storage.FileStorage.EnvironmentPrefix(name), cancellationToken);
            await store.DeletePrefixAsync(Storage.FileStorage.EnvironmentPrefix(database), cancellationToken);
        }
        logger.LogInformation("Database {Database} moved to the trash as {Trash}.", database, name);
        return name;
    }

    /// <summary>The saved databases on the server.</summary>
    public async Task<IReadOnlyList<EnvironmentSnapshot>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var admin = await OpenAdminAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(
            "select datname, shobj_description(oid, 'pg_database') from pg_database where shobj_description(oid, 'pg_database') like @prefix", admin);
        cmd.Parameters.AddWithValue("prefix", CommentPrefix + "%");
        var list = new List<EnvironmentSnapshot>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            // Only this installation's (its prefix): another installation sharing the server has its own.
            if (Parse(reader.GetString(0), reader.GetString(1)) is { } snapshot && snapshot.Source.StartsWith(options.EnvironmentDatabasePrefix, StringComparison.OrdinalIgnoreCase))
                list.Add(snapshot);
        return [.. list.OrderBy(s => s.CreatedAt)];
    }

    /// <summary>The daily job: drops anything saved longer ago than the retention period.</summary>
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task PurgeAsync(CancellationToken cancellationToken)
    {
        var limit = time.GetUtcNow().AddDays(-Math.Max(0, options.SnapshotRetentionDays));
        foreach (var snapshot in (await ListAsync(cancellationToken)).Where(s => s.CreatedAt < limit))
        {
            try
            {
                var external = snapshot.Kind == SnapshotKind.Trash ? await ExternalStoresAsync(snapshot.Database, cancellationToken) : [];
                await using (var admin = await OpenAdminAsync(cancellationToken))
                    await ExecuteAsync(admin, $"drop database if exists {Quote(snapshot.Database)} with (force)", cancellationToken);
                foreach (var store in external)
                    await store.DeletePrefixAsync(Storage.FileStorage.EnvironmentPrefix(snapshot.Database), cancellationToken);
                if (snapshot.Kind == SnapshotKind.Trash)
                    await registry.Roles.DropIfUnusedAsync(snapshot.Source, cancellationToken);
                logger.LogInformation("{Kind} {Database} of {Source} removed after {Days} days.", snapshot.Kind, snapshot.Database, snapshot.Source, options.SnapshotRetentionDays);
            }
            catch (Exception ex) when (ex is NpgsqlException or Storage.StorageException or IOException)
            {
                logger.LogError(ex, "{Kind} {Database} could not be removed.", snapshot.Kind, snapshot.Database);
            }
        }
    }

    /// <summary>
    /// Name of a saved database: prefix, <c>t</c> (trash) or <c>b</c> (backup), date and a hash, with no underscore after
    /// the prefix, so it never matches an environment (<c>{prefix}{customer}_{environment}</c>). Fits PostgreSQL's 63
    /// characters by shortening the prefix if needed.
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
        // dotfoundry:{kind}|{source}|{ISO date}|{reason}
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
        await using var cmd = new NpgsqlCommand("select pg_terminate_backend(pid) from pg_stat_activity where datname = @name and pid <> pg_backend_pid() and usesysid is not null and pg_has_role(usesysid, 'member')", admin);
        cmd.Parameters.AddWithValue("name", database);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(NpgsqlConnection admin, string sql, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(sql, admin);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// The platform's stores outside the database holding files of that database. An extension's store cannot be reached
    /// once its environment is gone: its objects stay where they are and a warning says so.
    /// </summary>
    private async Task<IReadOnlyList<Storage.IBlobStore>> ExternalStoresAsync(string database, CancellationToken cancellationToken)
    {
        if (stores is null) return [];
        var result = new List<Storage.IBlobStore>();
        foreach (var code in await stores.CodesInDatabaseAsync(database, cancellationToken))
        {
            if (stores.Settings.BuiltIn(code) is { } store)
            {
                if (!store.StoredWithEnvironmentDatabase && !result.Contains(store)) result.Add(store);
            }
            else
                logger.LogWarning("Files of {Database} in the extension store {Store} are not moved or deleted with it; remove them from that store if needed.", database, code);
        }
        return result;
    }
}
