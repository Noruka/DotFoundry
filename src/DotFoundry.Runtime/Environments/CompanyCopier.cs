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
/// "Copy company": creates a company with all the data of another one in the same environment.
/// <see cref="StartAsync"/> registers the new company as <see cref="CompanyStatus.Copying"/> and queues the copy on the
/// <c>environments</c> queue; <see cref="CopyAsync"/> performs it in a single transaction, with one
/// <c>insert … select</c> per per-company table (except those with <c>CopyWithCompany = false</c>), in dependency order.
/// Each copied row gets a new <c>SystemId</c> and every <c>uuid</c> column that pointed to a copied row (a relation to
/// <c>SystemId</c>, a table extension, an attachment, a <c>[Media]</c> field) points to the copy. Files are copied as new
/// storage objects. Per-company install steps do not run (the data is already copied); <see cref="CompanyCopied"/> is
/// published so an extension can adjust its own data.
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
    /// Registers <paramref name="target"/> as a copy of <paramref name="source"/> and queues the copy (without a job queue,
    /// copies right away). Requires the permission to create companies.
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
    /// Copies the data and leaves the company <see cref="CompanyStatus.Active"/>; if anything fails nothing is copied and the
    /// company is left <see cref="CompanyStatus.Failed"/> with the error. Runs in the session's environment (set by the job).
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
        session.Current.NotifyCompaniesChanged();
    }

    /// <summary>The tables "Copy company" copies, in order: each after the ones it references (companions after their table).</summary>
    public static IReadOnlyList<TableMetadata> TablesToCopy(MetadataModel model) => InDependencyOrder(model, t => t.CopyWithCompany);

    /// <summary>
    /// The per-company tables (and their companions) that satisfy <paramref name="include"/>, each after the ones it
    /// references: the copy order; reversed, the delete order (<see cref="CompanyService.DeleteAsync"/>).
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
            if (ordered.Contains(table) || !visiting.Add(table)) return; // a cycle is copied in arrival order
            if (table.Extends is { } extended && set.Contains(extended)) Visit(extended);
            // Companion relations count as the base table's: the companion is cascade-deleted with the base row, so the base must
            // come after (when copying) and before (when deleting) whatever the companion references.
            var fields = table.Fields.Concat(table.Extensions.Where(set.Contains).SelectMany(e => e.Fields));
            // Conditional relations too: no foreign key, but the order keeps references valid.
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
        // Files of tables that are not copied (the report inbox) stay: their row would have no owner.
        var skipped = model.Tables.Where(t => t.DataPerCompany && !t.CopyWithCompany).Select(t => t.QualifiedName).ToList();

#pragma warning disable EF1002 // schemas, tables and columns come from metadata and the database, quoted; values are parameters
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

        // The copy event, in the same transaction and already in the new company.
        context.CurrentCompany = target;
        await using (var execution = ExtensionExecution.Begin(context, services, session.Current.Services))
            await services.GetRequiredService<EventDispatcher>().PublishAsync(new CompanyCopied(source, target), cancellationToken);
        await scope.CompleteAsync(cancellationToken);
        return (rows, copied);
    }

    /// <summary>
    /// Copies each company file under its new id (from the map). A missing object is skipped: the copied row stays like the
    /// original, without content. If the transaction does not commit, the cleanup collects the copied objects.
    /// </summary>
    private async Task<int> CopyFilesAsync(PlatformDbContext context, TableMetadata? files, string source, CancellationToken cancellationToken)
    {
        if (files is null || services.GetService<EnvironmentFileStores>() is not { } stores) return 0;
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
        var copied = 0;
        var (code, target) = await stores.ActiveAsync(cancellationToken);
        foreach (var (old, @new) in pairs)
        {
            var original = await context.Set<StoredFile>().IgnoreQueryFilters().AsNoTracking().Where(f => f.Id == old).Select(f => new { f.Storage, f.ContentType }).FirstOrDefaultAsync(cancellationToken);
            if (original is null) continue;
            await using var content = await stores.ForFile(original.Storage).OpenReadAsync(stores.KeyOf(old), cancellationToken);
            if (content is null) continue;
            // Through a temporary file, not memory: a file can be as large as the maximum file size, and S3 needs the length.
            var temporary = Path.GetTempFileName();
            try
            {
                await using var buffer = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
                await content.CopyToAsync(buffer, cancellationToken);
                buffer.Position = 0;
                await target.PutAsync(stores.KeyOf(@new), buffer, buffer.Length, original.ContentType, cancellationToken);
                // The copy goes to the environment's current store, which may not be the one the original is in.
                var record = $"update {Quote(files)} set storage = {{0}} where id = {{1}}";
                await context.Database.ExecuteSqlRawAsync(record, [code, @new], cancellationToken);
            }
            finally
            {
                File.Delete(temporary);
            }
            copied++;
        }
        return copied;
    }

    /// <summary>
    /// Extensions are already installed in the new company (their data is copied): it is recorded as in the source company,
    /// and its per-company upgrade tags are copied so the lifecycle neither installs nor upgrades again.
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

    /// <summary>The table's columns in the database (including those of fields already removed from code), except always-generated ones.</summary>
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

/// <summary>Company copy on the <c>environments</c> queue: opens a scope in the environment and copies.</summary>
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
