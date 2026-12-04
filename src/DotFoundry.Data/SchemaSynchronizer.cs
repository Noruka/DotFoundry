using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace DotFoundry.Data;

/// <summary>
/// Compara el modelo de EF Core con el esquema real de PostgreSQL y aplica los añadidos y ampliaciones (esquemas, tablas,
/// columnas, columnas más anchas, claves foráneas de las relaciones). No hay archivos de migración: el id de cada tabla y campo es su nombre físico, así que
/// renombrar una clase o una propiedad no cambia nada en la base de datos. Los cambios destructivos (borrar una columna,
/// cambiar un tipo, acortar una longitud, hacer obligatoria una columna) se rechazan salvo con <c>force</c>: el camino
/// correcto es <see cref="DotFoundry.Tables.ObsoletedAttribute"/> y un paso de actualización.
/// </summary>
public sealed class SchemaSynchronizer(PlatformDbContext context, ILogger<SchemaSynchronizer> logger)
{
    /// <summary>Aplica el plan (<see cref="PlanAsync"/>); con cambios destructivos y sin <paramref name="force"/>, no aplica nada y lanza.</summary>
    public async Task<SchemaSyncReport> SynchronizeAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(force, cancellationToken);
        if (plan.Destructive.Count > 0)
            throw new DestructiveSchemaChangeException(plan.Destructive);

        if (plan.Commands.Count > 0)
        {
            foreach (var statement in plan.Statements) logger.LogInformation("Schema: {Sql}", statement.TrimEnd());
            await context.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(plan.Commands, context.GetService<IRelationalConnection>(), cancellationToken);
        }

        return new SchemaSyncReport(plan.Statements);
    }

    /// <summary>
    /// Compara el modelo del contexto con la base de datos y devuelve lo que haría <see cref="SynchronizeAsync"/> sin ejecutar
    /// nada (punto 5.2 del repaso: la validación de un paquete lo enseña en su informe
    /// antes de instalar). Los cambios destructivos van aparte, en <see cref="SchemaPlan.Destructive"/>.
    /// </summary>
    public async Task<SchemaPlan> PlanAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        // El modelo de diseño conserva el orden de las columnas (HasColumnOrder); el optimizado de ejecución no.
        var model = context.GetService<IDesignTimeModel>().Model;
        var relational = model.GetRelationalModel();
        var removedTables = context.Metadata.RemovedTables;
        var schemas = relational.Tables.Select(t => t.Schema ?? "public").Concat(removedTables.Select(t => t.Schema)).Distinct().ToArray();
        var current = await ReadCurrentAsync(schemas, cancellationToken);
        // Columnas declaradas [Obsoleted(Removed)]: el único borrado de columna que se aplica sin force.
        var removedColumns = context.Metadata.Tables.ToDictionary(t => (t.Schema, t.Name), t => t.RemovedFields);

        var operations = new List<MigrationOperation>();
        // Las claves foráneas van al final, cuando ya existen todas las tablas y columnas de este mismo lote.
        var foreignKeys = new List<MigrationOperation>();
        // Lo que toca tablas que ya tienen datos sin bloquear sus escrituras (hallazgo 17 del informe de solidez, 03/12/2026):
        // índices con CONCURRENTLY y la validación de las claves foráneas añadidas NOT VALID, fuera de la transacción y al final.
        var online = new List<MigrationOperation>();
        var destructive = new List<SchemaChange>();

        foreach (var schema in schemas.Where(s => !current.Schemas.Contains(s)))
            operations.Add(new EnsureSchemaOperation { Name = schema });

        foreach (var table in relational.Tables)
        {
            var schema = table.Schema ?? "public";
            if (!current.Tables.TryGetValue((schema, table.Name), out var columns))
            {
                operations.Add(CreateTable(table));
                operations.AddRange(table.Indexes.Select(i => CreateIndex(table, i)));
                foreignKeys.AddRange(table.ForeignKeyConstraints.Select(fk => AddForeignKey(table, fk)));
                continue;
            }

            foreach (var column in table.Columns)
            {
                if (!columns.TryGetValue(column.Name, out var existing))
                {
                    operations.Add(AddColumn(table, column));
                    continue;
                }

                var change = Compare(table, column, existing);
                if (change is not null)
                {
                    if (change.IsDestructive && !force) destructive.Add(change);
                    else operations.Add(change.Operation!);
                }
                // Un campo que pasa a ser autoincremental (o deja de serlo) cambia solo la generación del valor, sin tocar datos.
                if (IsIdentity(column) != existing.IsIdentity)
                    operations.Add(IsIdentity(column) ? AddIdentity(table, column) : DropIdentity(table, column));
            }

            foreach (var orphan in columns.Keys.Where(name => table.Columns.All(c => c.Name != name)))
            {
                var change = new SchemaChange($"{schema}.{table.Name}.{orphan}", "Column exists in the database but not in the model.", true,
                    new DropColumnOperation { Schema = schema, Table = table.Name, Name = orphan });
                var declaredRemoved = removedColumns.TryGetValue((schema, table.Name), out var removed) && removed.Contains(orphan);
                if (force || declaredRemoved) operations.Add(change.Operation!);
                else destructive.Add(change);
            }

            foreach (var index in table.Indexes.Where(i => !current.Indexes.Contains((schema, i.Name))))
                online.AddRange(CreateIndexConcurrently(table, index));
            // Una clave secundaria que ya no se declara se quita (un índice no guarda datos), antes de crear las nuevas.
            foreach (var orphan in current.TableIndexes.Where(i => i.Schema == schema && i.Table == table.Name && IsDeclaredIndex(i.Name) && table.Indexes.All(x => x.Name != i.Name)))
                operations.Insert(0, new DropIndexOperation { Schema = schema, Table = table.Name, Name = orphan.Name });

            // Claves alternativas (una relación que apunta a SystemId) y claves foráneas que faltan; las que sobran se quitan,
            // porque quitar una restricción no pierde datos.
            foreach (var unique in table.UniqueConstraints.Where(u => u != table.PrimaryKey && !current.Constraints.Contains((schema, u.Name))))
                operations.Add(new AddUniqueConstraintOperation { Schema = schema, Table = table.Name, Name = unique.Name, Columns = unique.Columns.Select(c => c.Name).ToArray() });
            foreach (var fk in table.ForeignKeyConstraints.Where(fk => !current.Constraints.Contains((schema, fk.Name))))
            {
                foreignKeys.Add(AddForeignKey(table, fk, notValid: true));
                online.Add(ValidateForeignKey(table, fk));
            }
            // Una relación SetNull entre tablas por empresa creada antes de que se limitara a su campo, o una clave foránea sin
            // ON UPDATE CASCADE (anterior a renombrar registros, 03/12/2026): se rehace.
            foreach (var fk in table.ForeignKeyConstraints.Where(fk => current.Constraints.Contains((schema, fk.Name))
                && ((SetsNullWithCompany(fk) && current.WholeSetNull.Contains((schema, fk.Name))) || current.WithoutUpdateCascade.Contains((schema, fk.Name)))))
            {
                operations.Add(new DropForeignKeyOperation { Schema = schema, Table = table.Name, Name = fk.Name });
                foreignKeys.Add(AddForeignKey(table, fk, notValid: true));
                online.Add(ValidateForeignKey(table, fk));
            }
            foreach (var orphan in current.ForeignKeys.Where(c => c.Schema == schema && c.Table == table.Name && table.ForeignKeyConstraints.All(fk => fk.Name != c.Name)))
                operations.Add(new DropForeignKeyOperation { Schema = schema, Table = table.Name, Name = orphan.Name });
        }

        // Tablas declaradas [Obsoleted(Removed)] que aún existen: se borran (la declaración se conserva una versión para eso).
        foreach (var (schema, name) in removedTables.Where(t => current.Tables.ContainsKey((t.Schema, t.Name))))
            operations.Add(new DropTableOperation { Schema = schema, Name = name });

        operations.AddRange(foreignKeys);
        // Un cambio que espera un bloqueo más de 15 segundos (una consulta larga sobre la tabla) falla en vez de dejar
        // en cola todas las escrituras de detrás; se reintenta más tarde.
        var generator = context.GetService<IMigrationsSqlGenerator>();
        if (online.Count > 0 || operations.Count > 0 && generator.Generate(operations, model).Count > 0)
        {
            operations.Insert(0, new SqlOperation { Sql = $"SET lock_timeout = '{LockTimeout}';" });
            operations.AddRange(online);
            operations.Add(new SqlOperation { Sql = "RESET lock_timeout;", SuppressTransaction = online.Count > 0 });
        }

        var commands = operations.Count > 0 ? generator.Generate(operations, model) : [];
        return new SchemaPlan([.. operations.Where(o => o is not SqlOperation { Sql: var sql } || !sql.Contains("lock_timeout", StringComparison.Ordinal)).Select(Describe)], [.. commands.Select(c => c.CommandText)], destructive, commands);
    }

    /// <summary>Una línea legible por operación, para el informe de validación.</summary>
    private static SchemaPlanItem Describe(MigrationOperation operation)
    {
        static string Name(string? schema, string? name) => $"{schema ?? "public"}.{name}";
        return operation switch
        {
            EnsureSchemaOperation o => new(SchemaPlanAction.Add, $"schema {o.Name}"),
            CreateTableOperation o => new(SchemaPlanAction.Add, $"table {Name(o.Schema, o.Name)}"),
            AddColumnOperation o => new(SchemaPlanAction.Add, $"column {Name(o.Schema, o.Table)}.{o.Name} ({o.ColumnType}{(o.DefaultValue is { } d and not System.Text.Json.JsonDocument ? $", default {(d is string text ? $"'{text}'" : d)}" : "")})"),
            AlterColumnOperation o => new(SchemaPlanAction.Change, $"column {Name(o.Schema, o.Table)}.{o.Name}: {o.OldColumn.ColumnType} -> {o.ColumnType}"),
            DropColumnOperation o => new(SchemaPlanAction.Remove, $"column {Name(o.Schema, o.Table)}.{o.Name} (declared removed: its data is deleted)", LosesData: true),
            DropTableOperation o => new(SchemaPlanAction.Remove, $"table {Name(o.Schema, o.Name)} (declared removed: its data is deleted)", LosesData: true),
            CreateIndexOperation o => new(SchemaPlanAction.Add, $"index {o.Name} on {Name(o.Schema, o.Table)}"),
            DropIndexOperation o => new(SchemaPlanAction.Remove, $"index {o.Name} on {Name(o.Schema, o.Table)}"),
            AddUniqueConstraintOperation o => new(SchemaPlanAction.Add, $"unique key {o.Name} on {Name(o.Schema, o.Table)}"),
            AddForeignKeyOperation o => new(SchemaPlanAction.Add, $"foreign key {o.Name} on {Name(o.Schema, o.Table)}"),
            DropForeignKeyOperation o => new(SchemaPlanAction.Remove, $"foreign key {o.Name} on {Name(o.Schema, o.Table)}"),
            SqlOperation o when o.Sql.Contains("FOREIGN KEY", StringComparison.Ordinal) => new(SchemaPlanAction.Add, $"foreign key: {FirstLine(o.Sql)}"),
            SqlOperation o when o.Sql.StartsWith("CREATE", StringComparison.Ordinal) && o.Sql.Contains("INDEX CONCURRENTLY", StringComparison.Ordinal) => new(SchemaPlanAction.Add, $"index (online): {FirstLine(o.Sql)}"),
            SqlOperation o when o.Sql.Contains("VALIDATE CONSTRAINT", StringComparison.Ordinal) => new(SchemaPlanAction.Change, $"check foreign key: {FirstLine(o.Sql)}"),
            SqlOperation o => new(SchemaPlanAction.Change, FirstLine(o.Sql)),
            _ => new(SchemaPlanAction.Change, operation.GetType().Name.Replace("Operation", "")),
        };
    }

    private static string FirstLine(string sql) => sql.Trim().Split('\n')[0].Trim();

    private static CreateTableOperation CreateTable(ITable table)
    {
        var operation = new CreateTableOperation { Schema = table.Schema, Name = table.Name };
        // En el orden declarado (HasColumnOrder), no en el del modelo relacional.
        foreach (var column in table.Columns.OrderBy(c => c.Order ?? int.MaxValue))
            operation.Columns.Add(AddColumn(table, column));
        if (table.PrimaryKey is { } key)
        {
            operation.PrimaryKey = new AddPrimaryKeyOperation
            {
                Schema = table.Schema, Table = table.Name, Name = key.Name,
                Columns = key.Columns.Select(c => c.Name).ToArray(),
            };
        }
        foreach (var unique in table.UniqueConstraints.Where(u => u != table.PrimaryKey))
            operation.UniqueConstraints.Add(new AddUniqueConstraintOperation { Schema = table.Schema, Table = table.Name, Name = unique.Name, Columns = unique.Columns.Select(c => c.Name).ToArray() });
        return operation;
    }

    /// <summary>
    /// Una relación <c>SetNull</c> entre dos tablas por empresa: la clave foránea lleva <c>company_name</c> delante y al
    /// borrar solo se vacía el campo de la relación (<c>ON DELETE SET NULL (campo)</c>, PostgreSQL 15+); vaciar también la
    /// empresa violaría su <c>NOT NULL</c>.
    /// </summary>
    private static bool SetsNullWithCompany(IForeignKeyConstraint fk)
        => fk.OnDeleteAction == ReferentialAction.SetNull && fk.Columns.Count > 1 && fk.Columns.Any(c => c.Name == DotFoundry.Metadata.MetadataCompiler.CompanyFieldName);

    /// <summary>Cuánto espera un cambio de esquema por un bloqueo antes de fallar.</summary>
    public const string LockTimeout = "15s";

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static string Columns(IEnumerable<IColumn> columns) => string.Join(", ", columns.Select(c => Quote(c.Name)));

    /// <summary>
    /// Una clave foránea. En una tabla que ya existe va <c>NOT VALID</c> (no recorre las filas con la tabla bloqueada) y
    /// <see cref="ValidateForeignKey"/> la comprueba después sin impedir escrituras.
    /// </summary>
    private static MigrationOperation AddForeignKey(ITable table, IForeignKeyConstraint fk, bool notValid = false)
    {
        if (!SetsNullWithCompany(fk) && !notValid) return AddForeignKeyOperation(table, fk);
        var onDelete = fk.OnDeleteAction switch
        {
            ReferentialAction.Cascade => "CASCADE",
            ReferentialAction.Restrict => "RESTRICT",
            ReferentialAction.SetDefault => "SET DEFAULT",
            ReferentialAction.SetNull when SetsNullWithCompany(fk) => $"SET NULL ({Columns(fk.Columns.Where(c => c.Name != DotFoundry.Metadata.MetadataCompiler.CompanyFieldName))})",
            ReferentialAction.SetNull => "SET NULL",
            _ => "NO ACTION",
        };
        return new SqlOperation
        {
            Sql = $"ALTER TABLE {Quote(table.Schema ?? "public")}.{Quote(table.Name)} ADD CONSTRAINT {Quote(fk.Name)} " +
                  $"FOREIGN KEY ({Columns(fk.Columns)}) REFERENCES {Quote(fk.PrincipalTable.Schema ?? "public")}.{Quote(fk.PrincipalTable.Name)} ({Columns(fk.PrincipalColumns)}) " +
                  $"ON DELETE {onDelete} ON UPDATE CASCADE{(notValid ? " NOT VALID" : "")};",
        };
    }

    private static SqlOperation ValidateForeignKey(ITable table, IForeignKeyConstraint fk) => new()
    {
        Sql = $"ALTER TABLE {Quote(table.Schema ?? "public")}.{Quote(table.Name)} VALIDATE CONSTRAINT {Quote(fk.Name)};",
        SuppressTransaction = true,
    };

    /// <summary>
    /// Un índice nuevo en una tabla que ya existe, sin bloquear sus escrituras. Uno a medias de un intento anterior
    /// (inválido, que <see cref="ReadCurrentAsync"/> no cuenta) se quita antes.
    /// </summary>
    private static IEnumerable<SqlOperation> CreateIndexConcurrently(ITable table, ITableIndex index)
    {
        var schema = Quote(table.Schema ?? "public");
        yield return new SqlOperation { Sql = $"DROP INDEX CONCURRENTLY IF EXISTS {schema}.{Quote(index.Name)};", SuppressTransaction = true };
        yield return new SqlOperation
        {
            Sql = $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX CONCURRENTLY {Quote(index.Name)} ON {schema}.{Quote(table.Name)} ({Columns(index.Columns)})" +
                  (string.IsNullOrWhiteSpace(index.Filter) ? "" : $" WHERE {index.Filter}") + ";",
            SuppressTransaction = true,
        };
    }

    private static AddForeignKeyOperation AddForeignKeyOperation(ITable table, IForeignKeyConstraint fk) => new()
    {
        Schema = table.Schema, Table = table.Name, Name = fk.Name,
        Columns = fk.Columns.Select(c => c.Name).ToArray(),
        PrincipalSchema = fk.PrincipalTable.Schema, PrincipalTable = fk.PrincipalTable.Name,
        PrincipalColumns = fk.PrincipalColumns.Select(c => c.Name).ToArray(),
        OnDelete = fk.OnDeleteAction,
        // Renombrar una fila (cambiar su clave) arrastra a las que la referencian (03/12/2026).
        OnUpdate = ReferentialAction.Cascade,
    };

    private static AddColumnOperation AddColumn(ITable table, IColumn column)
    {
        // Con conversor (un ExtensibleEnum se guarda como su ordinal) cuenta el tipo de la columna, no el de la propiedad.
        var mapping = column.PropertyMappings.First();
        var clrType = mapping.TypeMapping.Converter?.ProviderClrType ?? mapping.Property.ClrType;
        var operation = new AddColumnOperation
        {
            Schema = table.Schema, Table = table.Name, Name = column.Name,
            ClrType = clrType, ColumnType = column.StoreType, IsNullable = column.IsNullable,
            DefaultValueSql = column.DefaultValueSql, DefaultValue = column.DefaultValue,
        };
        // Un campo autoincremental es una columna identidad: PostgreSQL le da el siguiente número si el INSERT no lo trae.
        if (IsIdentity(column))
        {
            operation.AddAnnotation(IdentityAnnotation, NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);
            return operation;
        }
        // Una columna obligatoria lleva en la base de datos el valor por defecto de su tipo .NET (0, false, '' …): una
        // columna nueva se rellena en las filas que ya existen y un INSERT externo que no
        // la nombra sigue funcionando. Un valor por defecto de C# distinto se aplica al crear la fila desde el runtime.
        if (!column.IsNullable && column.DefaultValue is null && column.DefaultValueSql is null)
            operation.DefaultValue = ClrDefault(Nullable.GetUnderlyingType(clrType) ?? clrType);
        return operation;
    }

    /// <summary>La anotación con la que el generador de SQL de Npgsql escribe <c>GENERATED BY DEFAULT AS IDENTITY</c>.</summary>
    private const string IdentityAnnotation = "Npgsql:ValueGenerationStrategy";

    /// <summary>¿La columna es la de un campo autoincremental (<c>PlatformDbContext</c> la declara identidad)?</summary>
    private static bool IsIdentity(IColumn column)
        => column.PropertyMappings.Any(m => m.Property.GetValueGenerationStrategy() == NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

    /// <summary>
    /// Convierte en identidad una columna que ya existe: quita su valor por defecto (el 0 de las columnas obligatorias),
    /// añade la identidad y adelanta el contador al mayor valor que ya hay, para que la siguiente fila no choque con la clave.
    /// </summary>
    private static SqlOperation AddIdentity(ITable table, IColumn column)
    {
        var target = $"\"{table.Schema}\".\"{table.Name}\"";
        var name = $"\"{column.Name}\"";
        return new SqlOperation
        {
            Sql = $"""
                ALTER TABLE {target} ALTER COLUMN {name} DROP DEFAULT;
                ALTER TABLE {target} ALTER COLUMN {name} ADD GENERATED BY DEFAULT AS IDENTITY;
                SELECT setval(pg_get_serial_sequence('{target}', '{column.Name}'), GREATEST(COALESCE(MAX({name}), 0), 1), COALESCE(MAX({name}), 0) > 0) FROM {target};
                """,
        };
    }

    /// <summary>Deja de ser autoincremental: la columna conserva sus valores y vuelve a llevar el 0 por defecto de las obligatorias.</summary>
    private static SqlOperation DropIdentity(ITable table, IColumn column) => new()
    {
        Sql = $"""
            ALTER TABLE "{table.Schema}"."{table.Name}" ALTER COLUMN "{column.Name}" DROP IDENTITY IF EXISTS;
            ALTER TABLE "{table.Schema}"."{table.Name}" ALTER COLUMN "{column.Name}" SET DEFAULT 0;
            """,
    };

    private static object ClrDefault(Type type) => type == typeof(string) ? string.Empty
        : type == typeof(byte[]) ? Array.Empty<byte>()
        : type == typeof(System.Text.Json.JsonDocument) ? System.Text.Json.JsonDocument.Parse("{}")
        : type.IsEnum ? Enum.ToObject(type, 0)
        : Activator.CreateInstance(type)!;

    private static CreateIndexOperation CreateIndex(ITable table, ITableIndex index) => new()
    {
        Schema = table.Schema, Table = table.Name, Name = index.Name, IsUnique = index.IsUnique,
        Columns = index.Columns.Select(c => c.Name).ToArray(), Filter = index.Filter,
    };

    /// <summary>¿Es el nombre de una clave secundaria declarada con <c>[Index]</c>/<c>[Unique]</c> (las que el sincronizador gestiona)?</summary>
    private static bool IsDeclaredIndex(string name) => name.StartsWith("ix_", StringComparison.Ordinal) || name.StartsWith("ux_", StringComparison.Ordinal);

    /// <summary>Qué hacer con una columna que ya existe: nada, ampliarla, o un cambio destructivo que hay que rechazar.</summary>
    private static SchemaChange? Compare(ITable table, IColumn column, ExistingColumn existing)
    {
        var target = column.StoreType;
        var typeChanged = !string.Equals(Normalize(target), Normalize(existing.DataType), StringComparison.OrdinalIgnoreCase);
        var nullabilityTightened = !column.IsNullable && existing.IsNullable;
        var nullabilityRelaxed = column.IsNullable && !existing.IsNullable;
        if (!typeChanged && !nullabilityTightened && !nullabilityRelaxed) return null;

        var name = $"{table.Schema}.{table.Name}.{column.Name}";
        var alter = new AlterColumnOperation
        {
            Schema = table.Schema, Table = table.Name, Name = column.Name,
            ClrType = column.PropertyMappings.First().Property.ClrType, ColumnType = target, IsNullable = column.IsNullable,
            OldColumn = new AddColumnOperation { ColumnType = existing.DataType, IsNullable = existing.IsNullable },
        };

        if (typeChanged && !IsWidening(existing.DataType, target))
            return new SchemaChange(name, $"Type would change from {existing.DataType} to {target}.", true, alter);
        if (nullabilityTightened)
            return new SchemaChange(name, "Column would become NOT NULL.", true, alter);
        return new SchemaChange(name, typeChanged ? $"Widen {existing.DataType} to {target}." : "Allow NULL.", false, alter);
    }

    /// <summary>Solo se amplía sin perder datos un varchar a otro más largo o a text, y un entero a otro más grande.</summary>
    private static bool IsWidening(string from, string to)
    {
        static int? Length(string type) => type.StartsWith("character varying(", StringComparison.OrdinalIgnoreCase)
            ? int.Parse(type.AsSpan(18, type.Length - 19)) : null;
        if (Length(from) is { } fromLength)
            return to.Equals("text", StringComparison.OrdinalIgnoreCase) || (Length(to) is { } toLength && toLength > fromLength);
        var ints = new[] { "smallint", "integer", "bigint" };
        var a = Array.IndexOf(ints, from.ToLowerInvariant());
        var b = Array.IndexOf(ints, to.ToLowerInvariant());
        return a >= 0 && b > a;
    }

    private static string Normalize(string type) => type.Replace(" ", "").ToLowerInvariant();

    private sealed record ExistingColumn(string DataType, bool IsNullable, bool IsIdentity);

    private sealed record CurrentSchema(
        HashSet<string> Schemas,
        Dictionary<(string Schema, string Table), Dictionary<string, ExistingColumn>> Tables,
        HashSet<(string Schema, string Name)> Indexes,
        HashSet<(string Schema, string Name)> Constraints,
        List<(string Schema, string Table, string Name)> ForeignKeys)
    {
        /// <summary>Los índices de cada tabla, para quitar las claves secundarias que ya no se declaran.</summary>
        public List<(string Schema, string Table, string Name)> TableIndexes { get; } = [];

        /// <summary>Claves foráneas compuestas con <c>ON DELETE SET NULL</c> sin lista de columnas (las vacían todas).</summary>
        public HashSet<(string Schema, string Name)> WholeSetNull { get; } = [];

        /// <summary>Claves foráneas sin <c>ON UPDATE CASCADE</c>: renombrar la fila a la que apuntan no las arrastraría.</summary>
        public HashSet<(string Schema, string Name)> WithoutUpdateCascade { get; } = [];
    }

    private async Task<CurrentSchema> ReadCurrentAsync(string[] schemas, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        var wasClosed = connection.State != System.Data.ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(cancellationToken);
        try
        {
            var result = new CurrentSchema([], [], [], [], []);

            await using (var cmd = new NpgsqlCommand("select nspname from pg_namespace where nspname = any(@schemas)", connection))
            {
                cmd.Parameters.AddWithValue("schemas", schemas);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) result.Schemas.Add(reader.GetString(0));
            }

            await using (var cmd = new NpgsqlCommand("""
                select n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod), not a.attnotnull, a.attidentity <> ''
                from pg_attribute a
                join pg_class c on c.oid = a.attrelid
                join pg_namespace n on n.oid = c.relnamespace
                where c.relkind = 'r' and a.attnum > 0 and not a.attisdropped and n.nspname = any(@schemas)
                """, connection))
            {
                cmd.Parameters.AddWithValue("schemas", schemas);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var key = (reader.GetString(0), reader.GetString(1));
                    if (!result.Tables.TryGetValue(key, out var columns)) result.Tables[key] = columns = new(StringComparer.Ordinal);
                    columns[reader.GetString(2)] = new ExistingColumn(reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5));
                }
            }

            await using (var cmd = new NpgsqlCommand("""
                select n.nspname, ic.relname, tc.relname from pg_index i
                join pg_class ic on ic.oid = i.indexrelid join pg_class tc on tc.oid = i.indrelid join pg_namespace n on n.oid = ic.relnamespace
                where n.nspname = any(@schemas) and i.indisvalid
                """, connection))
            {
                cmd.Parameters.AddWithValue("schemas", schemas);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    result.Indexes.Add((reader.GetString(0), reader.GetString(1)));
                    result.TableIndexes.Add((reader.GetString(0), reader.GetString(2), reader.GetString(1)));
                }
            }

            await using (var cmd = new NpgsqlCommand("""
                select n.nspname, c.relname, con.conname, con.contype,
                       con.confdeltype = 'n' and con.confdelsetcols is null and array_length(con.conkey, 1) > 1,
                       con.confupdtype
                from pg_constraint con
                join pg_class c on c.oid = con.conrelid
                join pg_namespace n on n.oid = c.relnamespace
                where con.contype in ('f', 'u') and n.nspname = any(@schemas)
                """, connection))
            {
                cmd.Parameters.AddWithValue("schemas", schemas);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    result.Constraints.Add((reader.GetString(0), reader.GetString(2)));
                    if (reader.GetChar(3) == 'f')
                        result.ForeignKeys.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                    if (!reader.IsDBNull(4) && reader.GetBoolean(4))
                        result.WholeSetNull.Add((reader.GetString(0), reader.GetString(2)));
                    if (reader.GetChar(3) == 'f' && reader.GetChar(5) != 'c')
                        result.WithoutUpdateCascade.Add((reader.GetString(0), reader.GetString(2)));
                }
            }

            return result;
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }
    }
}

/// <summary>Lo que la sincronización aplicó.</summary>
public sealed record SchemaSyncReport(IReadOnlyList<string> Statements);

/// <summary>
/// Lo que haría la sincronización (<see cref="SchemaSynchronizer.PlanAsync"/>): una línea legible por cambio, las sentencias
/// SQL y los cambios destructivos que se rechazarían.
/// </summary>
public sealed record SchemaPlan(IReadOnlyList<SchemaPlanItem> Changes, IReadOnlyList<string> Statements, IReadOnlyList<SchemaChange> Destructive, IReadOnlyList<MigrationCommand> Commands)
{
    public bool IsEmpty => Changes.Count == 0 && Destructive.Count == 0;
}

public enum SchemaPlanAction { Add, Change, Remove }

/// <summary>Un cambio del plan: <c>+</c> añade, <c>~</c> cambia, <c>-</c> quita; <see cref="LosesData"/> si borra datos.</summary>
public sealed record SchemaPlanItem(SchemaPlanAction Action, string Description, bool LosesData = false)
{
    public override string ToString() => $"{Action switch { SchemaPlanAction.Add => "+", SchemaPlanAction.Remove => "-", _ => "~" }} {Description}";
}

/// <summary>Un cambio detectado entre el modelo y la base de datos.</summary>
public sealed record SchemaChange(string Object, string Description, bool IsDestructive, MigrationOperation? Operation)
{
    public override string ToString() => $"{Object}: {Description}";
}

public sealed class DestructiveSchemaChangeException(IReadOnlyList<SchemaChange> changes)
    : Exception($"The schema needs {changes.Count} destructive change(s), which are rejected. Mark the field or table [Obsoleted] and move the data in an upgrade step, or synchronize with force.{Environment.NewLine}{string.Join(Environment.NewLine, changes)}")
{
    public IReadOnlyList<SchemaChange> Changes { get; } = changes;
}
