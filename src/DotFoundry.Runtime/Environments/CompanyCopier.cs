using System.Data.Common;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Events;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Security;
using DotFoundry.Runtime.Storage;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// «Copy company» (20/11/2026): crea una empresa con todos los datos de otra del mismo entorno.
/// <see cref="StartAsync"/> registra la empresa nueva en estado <see cref="CompanyStatus.Copying"/> y encola la copia en la
/// cola <c>environments</c>; <see cref="CopyAsync"/> la hace en una sola transacción, con una sentencia
/// <c>insert … select</c> por tabla por empresa (las de <c>CopyWithCompany = false</c> no), en orden de dependencias. Cada fila
/// copiada recibe un <c>SystemId</c> nuevo y toda columna <c>uuid</c> que apuntaba a una fila copiada (una relación a
/// <c>SystemId</c>, una extensión de tabla, un adjunto, un campo <c>[Media]</c>) apunta a la copia. Los archivos se copian
/// como objetos nuevos del almacenamiento. Los pasos de instalación por empresa no se ejecutan (los datos ya vienen
/// copiados); se publica <see cref="CompanyCopied"/> para que una extensión ajuste lo suyo.
/// </summary>
public sealed class CompanyCopier(
    IDbContextFactory<PlatformDbContext> factory,
    EnvironmentAccessor session,
    IServiceProvider services,
    ILogger<CompanyCopier> logger,
    IPermissions? permissions = null)
{
    private const string MapTable = "pg_temp.dotfoundry_copy_map";

    private readonly IPermissions _permissions = permissions ?? AllowAllPermissions.Instance;

    /// <summary>
    /// Registra <paramref name="target"/> como copia de <paramref name="source"/> y encola la copia (sin cola de trabajos, la
    /// hace al momento). Hace falta el permiso de crear empresas.
    /// </summary>
    public async Task<Company> StartAsync(string source, string target, string? displayName, CancellationToken cancellationToken = default)
    {
        _permissions.Require(typeof(Company), TablePermission.Insert);
        target = target.Trim();
        if (target.Length is 0 or > MetadataCompiler.CompanyNameMaxLength)
            throw new PlatformException(T("The company name must have 1 to {0} characters.", MetadataCompiler.CompanyNameMaxLength));
        var company = new Company
        {
            Name = target,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? target : displayName.Trim(),
            Status = CompanyStatus.Copying,
            StatusMessage = T("Copying from {0}.", source),
        };
        await using (var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken))
        {
            var from = await scope.Context.Set<Company>().FirstOrDefaultAsync(c => c.Name == source, cancellationToken)
                ?? throw new PlatformException(T("Company '{0}' does not exist.", source));
            if (from.Status != CompanyStatus.Active)
                throw new PlatformException(T("Company '{0}' is not active and cannot be copied.", source));
            if (await scope.Context.Set<Company>().AnyAsync(c => c.Name == target, cancellationToken))
                throw new PlatformException(T("A company named '{0}' already exists in this environment.", target));
            scope.Context.Add(company);
            await scope.CompleteAsync(cancellationToken);
        }
        if (services.GetService<IBackgroundJobClient>() is { } jobs)
        {
            var environment = session.Current.Name;
            jobs.Enqueue<CompanyJobs>(j => j.CopyAsync(environment, source, target, CancellationToken.None));
        }
        else
        {
            await CopyAsync(source, target, cancellationToken);
        }
        return company;
    }

    /// <summary>
    /// Copia los datos y deja la empresa <see cref="CompanyStatus.Active"/>; si algo falla no queda nada copiado y la empresa
    /// queda <see cref="CompanyStatus.Failed"/> con el error. Corre en el entorno de la sesión (el trabajo lo fija).
    /// </summary>
    public async Task CopyAsync(string source, string target, CancellationToken cancellationToken = default)
    {
        CompanyStatus status;
        string message;
        try
        {
            var (rows, files) = await CopyDataAsync(source, target, cancellationToken);
            (status, message) = (CompanyStatus.Active, T("Copied from {0}: {1} rows and {2} files.", source, rows, files));
            logger.LogInformation("Company {Target} copied from {Source}: {Rows} rows, {Files} files.", target, source, rows, files);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            (status, message) = (CompanyStatus.Failed, ex is PlatformException ? ex.Message : ex.GetBaseException().Message);
            logger.LogError(ex, "Company {Target} could not be copied from {Source}.", target, source);
        }
        if (message.Length > 500) message = message[..500];
        await using var context = await factory.CreateDbContextAsync(CancellationToken.None);
        await context.Set<Company>().Where(c => c.Name == target).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, status)
            .SetProperty(c => c.StatusMessage, message), CancellationToken.None);
    }

    /// <summary>Las tablas que copia «Copy company», en orden: cada una después de las que referencia (las compañeras, tras su tabla).</summary>
    public static IReadOnlyList<TableMetadata> TablesToCopy(MetadataModel model) => InDependencyOrder(model, t => t.CopyWithCompany);

    /// <summary>
    /// Las tablas por empresa (y sus compañeras) que cumplen <paramref name="include"/>, cada una después de las que
    /// referencia: el orden para copiar; al revés, el orden para borrar (<see cref="CompanyService.DeleteAsync"/>).
    /// </summary>
    public static IReadOnlyList<TableMetadata> InDependencyOrder(MetadataModel model, Func<TableMetadata, bool> include)
    {
        var units = new List<TableMetadata>();
        foreach (var table in model.Tables.Where(t => t.DataPerCompany && t.IsStored && t.Obsolete != ObsoleteState.Removed && include(t)))
        {
            units.Add(table);
            units.AddRange(table.Extensions.Where(e => e.DataPerCompany && e.Obsolete != ObsoleteState.Removed));
        }
        var set = units.ToHashSet();
        var ordered = new List<TableMetadata>();
        var visiting = new HashSet<TableMetadata>();
        void Visit(TableMetadata table)
        {
            if (ordered.Contains(table) || !visiting.Add(table)) return; // un ciclo se copia en el orden en que llega
            if (table.Extends is { } extended && set.Contains(extended)) Visit(extended);
            // Las relaciones de sus compañeras cuentan como suyas: la compañera se borra en cascada con la fila base, así que la
            // base tiene que ir después (al copiar) y antes (al borrar) de lo que la compañera referencia.
            var fields = table.Fields.Concat(table.Extensions.Where(set.Contains).SelectMany(e => e.Fields));
            // También las relaciones condicionales (03/12/2026): sin clave foránea, pero el orden mantiene las referencias.
            foreach (var related in fields.SelectMany(f => f.Relations).Select(r => r.Table).Distinct())
                if (set.Contains(related) && related != table && related.Extends != table) Visit(related);
            ordered.Add(table);
        }
        foreach (var table in units) Visit(table);
        return ordered;
    }

    private async Task<(int Rows, int Files)> CopyDataAsync(string source, string target, CancellationToken cancellationToken)
    {
        await using var scope = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
        var context = scope.Context;
        context.CurrentCompany = null;
        if (await context.Set<Company>().AsNoTracking().FirstOrDefaultAsync(c => c.Name == target, cancellationToken) is not { Status: CompanyStatus.Copying })
            throw new PlatformException(T("Company '{0}' is not waiting for a copy.", target));
        if (await context.Set<Company>().AsNoTracking().FirstOrDefaultAsync(c => c.Name == source, cancellationToken) is not { Status: CompanyStatus.Active })
            throw new PlatformException(T("Company '{0}' does not exist or is not active.", source));
        var model = context.Metadata;
        var tables = TablesToCopy(model);
        var files = model.FindTable(typeof(StoredFile));
        // Los archivos de tablas que no se copian (la bandeja de informes) se quedan: su fila no tendría a quién pertenecer.
        var skipped = model.Tables.Where(t => t.DataPerCompany && !t.CopyWithCompany).Select(t => t.QualifiedName).ToList();

#pragma warning disable EF1002 // esquemas, tablas y columnas salen de los metadatos y de la base, entre comillas; los valores van como parámetros
        await context.Database.ExecuteSqlRawAsync($"create temp table {Strip(MapTable)} (old uuid primary key, new uuid not null) on commit drop", cancellationToken);
        foreach (var table in tables.Where(t => t.Extends is null))
            await context.Database.ExecuteSqlRawAsync(
                $"insert into {MapTable} select system_id, gen_random_uuid() from {Quote(table)} where company_name = {{0}} on conflict do nothing", [source], cancellationToken);
        if (files is not null && tables.Contains(files))
            await context.Database.ExecuteSqlRawAsync(
                $"insert into {MapTable} select id, gen_random_uuid() from {Quote(files)} where company_name = {{0}} on conflict do nothing", [source], cancellationToken);

        var rows = 0;
        foreach (var table in tables)
        {
            var columns = await ColumnsAsync(context, table, cancellationToken);
            var select = columns.Select(c => c.Name == MetadataCompiler.CompanyFieldName ? "{1}"
                : c.IsUuid ? $"coalesce((select m.new from {MapTable} m where m.old = s.{Quote(c.Name)}), s.{Quote(c.Name)})"
                : $"s.{Quote(c.Name)}");
            var where = "s.company_name = {0}";
            if (table == files && skipped.Count > 0)
                where += $" and (s.table_name is null or s.table_name not in ({string.Join(", ", skipped.Select((_, i) => $"{{{i + 2}}}"))}))";
            var sql = $"insert into {Quote(table)} ({string.Join(", ", columns.Select(c => Quote(c.Name)))}) select {string.Join(", ", select)} from {Quote(table)} s where {where}";
            rows += await context.Database.ExecuteSqlRawAsync(sql, [source, target, .. skipped], cancellationToken);
        }
#pragma warning restore EF1002

        var copied = await CopyFilesAsync(context, files, source, cancellationToken);
        await CopyInstallStateAsync(context, source, target, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        // El evento de la copia, en su misma transacción y ya en la empresa nueva.
        context.CurrentCompany = target;
        await using (var execution = ExtensionExecution.Begin(context, services, session.Current.Services))
            await services.GetRequiredService<EventDispatcher>().PublishAsync(new CompanyCopied(source, target), cancellationToken);
        await scope.CompleteAsync(cancellationToken);
        return (rows, copied);
    }

    /// <summary>
    /// Copia cada archivo de la empresa con su id nuevo (el del mapa). Un objeto que falta se salta: la fila copiada queda
    /// como la original, sin contenido. Si la transacción no se confirma, la limpieza recoge los objetos copiados.
    /// </summary>
    private async Task<int> CopyFilesAsync(PlatformDbContext context, TableMetadata? files, string source, CancellationToken cancellationToken)
    {
        if (files is null || services.GetService<IBlobStore>() is not { } blobs) return 0;
        var pairs = new List<(Guid Old, Guid New)>();
        await using (var command = Command(context, $"select m.old, m.new from {MapTable} m join {Quote(files)} f on f.id = m.old and f.company_name = @source"))
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "source";
            parameter.Value = source;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                pairs.Add((reader.GetGuid(0), reader.GetGuid(1)));
        }
        var database = session.Current.DatabaseName;
        var copied = 0;
        foreach (var (old, @new) in pairs)
        {
            await using var content = await blobs.OpenReadAsync(FileStorage.KeyOf(database, old), cancellationToken);
            if (content is null) continue;
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            var type = await context.Set<StoredFile>().AsNoTracking().Where(f => f.Id == old).Select(f => f.ContentType).FirstOrDefaultAsync(cancellationToken) ?? "application/octet-stream";
            await blobs.PutAsync(FileStorage.KeyOf(database, @new), buffer, buffer.Length, type, cancellationToken);
            copied++;
        }
        return copied;
    }

    /// <summary>
    /// Las extensiones ya están instaladas en la empresa nueva (sus datos vienen copiados): se apunta como en la de origen, y
    /// sus etiquetas de upgrade por empresa se copian, para que el ciclo de vida no vuelva a instalar ni a actualizar.
    /// </summary>
    private static async Task CopyInstallStateAsync(PlatformDbContext context, string source, string target, CancellationToken cancellationToken)
    {
        if (context.Metadata.FindTable(typeof(InstalledExtension)) is null) return;
        foreach (var row in await context.Set<InstalledExtension>().ToListAsync(cancellationToken))
        {
            var companies = row.InstalledCompanies.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            if (companies.Contains(source) && companies.Add(target))
                row.InstalledCompanies = string.Join("|", companies.Order(StringComparer.Ordinal));
        }
        foreach (var tag in await context.Set<UpgradeTag>().AsNoTracking().Where(t => t.Company == source).ToListAsync(cancellationToken))
            context.Add(new UpgradeTag { SystemId = Guid.NewGuid(), ExtensionId = tag.ExtensionId, Tag = tag.Tag, Company = target, SetAt = tag.SetAt });
    }

    private sealed record Column(string Name, bool IsUuid);

    /// <summary>Las columnas de la tabla en la base (también las de campos ya quitados del código), menos las generadas siempre.</summary>
    private static async Task<List<Column>> ColumnsAsync(PlatformDbContext context, TableMetadata table, CancellationToken cancellationToken)
    {
        var columns = new List<Column>();
        await using var command = Command(context, """
            select column_name, data_type from information_schema.columns
            where table_schema = @schema and table_name = @table and is_generated = 'NEVER' and coalesce(identity_generation, '') <> 'ALWAYS'
            order by ordinal_position
            """);
        foreach (var (name, value) in new[] { ("schema", table.Schema), ("table", table.Name) })
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            columns.Add(new Column(reader.GetString(0), reader.GetString(1) == "uuid"));
        if (columns.Count == 0)
            throw new PlatformException(T("Table {0} does not exist in the database.", table.QualifiedName));
        return columns;
    }

    private static DbCommand Command(PlatformDbContext context, string sql)
    {
        var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static string Quote(TableMetadata table) => $"{Quote(table.Schema)}.{Quote(table.Name)}";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static string Strip(string table) => table["pg_temp.".Length..];
}

/// <summary>La copia de empresas en la cola <c>environments</c>: abre un ámbito en el entorno y copia.</summary>
public sealed class CompanyJobs(EnvironmentRegistry registry, IServiceScopeFactory scopes)
{
    [Queue(EnvironmentJobs.Queue), AutomaticRetry(Attempts = 0)]
    public async Task CopyAsync(string environment, string source, string target, CancellationToken cancellationToken)
    {
        var runtime = registry.Find(environment);
        if (runtime is null) return;
        await using var scope = runtime.CreateScope(scopes);
        await scope.ServiceProvider.GetRequiredService<CompanyCopier>().CopyAsync(source, target, cancellationToken);
    }
}
