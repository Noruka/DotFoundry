using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// The platform's single <c>DbContext</c>. It has no hand-written <c>DbSet</c>: the model is built from the
/// environment's <see cref="MetadataModel"/> (platform tables plus those of its installed extensions). EF Core caches one
/// model per extension fingerprint through <see cref="FingerprintModelCacheKeyFactory"/>. Per-company tables
/// (<see cref="TableMetadata.DataPerCompany"/>) have a global filter on <see cref="CurrentCompany"/>: with a company in
/// the session only its rows are visible; without one (a platform job, the admin center) all rows are visible.
/// </summary>
public class PlatformDbContext(DbContextOptions<PlatformDbContext> options, IMetadataModelProvider models, ICompanyContext? company = null) : DbContext(options)
{
    /// <summary>Metadata this context was built with; it does not change even if an extension is installed later.</summary>
    public MetadataModel Metadata { get; } = models.Current;

    /// <summary>Company that per-company tables are filtered by and that their new rows are assigned to; null does not filter.</summary>
    public string? CurrentCompany { get; set; } = company?.CompanyName;

    /// <summary>The number series that number keys marked with <c>[NumberSeries]</c>; set by the environment factory.</summary>
    public IKeyNumbering? Numbering { get; set; }

    /// <summary>Row attachments, deleted with their rows in the same save; set by the environment factory.</summary>
    public IRecordAttachments? Attachments { get; set; }

    /// <summary>
    /// The change log queue; set by the environment factory. Without it (data tests, package
    /// validation) nothing is logged.
    /// </summary>
    public IChangeLogSink? ChangeLog { get; set; }

    /// <summary>What the change log tracks for this context between the save and the commit (<see cref="ChangeLogCapture"/>).</summary>
    internal ChangeLogBuffer ChangeLogBuffer { get; } = new();

    /// <summary>
    /// The saved values of the rows the current save modifies or deletes, taken before the hooks: the
    /// previous value of <see cref="DataContext.OriginalAsync{TEntity}"/>, also in the "after" events. Maintained by <see cref="EntityHooksInterceptor"/>.
    /// </summary>
    internal System.Runtime.CompilerServices.ConditionalWeakTable<TableEntity, Microsoft.EntityFrameworkCore.ChangeTracking.PropertyValues> Originals { get; } = [];

    /// <summary>What <see cref="CodeFrame"/> has already accepted for each tracked row (insert, modify, delete).</summary>
    internal Dictionary<TableEntity, Security.TablePermission> Approved { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Who commits the current transaction midway through a process (<see cref="IDataContext.CommitAsync"/>): the
    /// scope of the unit of work that opened the context. Null means code cannot commit.
    /// </summary>
    public ITransactionOwner? TransactionOwner { get; set; }

    /// <summary>Why committing midway is not allowed (the shared transaction of a deep insert), or null.</summary>
    public string? CommitDenied { get; set; }

    /// <summary>Whether code committed midway (<see cref="IDataContext.CommitAsync"/>): a later error no longer undoes everything.</summary>
    public bool Committed { get; internal set; }

    /// <summary>
    /// Whether the current transaction has already written to the database: an <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>…
    /// reached the server. Set by <see cref="WriteTrackingInterceptor"/> and reset to false when the transaction starts,
    /// commits or rolls back. With pending writes the user is not prompted (<c>Dialog.ConfirmAsync</c>, <c>DF0205</c>): the
    /// transaction would stay open, holding locks, while they decide.
    /// </summary>
    public bool WroteInTransaction { get; internal set; }

    /// <summary>
    /// Cancelled when an administrator closes the session this context works for; <see cref="ClosedSessionInterceptor"/>
    /// then stops its commands and commits. Set by the scope's factory; by default nothing closes the context.
    /// </summary>
    public CancellationToken SessionClosed { get; set; }

    private CancellationTokenRegistration _commandWatch;

    /// <summary>Cancels <paramref name="command"/> on the server if the session closes while it runs; replaces the previous one.</summary>
    internal void WatchCommand(System.Data.Common.DbCommand command)
    {
        _commandWatch.Unregister();
        _commandWatch = SessionClosed.UnsafeRegister(static state =>
        {
            try { ((System.Data.Common.DbCommand)state!).Cancel(); }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or System.Data.Common.DbException) { /* it had already finished */ }
        }, command);
    }

    public override void Dispose()
    {
        _commandWatch.Unregister();
        base.Dispose();
    }

    public override ValueTask DisposeAsync()
    {
        _commandWatch.Unregister();
        return base.DisposeAsync();
    }

    /// <summary>Greater than zero while a field is being validated; no commits are allowed then.</summary>
    public int ValidatingDepth { get; set; }

    /// <summary>The field validation used by <see cref="IDataContext.ValidateAsync"/>; set by the environment factory.</summary>
    public IFieldValidation? FieldValidation { get; set; }

    /// <summary>Calculates in-memory computed fields in <see cref="IDataContext.CalcFieldsAsync{TEntity}(TEntity, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>; without it, they stay uncalculated.</summary>
    public IComputedFieldsEvaluator? ComputedFields { get; set; }

    /// <summary>
    /// The encryption of <c>[Secret]</c> fields; set by the environment factory. The model keeps it in its value converters, so it
    /// is part of the model cache key (<see cref="FingerprintModelCacheKeyFactory"/>).
    /// </summary>
    public SecretValues? Secrets { get; init; }

    /// <summary>The tables every read locks until the next commit (<see cref="IDataContext.LockTable{TEntity}"/>).</summary>
    internal HashSet<Type> LockedTables { get; } = [];

    /// <summary>How many protected blocks (<see cref="IDataContext.TryRunAsync"/>) are running; no commits are allowed then.</summary>
    public int ProtectedDepth { get; internal set; }

    /// <summary>
    /// Turns an unexpected exception from protected work into the error <see cref="IDataContext.TryRunAsync"/> returns
    /// (logging it with an id), and says which failures are transient and must propagate; set by the environment factory.
    /// Without it, only business errors are returned and the rest get a generic text.
    /// </summary>
    public IProtectedErrors? ProtectedErrors { get; set; }

    private DataContext? _data;

    /// <summary>The data access extension code receives on this context (one per context).</summary>
    public DataContext Data => _data ??= new DataContext(this);

    /// <summary>
    /// Greater than zero while a save's hooks and subscribers run: their queries do not save pending changes again
    /// (that would be saving inside the save). Maintained by <see cref="EntityHooksInterceptor"/>.
    /// </summary>
    public int SavingDepth { get; internal set; }

    /// <summary>
    /// Number of chained saves this context has done because of what the "after" subscribers changed;
    /// maintained by <see cref="EntityHooksInterceptor"/>, which stops at <see cref="EntityHooksInterceptor.MaxCascade"/>.
    /// </summary>
    internal int CascadeDepth { get; set; }

    private List<Action>? _afterCommit;

    /// <summary>
    /// Runs <paramref name="action"/> when the current transaction commits, or immediately if there is none, so a
    /// job enqueued from an action that is later rolled back never reaches the queue. On
    /// rollback it is discarded. Without the transaction interceptor registered (a hand-made context) it runs immediately.
    /// </summary>
    public void OnCommitted(Action action)
    {
        if (Database.CurrentTransaction is null || !TracksTransactions())
        {
            action();
            return;
        }
        (_afterCommit ??= []).Add(action);
    }

    /// <summary>The context's hooks interceptor (the one that renames rows), or null if it was created without one.</summary>
    public EntityHooksInterceptor? Hooks => this.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<EntityHooksInterceptor>().FirstOrDefault();

    private bool TracksTransactions() =>
        this.GetService<IDbContextOptions>().FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.Interceptors?.Contains(ChangeLogTransactionInterceptor.Instance) == true;

    /// <summary>How many <see cref="OnCommitted"/> callbacks are waiting.</summary>
    internal int AfterCommitCount => _afterCommit?.Count ?? 0;

    /// <summary>Drops the <see cref="OnCommitted"/> callbacks added after the first <paramref name="count"/> (undone protected work).</summary>
    internal void TruncateAfterCommit(int count)
    {
        if (_afterCommit is { } actions && actions.Count > count) actions.RemoveRange(count, actions.Count - count);
    }

    /// <summary>Takes the pending <see cref="OnCommitted"/> callbacks to run them (committed) or drop them (rolled back).</summary>
    internal List<Action>? TakeAfterCommit()
    {
        var actions = _afterCommit;
        _afterCommit = null;
        return actions;
    }

    /// <summary>Untyped query, for the generic UI that only knows the <see cref="TableMetadata"/>.</summary>
    public IQueryable<TableEntity> Query(TableMetadata table) => table.IsQuery
        ? (IQueryable<TableEntity>)QueryExpressions.Build(this, table, null)
        : (IQueryable<TableEntity>)QueryMethod.MakeGenericMethod(table.ClrType).Invoke(this, null)!;

    /// <summary>
    /// Like <see cref="Query(TableMetadata)"/>, with a query's filter fields (<see cref="FlowScope"/>): on a query
    /// they filter before grouping; on a table they change nothing (its FlowFilters go to the calculated fields).
    /// </summary>
    public IQueryable<TableEntity> Query(TableMetadata table, FlowScope scope) => table.IsQuery
        ? (IQueryable<TableEntity>)QueryExpressions.Build(this, table, scope)
        : Query(table);

    private static readonly System.Reflection.MethodInfo QueryMethod = typeof(PlatformDbContext).GetMethod(nameof(QueryOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private IQueryable<TableEntity> QueryOf<TEntity>() where TEntity : TableEntity => Set<TEntity>();

    private static readonly Microsoft.EntityFrameworkCore.Storage.StringTypeMapping RowIdText = new("text", System.Data.DbType.String);
    private static readonly Microsoft.EntityFrameworkCore.Storage.GuidTypeMapping RowIdUuid = new("uuid", System.Data.DbType.Guid);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // An ExtensibleEnum is a class: without this EF Core would take it for a related entity. Each field then gets the
        // converter with the environment's values (OnModelCreating).
        foreach (var values in Metadata.Enums.Where(e => e.IsExtensible))
            configurationBuilder.Properties(values.ClrType).HaveConversion(ExtensibleEnumConversion.ConventionConverter(values.ClrType));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var secrets = Secrets ?? SecretValues.Unavailable;
        var secretConverter = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<string, string>(
            value => secrets.Protect(value), value => secrets.Unprotect(value));
        // Entity base classes are not entities: each companion table is mapped as a root with its own key.
        modelBuilder.Ignore<TableEntity>();
        modelBuilder.Ignore<TableExtension>();
        // The id of a query row: md5 of its grouped column values, as a uuid.
        modelBuilder.HasDbFunction(QueryExpressions.RowIdMethod).HasTranslation(args => new SqlUnaryExpression(System.Linq.Expressions.ExpressionType.Convert,
            new SqlFunctionExpression("md5", args, nullable: true, argumentsPropagateNullability: [true], typeof(string), RowIdText), typeof(Guid), RowIdUuid));
        // A virtual table is not in the database: its TableSource supplies its rows.
        foreach (var table in Metadata.Tables.Where(t => !t.IsStored))
            modelBuilder.Ignore(table.ClrType);
        foreach (var table in Metadata.Tables.Where(t => t.IsStored))
        {
            var entity = modelBuilder.Entity(table.ClrType);
            entity.ToTable(table.Name, table.Schema);
            entity.HasKey(table.PrimaryKey.Select(f => f.Property.Name).ToArray());

            // Only properties with [Field] (and system ones) enter the model; a calculated field is not a column and
            // CompanyName only enters per-company tables.
            foreach (var property in table.ClrType.GetProperties())
            {
                if (table.StoredFields.All(f => f.Property.Name != property.Name))
                    entity.Ignore(property.Name);
            }

            // Columns in declaration order, with the system ones last (company first among them).
            var order = 0;
            foreach (var field in table.StoredFields.OrderBy(f => f.IsSystem))
            {
                var property = entity.Property(field.Property.Name).HasColumnName(field.Name).HasColumnOrder(order++);
                // An encrypted secret is longer than the text: the column is text and the field rules check the length.
                if (field.MaxLength is { } maxLength && !field.IsSecret) property.HasMaxLength(maxLength);
                if (field.IsSecret) { property.HasConversion(secretConverter).HasColumnType("text"); property.Metadata.SetMaxLength(null); }
                if (field.Enum is { IsExtensible: true } values) property.HasConversion(ExtensibleEnumConversion.For(values));
                property.IsRequired(field.IsRequired);
                // Only the autoincrement field is generated by the database (PostgreSQL identity); the rest of the key never is,
                // even though the Npgsql convention would make any single-column integer key an identity.
                if (field.AutoIncrement) property.UseIdentityByDefaultColumn();
                else if (field.IsSystem || field.IsKey) property.ValueGeneratedNever();
            }

            if (!table.IsExtension)
            {
                entity.HasIndex(nameof(TableEntity.SystemId)).IsUnique();
                // Optimistic concurrency with PostgreSQL's xmin, without a dedicated column. A table extension's companion table
                // has no version of its own: the extended row checks its version on save and carries the companions along.
                entity.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            }

            // Secondary keys ([Index], [Unique]), prefixed with the company in per-company tables. A unique key excludes
            // rows with an empty or null text in any of its fields (partial index): texts start empty.
            foreach (var index in table.Indexes)
            {
                string[] properties = [.. table.DataPerCompany ? [nameof(TableEntity.CompanyName)] : Array.Empty<string>(), .. index.Fields.Select(f => f.Property.Name)];
                var builder = entity.HasIndex(properties).HasDatabaseName(index.Name).IsUnique(index.Unique);
                var texts = index.Fields.Where(f => f.ClrType == typeof(string)).Select(f => $"\"{f.Name}\" <> ''").ToList();
                if (index.Unique && texts.Count > 0) builder.HasFilter(string.Join(" AND ", texts));
            }

            if (table.DataPerCompany)
                entity.HasQueryFilter(CompanyFilter(table.ClrType));
        }

        // A table extension is a companion table: same SystemId as the extended row, foreign key with cascade
        // delete (deleting the customer deletes its added fields), no navigations; the runtime loads and saves both together.
        foreach (var table in Metadata.Tables.Where(t => t.IsExtension))
        {
            modelBuilder.Entity(table.ClrType)
                .HasOne(table.Extends!.ClrType)
                .WithMany()
                .HasForeignKey(nameof(TableEntity.SystemId))
                .HasPrincipalKey(nameof(TableEntity.SystemId))
                .HasConstraintName(ExtensionConstraintName(table))
                .OnDelete(DeleteBehavior.Cascade);
        }

        // Relations, once all entities exist: a foreign key without navigation properties (business code
        // queries with LINQ and a join when needed), also across schemas of different extensions.
        foreach (var table in Metadata.Tables.Where(t => t.IsStored))
        {
            // No foreign key to a virtual table: the value is only picked from its list (lookup).
            foreach (var field in table.Relations.Where(f => f.Relation!.HasForeignKey))
            {
                var relation = field.Relation!;
                // Between two per-company tables the foreign key is prefixed with the company (so is the target's primary
                // key), so the same key can repeat across companies; towards SystemId the field alone is enough. The rest
                // of a composite target key comes from row fields (KeyFields), in the order of the key.
                var withCompany = table.DataPerCompany && relation.Table.DataPerCompany && relation.Field.Property.Name != nameof(TableEntity.SystemId);
                var pairs = relation.Table.BusinessKey
                    .Select(k => k == relation.Field ? (Row: field, Target: k) : relation.KeyFields.FirstOrDefault(p => p.Target == k))
                    .Where(p => p.Row is not null).ToList();
                if (pairs.Count == 0) pairs = [(field, relation.Field)];
                string[] dependent = [.. (withCompany ? [nameof(TableEntity.CompanyName)] : Array.Empty<string>()), .. pairs.Select(p => p.Row.Property.Name)];
                string[] principal = [.. (withCompany ? [nameof(TableEntity.CompanyName)] : Array.Empty<string>()), .. pairs.Select(p => p.Target.Property.Name)];
                modelBuilder.Entity(table.ClrType)
                    .HasOne(relation.Table.ClrType)
                    .WithMany()
                    .HasForeignKey(dependent)
                    .HasPrincipalKey(principal)
                    .HasConstraintName(relation.ConstraintName)
                    .OnDelete(relation.OnDelete switch
                    {
                        RelationDelete.Cascade => DeleteBehavior.Cascade,
                        RelationDelete.SetNull => DeleteBehavior.SetNull,
                        _ => DeleteBehavior.Restrict,
                    });
            }
        }
    }

    /// <summary>Name of the foreign key linking a companion table to the table it extends.</summary>
    public static string ExtensionConstraintName(TableMetadata extension) => $"fk_{extension.Schema}_{extension.Name}_extends";

    /// <summary>
    /// <c>e => CurrentCompany == null || e.CompanyName == CurrentCompany</c>. EF Core replaces the context constant with the
    /// context running the query, so the cached model works for any company.
    /// </summary>
    private LambdaExpression CompanyFilter(Type entityType)
    {
        var entity = Expression.Parameter(entityType, "e");
        var current = Expression.Property(Expression.Constant(this), nameof(CurrentCompany));
        var body = Expression.OrElse(
            Expression.Equal(current, Expression.Constant(null, typeof(string))),
            Expression.Equal(Expression.Property(entity, nameof(TableEntity.CompanyName)), current));
        return Expression.Lambda(body, entity);
    }
}

/// <summary>An EF Core model cached per combination of installed extensions and secret encryption (one per host).</summary>
public sealed class FingerprintModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        (context.GetType(), (context as PlatformDbContext)?.Metadata.Fingerprint, (context as PlatformDbContext)?.Secrets, designTime);
}
