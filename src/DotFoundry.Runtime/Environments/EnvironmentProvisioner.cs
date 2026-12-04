using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using DotFoundry.ControlPlane;
using DotFoundry.Data;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Crea, copia y borra las bases de datos de los entornos (crear uno, copiar producción a un
/// sandbox). Las filas de <c>dotfoundry_control.environment</c> las deja la pantalla con el
/// estado pedido (Creating, Copying, Deleting) y estos métodos, que corren en un job de Hangfire (cola
/// <see cref="EnvironmentJobs.Queue"/>) o al arrancar, hacen el trabajo y dejan Active o Failed con el detalle.
/// </summary>
public sealed partial class EnvironmentProvisioner(EnvironmentRegistry registry, PlatformOptions options, IServiceScopeFactory scopes, TimeProvider time, ILogger<EnvironmentProvisioner> logger,
    EnvironmentSnapshots snapshots, Storage.IBlobStore? blobs = null)
{
    /// <summary>Nombre de entorno válido: minúsculas, dígitos y guiones, de 2 a 40 caracteres (sin espacios).</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex("^[a-z][a-z0-9-]{1,39}$")]
    private static partial Regex NamePattern();

    /// <summary>
    /// Código de cliente válido (el tenant de la dirección): minúsculas, dígitos y guiones, de 2 a 40 caracteres, empezando por
    /// letra o dígito, para que quepa un GUID como código (<c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>).
    /// </summary>
    public static bool IsValidCustomerCode(string? code) => code is not null && CustomerCodePattern().IsMatch(code);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,39}$")]
    private static partial Regex CustomerCodePattern();

    /// <summary>
    /// Forma canónica de un código de cliente: sin espacios y en minúsculas; un GUID escrito de cualquier forma
    /// (mayúsculas, llaves, sin guiones) queda como <c>77f3b87b-3ce3-472c-b539-8f7f349b4feb</c>.
    /// </summary>
    public static string NormalizeCustomerCode(string code)
    {
        code = code.Trim();
        return Guid.TryParse(code, out var guid) ? guid.ToString("D") : code.ToLowerInvariant();
    }

    /// <summary>
    /// Nombre de la base de datos de un entorno: prefijo, cliente y entorno, solo con caracteres seguros. PostgreSQL corta los
    /// identificadores a 63 caracteres, y dos entornos cortados podrían coincidir: si no cabe, se acorta y se le añade una
    /// huella del nombre completo.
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
    /// Con el plano de control sin entornos, crea en línea (sin Hangfire) el cliente y el entorno de producción por defecto
    /// con su primera empresa, para que la plataforma sea usable sin pasar por el centro de administración. Si hay entornos
    /// registrados pero ninguno cargó (fallaron), no crea otro.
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

    /// <summary>Crea la base de datos del entorno, sincroniza su esquema, crea su primera empresa y lo deja Active.</summary>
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
            var runtime = await registry.RegisterAsync(environment, cancellationToken);
            await EnsureCompanyAsync(runtime, firstCompany, cancellationToken);
            await MarkAsync(environmentName, EnvironmentState.Active, "OK  Environment created.", cancellationToken);
            using (var licensing = scopes.CreateScope())
                Licensing.LicenseHeartbeat.Enqueue(licensing.ServiceProvider, environmentName);
            logger.LogInformation("Environment {Environment} created in database {Database}.", environmentName, environment.DatabaseName);
        }
        catch (Exception ex) when (ex is NpgsqlException or DestructiveSchemaChangeException or Metadata.MetadataException or InvalidOperationException)
        {
            await MarkAsync(environmentName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be created.", environmentName);
        }
    }

    /// <summary>
    /// Copia un entorno a otro nuevo (producción a sandbox para probar): <c>create database … template …</c>, que exige que
    /// nadie esté conectado al origen, así que primero se cierran sus conexiones; las sesiones abiertas del origen se
    /// reconectan solas. Los paquetes instalados y las empresas viajan con los datos.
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
                {
                    await TerminateConnectionsAsync(admin, source.DatabaseName, cancellationToken);
                    await ExecuteAsync(admin, $"create database {Quote(target.DatabaseName)} template {Quote(source.DatabaseName)}", cancellationToken);
                }
            }
            // Los archivos viajan con los datos: se copia el prefijo del entorno (en S3, en el propio servicio) antes de dejarlo
            // Active, así nadie ve el entorno nuevo con filas de archivos cuyo contenido aún no está. Un reintento empieza de cero.
            var files = 0;
            if (blobs is not null)
            {
                var targetPrefix = Storage.FileStorage.EnvironmentPrefix(target.DatabaseName);
                await blobs.DeletePrefixAsync(targetPrefix, cancellationToken);
                files = await blobs.CopyPrefixAsync(Storage.FileStorage.EnvironmentPrefix(source.DatabaseName), targetPrefix, cancellationToken);
            }
            await registry.RegisterAsync(target, cancellationToken);
            await MarkAsync(targetName, EnvironmentState.Active, $"OK  Copied from {sourceName} ({files} files).", cancellationToken);
            using (var licensing = scopes.CreateScope())
                Licensing.LicenseHeartbeat.Enqueue(licensing.ServiceProvider, targetName);
            logger.LogInformation("Environment {Environment} copied from {Source} with {Files} files.", targetName, sourceName, files);
        }
        catch (Exception ex) when (ex is NpgsqlException or DestructiveSchemaChangeException or Metadata.MetadataException or InvalidOperationException or Storage.StorageException or IOException)
        {
            await MarkAsync(targetName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be copied from {Source}.", targetName, sourceName);
        }
    }

    /// <summary>
    /// Quita el entorno de las sesiones, lleva su base de datos y sus archivos a la papelera (<see cref="EnvironmentSnapshots"/>,
    /// 03/12/2026: se eliminan pasados los días de retención) y borra su fila.
    /// </summary>
    public async Task DeleteAsync(string environmentName, CancellationToken cancellationToken = default)
    {
        var environment = await LoadAsync(environmentName, cancellationToken);
        if (environment is null) return;
        try
        {
            registry.Remove(environmentName);
            var trash = await snapshots.TrashAsync(environment.DatabaseName, cancellationToken);
            await using var scope = registry.ControlPlane.CreateScope(scopes);
            await UnitOfWorkScope.RunAsync(scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(), async context =>
            {
                var row = await context.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == environmentName, cancellationToken);
                if (row is not null) context.Remove(row);
            }, cancellationToken);
            logger.LogInformation("Environment {Environment} deleted; its database {Database} is in the trash as {Trash}.", environmentName, environment.DatabaseName, trash);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or Storage.StorageException or IOException)
        {
            await MarkAsync(environmentName, EnvironmentState.Failed, $"ERR {ex.GetBaseException().Message}", cancellationToken);
            logger.LogError(ex, "Environment {Environment} could not be deleted.", environmentName);
        }
    }

    /// <summary>Crea la empresa si no existe (la primera del entorno, o la de un entorno copiado que ya la trae).</summary>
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
        // La instalación por empresa de las extensiones del entorno para la empresa recién creada.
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

    private static async Task TerminateConnectionsAsync(NpgsqlConnection admin, string database, CancellationToken cancellationToken)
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

    /// <summary>Identificador entrecomillado para <c>create database</c>, que no admite parámetros.</summary>
    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}

/// <summary>Jobs de Hangfire del aprovisionamiento, en su propia cola para no esperar detrás de las validaciones de paquetes.</summary>
public sealed class EnvironmentJobs(EnvironmentProvisioner provisioner)
{
    public const string Queue = "environments";

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task CreateAsync(string environment, string firstCompany, CancellationToken cancellationToken) => provisioner.CreateAsync(environment, firstCompany, cancellationToken);

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task CopyAsync(string source, string target, CancellationToken cancellationToken) => provisioner.CopyAsync(source, target, cancellationToken);

    [Hangfire.Queue(Queue), Hangfire.AutomaticRetry(Attempts = 0)]
    public Task DeleteAsync(string environment, CancellationToken cancellationToken) => provisioner.DeleteAsync(environment, cancellationToken);
}
