using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.ControlPlane;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Creates, copies and deletes environment databases (create one, copy production to a sandbox). The screen leaves the
/// <c>dotfoundry_control.environment</c> rows in the requested state (Creating, Copying, Deleting) and these methods, which
/// run in a Hangfire job (queue <see cref="EnvironmentJobs.Queue"/>) or at startup, do the work and leave Active or Failed
/// with the details.
/// </summary>
public sealed partial class EnvironmentProvisioner(EnvironmentRegistry registry, PlatformOptions options, IServiceScopeFactory scopes, TimeProvider time, ILogger<EnvironmentProvisioner> logger,
    EnvironmentSnapshots snapshots, Storage.FileStores? stores = null, Hosting.ContainerEnvironments? containers = null)
{
    /// <summary>Valid environment name: lowercase letters, digits and hyphens, 2 to 40 characters (no spaces).</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex("^[a-z][a-z0-9-]{1,39}$")]
    private static partial Regex NamePattern();

    /// <summary>
    /// Valid customer code (the tenant in the address): lowercase letters, digits and hyphens, 2 to 40 characters, starting
    /// with a letter or digit, so a GUID fits as a code (<c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>).
    /// </summary>
    public static bool IsValidCustomerCode(string? code) => code is not null && CustomerCodePattern().IsMatch(code);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,39}$")]
    private static partial Regex CustomerCodePattern();

    /// <summary>
    /// Canonical form of a customer code: no spaces and lowercase; a GUID written in any form (uppercase, braces, no hyphens)
    /// becomes <c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>.
    /// </summary>
    public static string NormalizeCustomerCode(string code)
    {
        code = code.Trim();
        return Guid.TryParse(code, out var guid) ? guid.ToString("D") : code.ToLowerInvariant();
    }

    /// <summary>
    /// Name of an environment's database: prefix, customer and environment, with safe characters only. PostgreSQL truncates
    /// identifiers to 63 characters, and two truncated environments could collide: if it does not fit, it is shortened and a
    /// hash of the full name is appended.
    /// </summary>
    public string DatabaseNameFor(string customerCode, string environmentName)
    {
        var raw = $"{options.EnvironmentDatabasePrefix}{customerCode}_{environmentName}".ToLowerInvariant();
        var safe = new string(raw.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        if (safe.Length <= 63) return safe;
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(safe)))[..8];
        return $"{safe[..54]}_{hash}";
    }

    /// <summary>
    /// With no environments on the control plane, creates inline (without Hangfire) the default customer and production
    /// environment with its first company, so the platform is usable without going through the admin center. If environments
    /// are registered but none loaded (they failed), it does not create another.
    /// </summary>
    public async Task EnsureDefaultEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        if (registry.Environments.Count > 0)
            return;
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        var control = scope.ServiceProvider.GetRequiredService<ControlPlaneService>();
        if ((await control.ListEnvironmentsAsync(cancellationToken)).Count > 0)
            return;
        logger.LogInformation("Empty control plane: creating customer {Customer} with environment {Environment} and company {Company}.", options.DefaultCustomerCode, options.DefaultEnvironmentName, options.DefaultCompanyName);
        await control.SaveCustomerAsync(options.DefaultCustomerCode, options.DefaultCustomerName, null, cancellationToken);
        await control.RegisterDefaultEnvironmentAsync(options.DefaultCustomerCode, options.DefaultEnvironmentName, cancellationToken);
        await CreateAsync(options.DefaultEnvironmentName, options.DefaultCompanyName, cancellationToken);
    }

    /// <summary>Creates the environment's database, synchronizes its schema, creates its first company and marks it Active.</summary>
    public async Task CreateAsync(string environmentName, string firstCompany, CancellationToken cancellationToken = default)
    {
        var environment = await LoadAsync(environmentName, cancellationToken);
        if (environment is null) return;
        try
        {
            await using (var admin = await OpenAdminAsync(cancellationToken))
            {
                if (!await DatabaseExistsAsync(admin, environment.DatabaseName, cancellationToken))
                    await ExecuteAsync(admin, $"create database {Quote(environment.DatabaseName)}", cancellationToken);
            }
            // A container environment is prepared here too (schema and first company) and then left to its container,
            // which starts with the first request.
            var runtime = await registry.RegisterAsync(environment, cancellationToken);
            await EnsureCompanyAsync(runtime, firstCompany, cancellationToken);
            if (environment.Hosting == EnvironmentHosting.Container)
                registry.SetRemote(environment);
            await MarkAsync(environmentName, EnvironmentState.Active, "OK  Environment created.", cancellationToken);
            logger.LogInformation("Environment {Environment} created in database {Database}.", environmentName, environment.DatabaseName);
        }
        catch (Exception ex) when (ex is NpgsqlException or DestructiveSchemaChangeException or Metadata.MetadataException or InvalidOperationException)
        {
            await MarkAsync(environmentName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be created.", environmentName);
        }
    }

    /// <summary>
    /// Copies an environment to a new one (production to a sandbox for testing): <c>create database … template …</c>, which
    /// requires nobody to be connected to the source, so its connections are closed first; open sessions on the source
    /// reconnect automatically. Installed packages and companies travel with the data.
    /// </summary>
    public async Task CopyAsync(string sourceName, string targetName, CancellationToken cancellationToken = default)
    {
        var target = await LoadAsync(targetName, cancellationToken);
        if (target is null) return;
        var source = await LoadAsync(sourceName, cancellationToken);
        try
        {
            if (source is null || source.State != EnvironmentState.Active)
                throw new InvalidOperationException($"Environment '{sourceName}' is not active and cannot be copied.");
            if (registry.Find(sourceName) is { } sourceRuntime)
                NpgsqlConnection.ClearPool(new NpgsqlConnection(sourceRuntime.ConnectionString));
            await using (var admin = await OpenAdminAsync(cancellationToken))
            {
                if (!await DatabaseExistsAsync(admin, target.DatabaseName, cancellationToken))
                    await CreateFromTemplateAsync(admin, source.DatabaseName, target.DatabaseName, cancellationToken);
            }
            // The source's own job storage (an environment in a container keeps it in its database) does not travel: the
            // copy starts without queued work.
            await using (var copy = new NpgsqlConnection(registry.ConnectionStringFor(target.DatabaseName, maxPoolSize: 1)))
            {
                await copy.OpenAsync(cancellationToken);
                await ExecuteAsync(copy, "drop schema if exists hangfire cascade", cancellationToken);
            }
            NpgsqlConnection.ClearPool(new NpgsqlConnection(registry.ConnectionStringFor(target.DatabaseName, maxPoolSize: 1)));
            // Files travel with the data: those in the database store were copied with it; for every other store the files
            // record, the environment prefix is copied (in S3, server side) before marking it Active, so nobody sees the new
            // environment with file rows whose content is not there yet. A retry starts from scratch.
            var files = 0;
            await using (var copy = new NpgsqlConnection(registry.ConnectionStringFor(target.DatabaseName, maxPoolSize: 1)))
            {
                await copy.OpenAsync(cancellationToken);
                await using var count = new NpgsqlCommand("select count(*) from dotfoundry.stored_file", copy);
                try
                {
                    files = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));
                }
                catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
                {
                }
            }
            if (stores is not null)
            {
                var targetPrefix = Storage.FileStorage.EnvironmentPrefix(target.DatabaseName);
                foreach (var (_, store) in await stores.ExternalStoresAsync(source.DatabaseName, source.Name, cancellationToken))
                {
                    await store.DeletePrefixAsync(targetPrefix, cancellationToken);
                    await store.CopyPrefixAsync(Storage.FileStorage.EnvironmentPrefix(source.DatabaseName), targetPrefix, cancellationToken);
                }
                await stores.CopyConfigurationAsync(source.Name, target.Name, cancellationToken);
            }
            if (target.Hosting == EnvironmentHosting.Container)
                registry.SetRemote(target);
            else
                await registry.RegisterAsync(target, cancellationToken);
            await MarkAsync(targetName, EnvironmentState.Active, $"OK  Copied from {sourceName} ({files} files).", cancellationToken);
            logger.LogInformation("Environment {Environment} copied from {Source} with {Files} files.", targetName, sourceName, files);
        }
        catch (Exception ex) when (ex is NpgsqlException or DestructiveSchemaChangeException or Metadata.MetadataException or InvalidOperationException or Storage.StorageException or IOException)
        {
            await MarkAsync(targetName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be copied from {Source}.", targetName, sourceName);
        }
    }

    /// <summary>
    /// Removes the environment from sessions, moves its database and files to the trash (<see cref="EnvironmentSnapshots"/>;
    /// they are dropped after the retention days) and deletes its row.
    /// </summary>
    public async Task DeleteAsync(string environmentName, CancellationToken cancellationToken = default)
    {
        var environment = await LoadAsync(environmentName, cancellationToken);
        if (environment is null) return;
        try
        {
            registry.Remove(environmentName);
            if (containers is not null)
                await containers.RemoveAsync(environmentName, cancellationToken);
            var trash = await snapshots.TrashAsync(environment.DatabaseName, cancellationToken);
            await registry.Roles.DisableAsync(environment.DatabaseName, cancellationToken);
            await using var scope = registry.ControlPlane.CreateScope(scopes);
            await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
            {
                var row = await context.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == environmentName, cancellationToken);
                if (row is not null) context.Remove(row);
            }, cancellationToken);
            logger.LogInformation("Environment {Environment} deleted; its database {Database} is in the trash as {Trash}.", environmentName, environment.DatabaseName, trash);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or Storage.StorageException or IOException or Hosting.ContainerHostingException or HttpRequestException)
        {
            await MarkAsync(environmentName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be deleted.", environmentName);
        }
    }

    /// <summary>
    /// Moves an active environment between the main instance and its own container. To a container: it is unloaded here and
    /// its container starts with the next request. Back: the container is removed and the environment is loaded here. Open
    /// sessions reconnect.
    /// </summary>
    public async Task MoveAsync(string environmentName, EnvironmentHosting target, CancellationToken cancellationToken = default)
    {
        var environment = await LoadAsync(environmentName, cancellationToken);
        if (environment is null) return;
        try
        {
            if (target == EnvironmentHosting.Container && containers is null)
                throw new InvalidOperationException($"No container provider is configured (DotFoundry:Hosting:Provider). ({Hosting.HostingErrors.NoProvider})");
            await using (var scope = registry.ControlPlane.CreateScope(scopes))
            {
                await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
                {
                    var row = await context.Set<TenantEnvironment>().FirstAsync(e => e.Name == environmentName, cancellationToken);
                    row.Hosting = target;
                }, cancellationToken);
            }
            environment.Hosting = target;
            if (target == EnvironmentHosting.Container)
            {
                registry.SetRemote(environment);
            }
            else
            {
                if (containers is not null)
                    await containers.RemoveAsync(environmentName, cancellationToken);
                await registry.RegisterAsync(environment, cancellationToken);
            }
            await MarkAsync(environmentName, EnvironmentState.Active, target == EnvironmentHosting.Container
                ? "OK  Moved to its own container."
                : "OK  Moved to the main instance.", cancellationToken);
            logger.LogInformation("Environment {Environment} moved: {Hosting}.", environmentName, target);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or DestructiveSchemaChangeException or Metadata.MetadataException
            or Hosting.ContainerHostingException or HttpRequestException)
        {
            await MarkAsync(environmentName, EnvironmentState.Active, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be moved.", environmentName);
        }
    }

    /// <summary>Creates the company if it does not exist (the environment's first, or one a copied environment already has).</summary>
    public async Task EnsureCompanyAsync(EnvironmentRuntime runtime, string companyName, CancellationToken cancellationToken = default)
    {
        await using var scope = runtime.CreateScope(scopes);
        var created = false;
        await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
        {
            if (await context.Set<Company>().AnyAsync(c => c.Name == companyName, cancellationToken)) return;
            context.Add(new Company { Name = companyName, DisplayName = companyName });
            created = true;
        }, cancellationToken);
        // Per-company installation of the environment's extensions for the newly created company.
        if (created)
            await scope.ServiceProvider.GetRequiredService<Extensibility.ExtensionLifecycleRunner>().CompanyCreatedAsync(runtime, companyName, cancellationToken);
    }

    private async Task<TenantEnvironment?> LoadAsync(string name, CancellationToken cancellationToken)
    {
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        return await context.Set<TenantEnvironment>().AsNoTracking().FirstOrDefaultAsync(e => e.Name == name, cancellationToken);
    }

    private async Task MarkAsync(string name, EnvironmentState state, string message, CancellationToken cancellationToken)
    {
        await using var scope = registry.ControlPlane.CreateScope(scopes);
        await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
        {
            var row = await context.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == name, cancellationToken);
            if (row is null) return;
            row.State = state;
            row.StatusMessage = message;
            if (state == EnvironmentState.Active) row.ReadyAt = time.GetUtcNow();
        }, cancellationToken);
    }

    private async Task<NpgsqlConnection> OpenAdminAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(registry.ControlConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<bool> DatabaseExistsAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("select 1 from pg_database where datname = @name", admin);
        cmd.Parameters.AddWithValue("name", database);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>
    /// <c>create database … template …</c> needs the source without connections; an environment in a container reconnects
    /// on its own, so the copy closes them and tries again a few times.
    /// </summary>
    private static async Task CreateFromTemplateAsync(NpgsqlConnection admin, string source, string target, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await TerminateConnectionsAsync(admin, source, cancellationToken);
            try
            {
                await ExecuteAsync(admin, $"create database {Quote(target)} template {Quote(source)}", cancellationToken);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ObjectInUse && attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }
    }

    private static async Task TerminateConnectionsAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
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

    /// <summary>Quoted identifier for <c>create database</c>, which does not accept parameters.</summary>
    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}

/// <summary>Provisioning Hangfire jobs, on their own queue so they do not wait behind package validations.</summary>
public sealed class EnvironmentJobs(EnvironmentProvisioner provisioner)
{
    public const string Queue = "environments";

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task CreateAsync(string environment, string firstCompany, CancellationToken cancellationToken) => provisioner.CreateAsync(environment, firstCompany, cancellationToken);

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task CopyAsync(string source, string target, CancellationToken cancellationToken) => provisioner.CopyAsync(source, target, cancellationToken);

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task MoveAsync(string environment, EnvironmentHosting target, CancellationToken cancellationToken) => provisioner.MoveAsync(environment, target, cancellationToken);

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task DeleteAsync(string environment, CancellationToken cancellationToken) => provisioner.DeleteAsync(environment, cancellationToken);
}
