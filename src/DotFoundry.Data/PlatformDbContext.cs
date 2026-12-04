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
/// Único <c>DbContext</c> de la plataforma. No tiene <c>DbSet</c> escritos a mano: el modelo se construye desde el
/// <see cref="MetadataModel"/> del entorno (tablas de la plataforma más las de sus extensiones instaladas). EF Core cachea un
/// modelo por huella de extensiones gracias a <see cref="FingerprintModelCacheKeyFactory"/>. Las tablas por empresa
/// (<see cref="TableMetadata.DataPerCompany"/>) llevan un filtro global por <see cref="CurrentCompany"/>: con una empresa en
/// la sesión solo se ven sus filas; sin empresa (un job de plataforma, el centro de administración) se ven todas.
/// </summary>
public class PlatformDbContext(DbContextOptions<PlatformDbContext> options, IMetadataModelProvider models, ICompanyContext? company = null) : DbContext(options)
{
    /// <summary>Metadatos con los que se construyó este contexto; no cambia aunque se instale una extensión después.</summary>
    public MetadataModel Metadata { get; } = models.Current;

    /// <summary>Empresa por la que se filtran las tablas por empresa y a la que se asignan sus filas nuevas; null no filtra.</summary>
    public string? CurrentCompany { get; set; } = company?.CompanyName;

    /// <summary>Las series numéricas que numeran las claves con <c>[NumberSeries]</c>; la fija la factoría del entorno.</summary>
    public IKeyNumbering? Numbering { get; set; }

    /// <summary>Los adjuntos de las filas: se borran con ellas en el mismo guardado; la fija la factoría del entorno.</summary>
    public IRecordAttachments? Attachments { get; set; }

    /// <summary>
    /// La cola del registro de cambios (20/11/2026); la fija la factoría del entorno. Sin ella (pruebas de datos, la
    /// validación de un paquete) no se registra nada.
    /// </summary>
    public IChangeLogSink? ChangeLog { get; set; }

    /// <summary>Lo que el registro de cambios lleva de este contexto entre el guardado y el commit (<see cref="ChangeLogCapture"/>).</summary>
    internal ChangeLogBuffer ChangeLogBuffer { get; } = new();

    /// <summary>
    /// Los valores guardados de las filas que cambia o borra el guardado en curso, tomados antes de los ganchos: el
    /// valor anterior de <see cref="DataContext.OriginalAsync{TEntity}"/>, también en los eventos «después». Lo lleva <see cref="EntityHooksInterceptor"/>.
    /// </summary>
    internal System.Runtime.CompilerServices.ConditionalWeakTable<TableEntity, Microsoft.EntityFrameworkCore.ChangeTracking.PropertyValues> Originals { get; } = [];

    /// <summary>Lo que <see cref="CodeFrame"/> ya dio por bueno de cada fila rastreada (insertar, modificar, borrar).</summary>
    internal Dictionary<TableEntity, Security.TablePermission> Approved { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Quien confirma la transacción en curso a mitad de un proceso (<see cref="IDataContext.CommitAsync"/>, 03/12/2026): el
    /// ámbito de la unidad de trabajo que abrió el contexto. Null, no se puede confirmar desde el código.
    /// </summary>
    public ITransactionOwner? TransactionOwner { get; set; }

    /// <summary>Por qué no se puede confirmar a mitad (la transacción compartida de una inserción profunda), o null.</summary>
    public string? CommitDenied { get; set; }

    /// <summary>Si el código confirmó a mitad (<see cref="IDataContext.CommitAsync"/>): un error después ya no lo deshace todo.</summary>
    public bool Committed { get; internal set; }

    /// <summary>
    /// Si la transacción en curso ya escribió en la base de datos (03/12/2026): un <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>…
    /// llegó al servidor. Lo marca <see cref="WriteTrackingInterceptor"/> y vuelve a false al empezar, confirmar o revertir la
    /// transacción. Con escrituras pendientes no se pregunta al usuario (<c>Dialog.ConfirmAsync</c>, <c>DF0205</c>): la
    /// transacción quedaría abierta y con bloqueos mientras decide.
    /// </summary>
    public bool WroteInTransaction { get; internal set; }

    /// <summary>Mayor que cero mientras se valida un campo: ahí no se confirma.</summary>
    public int ValidatingDepth { get; set; }

    /// <summary>La validación de campos que usa <see cref="IDataContext.ValidateAsync"/>; la fija la factoría del entorno.</summary>
    public IFieldValidation? FieldValidation { get; set; }

    /// <summary>Quien calcula los computed de memoria en <see cref="IDataContext.CalcFieldsAsync{TEntity}(TEntity, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>; sin él, esos se quedan sin calcular.</summary>
    public IComputedFieldsEvaluator? ComputedFields { get; set; }

    /// <summary>Las tablas que bloquea toda lectura hasta el próximo commit (<see cref="IDataContext.LockTable{TEntity}"/>).</summary>
    internal HashSet<Type> LockedTables { get; } = [];

    private DataContext? _data;

    /// <summary>El acceso a datos que recibe el código de las extensiones sobre este contexto (uno por contexto).</summary>
    public DataContext Data => _data ??= new DataContext(this);

    /// <summary>
    /// Mayor que cero mientras corren los ganchos y suscriptores de un guardado: sus consultas no vuelven a guardar lo
    /// pendiente (sería guardar dentro del guardado). Lo lleva <see cref="EntityHooksInterceptor"/>.
    /// </summary>
    public int SavingDepth { get; internal set; }

    /// <summary>
    /// Cuántos guardados encadenados lleva este contexto por lo que cambiaron los suscriptores «después» (03/12/2026); lo
    /// lleva <see cref="EntityHooksInterceptor"/>, que corta en <see cref="EntityHooksInterceptor.MaxCascade"/>.
    /// </summary>
    internal int CascadeDepth { get; set; }

    private List<Action>? _afterCommit;

    private static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<string, string> SecretConverter =
        new(value => SecretValues.Protect(value), value => SecretValues.Unprotect(value));

    /// <summary>
    /// Ejecuta <paramref name="action"/> cuando se confirme la transacción en curso, o ya si no hay ninguna (03/12/2026,
    /// informe de solidez, hallazgo 9): un job encolado desde una acción que luego se revierte no llega a la cola. Al
    /// revertirse, se olvida. Sin el interceptor de transacciones registrado (un contexto hecho a mano) corre en el momento.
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

    /// <summary>El interceptor de ganchos del contexto (el que renombra filas), o null si se creó sin él.</summary>
    public EntityHooksInterceptor? Hooks => this.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<EntityHooksInterceptor>().FirstOrDefault();

    private bool TracksTransactions() =>
        this.GetService<IDbContextOptions>().FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.Interceptors?.Contains(ChangeLogTransactionInterceptor.Instance) == true;

    /// <summary>Lo pendiente de <see cref="OnCommitted"/>: lo saca para ejecutarlo (confirmada) o tirarlo (revertida).</summary>
    internal List<Action>? TakeAfterCommit()
    {
        var actions = _afterCommit;
        _afterCommit = null;
        return actions;
    }

    /// <summary>Consulta sin tipo estático, para la UI genérica que solo conoce el <see cref="TableMetadata"/>.</summary>
    public IQueryable<TableEntity> Query(TableMetadata table) => table.IsQuery
        ? (IQueryable<TableEntity>)QueryExpressions.Build(this, table, null)
        : (IQueryable<TableEntity>)QueryMethod.MakeGenericMethod(table.ClrType).Invoke(this, null)!;

    /// <summary>
    /// Como <see cref="Query(TableMetadata)"/>, con los campos de filtro de una consulta (<see cref="FlowScope"/>): en una consulta
    /// filtran antes de agrupar; en una tabla no cambian nada (sus FlowFilter van a los calculados).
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
        // Un ExtensibleEnum es una clase: sin esto EF Core lo tomaría por una entidad relacionada. Cada campo lleva después el
        // conversor con los valores del entorno (OnModelCreating).
        foreach (var values in Metadata.Enums.Where(e => e.IsExtensible))
            configurationBuilder.Properties(values.ClrType).HaveConversion(ExtensibleEnumConversion.ConventionConverter(values.ClrType));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Las clases base de las entidades no son entidades: cada tabla compañera se mapea como raíz con su propia clave.
        modelBuilder.Ignore<TableEntity>();
        modelBuilder.Ignore<TableExtension>();
        // El id de las filas de una consulta (03/12/2026): md5 de los valores de sus columnas agrupadas, como uuid.
        modelBuilder.HasDbFunction(QueryExpressions.RowIdMethod).HasTranslation(args => new SqlUnaryExpression(System.Linq.Expressions.ExpressionType.Convert,
            new SqlFunctionExpression("md5", args, nullable: true, argumentsPropagateNullability: [true], typeof(string), RowIdText), typeof(Guid), RowIdUuid));
        // Una tabla virtual no está en la base de datos: sus filas las da su TableSource (15/10/2026).
        foreach (var table in Metadata.Tables.Where(t => !t.IsStored))
            modelBuilder.Ignore(table.ClrType);
        foreach (var table in Metadata.Tables.Where(t => t.IsStored))
        {
            var entity = modelBuilder.Entity(table.ClrType);
            entity.ToTable(table.Name, table.Schema);
            entity.HasKey(table.PrimaryKey.Select(f => f.Property.Name).ToArray());

            // Solo las propiedades con [Field] (y las de sistema) entran en el modelo; un campo calculado no es columna y
            // CompanyName solo entra en las tablas por empresa.
            foreach (var property in table.ClrType.GetProperties())
            {
                if (table.StoredFields.All(f => f.Property.Name != property.Name))
                    entity.Ignore(property.Name);
            }

            // Las columnas en el orden en que están declaradas, con las de sistema al final (la empresa, la primera de ellas).
            var order = 0;
            foreach (var field in table.StoredFields.OrderBy(f => f.IsSystem))
            {
                var property = entity.Property(field.Property.Name).HasColumnName(field.Name).HasColumnOrder(order++);
                // Un secreto cifrado ocupa más que el texto: la columna es text y la longitud la comprueban las reglas de campo.
                if (field.MaxLength is { } maxLength && !field.IsSecret) property.HasMaxLength(maxLength);
                if (field.IsSecret) { property.HasConversion(SecretConverter).HasColumnType("text"); property.Metadata.SetMaxLength(null); }
                if (field.Enum is { IsExtensible: true } values) property.HasConversion(ExtensibleEnumConversion.For(values));
                property.IsRequired(field.IsRequired);
                // Solo el campo autoincremental lo genera la base de datos (identidad de PostgreSQL); el resto de la clave nunca,
                // aunque la convención de Npgsql haría identidad de cualquier clave entera de una sola columna.
                if (field.AutoIncrement) property.UseIdentityByDefaultColumn();
                else if (field.IsSystem || field.IsKey) property.ValueGeneratedNever();
            }

            if (!table.IsExtension)
            {
                entity.HasIndex(nameof(TableEntity.SystemId)).IsUnique();
                // Concurrencia optimista con el xmin de PostgreSQL, sin columna propia. La tabla compañera de una extensión de
                // tabla no lleva su propia versión: la fila extendida comprueba la suya al guardar y arrastra a las compañeras.
                entity.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            }

            // Las claves secundarias ([Index], [Unique]), con la empresa delante en las tablas por empresa. Un único deja fuera
            // las filas con un texto vacío o nulo en alguno de sus campos (índice parcial): los textos empiezan vacíos.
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

        // Una extensión de tabla es una tabla compañera: misma SystemId que la fila extendida, clave foránea con borrado en
        // cascada (borrar el cliente borra sus campos añadidos), sin navegaciones; el runtime carga y guarda las dos juntas.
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

        // Las relaciones, cuando ya existen todas las entidades: una clave foránea sin propiedades de navegación (el código
        // de negocio consulta con LINQ y un join si lo necesita), también entre esquemas de extensiones distintas.
        foreach (var table in Metadata.Tables.Where(t => t.IsStored))
        {
            // Hacia una tabla virtual no hay clave foránea: el valor solo se elige de su lista (lookup).
            foreach (var field in table.Relations.Where(f => !f.Relation!.Table.IsVirtual))
            {
                var relation = field.Relation!;
                // Entre dos tablas por empresa la clave foránea lleva la empresa delante (la clave primaria del destino
                // también), así la misma clave puede repetirse en empresas distintas; hacia SystemId basta el propio campo.
                var withCompany = table.DataPerCompany && relation.Table.DataPerCompany && relation.Field.Property.Name != nameof(TableEntity.SystemId);
                string[] dependent = withCompany ? [nameof(TableEntity.CompanyName), field.Property.Name] : [field.Property.Name];
                string[] principal = withCompany ? [nameof(TableEntity.CompanyName), relation.Field.Property.Name] : [relation.Field.Property.Name];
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

    /// <summary>Nombre de la clave foránea que une una tabla compañera con la tabla que extiende.</summary>
    public static string ExtensionConstraintName(TableMetadata extension) => $"fk_{extension.Schema}_{extension.Name}_extends";

    /// <summary>
    /// <c>e => CurrentCompany == null || e.CompanyName == CurrentCompany</c>. EF Core sustituye la constante del contexto por el
    /// contexto que ejecuta la consulta, así que el modelo cacheado sirve para cualquier empresa.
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

/// <summary>Un modelo de EF Core cacheado por combinación de extensiones instaladas.</summary>
public sealed class FingerprintModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        (context.GetType(), (context as PlatformDbContext)?.Metadata.Fingerprint, designTime);
}
