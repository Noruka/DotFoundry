using System.Globalization;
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
/// Compares the EF Core model with the actual PostgreSQL schema and applies additions and widenings (schemas, tables,
/// columns, wider columns, relation foreign keys). There are no migration files: each table and field id is its physical name, so
/// renaming a class or a property changes nothing in the database. Destructive changes (dropping a column,
/// changing a type, shortening a length, making a column required) are rejected unless <c>force</c> is set: the right
/// path is <see cref="DotFoundry.Tables.ObsoletedAttribute"/> plus an upgrade step.
/// </summary>
public sealed class SchemaSynchronizer(PlatformDbContext context, ILogger<SchemaSynchronizer> logger)
{
    /// <summary>Applies the plan (<see cref="PlanAsync"/>); with destructive changes and without <paramref name="force"/>, applies nothing and throws.</summary>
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
    /// Compares the context model with the database and returns what <see cref="SynchronizeAsync"/> would do, without
    /// running anything (package validation shows it in its report
    /// before installing). Destructive changes are kept apart, in <see cref="SchemaPlan.Destructive"/>.
    /// </summary>
    public async Task<SchemaPlan> PlanAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        // The design-time model keeps column order (HasColumnOrder); the optimized runtime model does not.
        var model = context.GetService<IDesignTimeModel>().Model;
        var relational = model.GetRelationalModel();
        var removedTables = context.Metadata.RemovedTables;
        // The column a SetNull foreign key empties: only the relation's own field, never the company or the row fields
        // that complete a composite key.
        var setNull = context.Metadata.Tables.SelectMany(t => t.Relations).Where(f => f.Relation!.HasForeignKey)
            .ToDictionary(f => f.Relation!.ConstraintName, f => f.Name);
        MigrationOperation AddForeignKey(ITable table, IForeignKeyConstraint fk, bool notValid = false) => ForeignKey(table, fk, setNull.GetValueOrDefault(fk.Name), notValid);
        var schemas = relational.Tables.Select(t => t.Schema ?? "public").Concat(removedTables.Select(t => t.Schema)).Distinct().ToArray();
        var current = await ReadCurrentAsync(schemas, cancellationToken);
        // Columns declared [Obsoleted(Removed)]: the only column drop applied without force.
        var removedColumns = context.Metadata.Tables.ToDictionary(t => (t.Schema, t.Name), t => t.RemovedFields);

        var operations = new List<MigrationOperation>();
        // Foreign keys go last, once every table and column of this batch exists.
        var foreignKeys = new List<MigrationOperation>();
        // Changes to tables that already have data, without blocking their writes: indexes with CONCURRENTLY and
        // validation of foreign keys added NOT VALID, outside the transaction and at the end.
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
                // A field that becomes autoincrement (or stops being one) only changes value generation, without touching data.
                if (IsIdentity(column) != existing.IsIdentity)
                    operations.Add(IsIdentity(column) ? AddIdentity(table, column) : DropIdentity(table, column));
            }

            foreach (var orphan in columns.Keys.Where(name => table.Columns.All(c => c.Name != name)))
            {
                var change = new SchemaChange($"{schema}.{table.Name}.{orphan}", $"Column exists in the database but not in the model (if its property was renamed, keep the column with [Field(\"{orphan}\")]).", true,
                    new DropColumnOperation { Schema = schema, Table = table.Name, Name = orphan });
                var declaredRemoved = removedColumns.TryGetValue((schema, table.Name), out var removed) && removed.Contains(orphan);
                if (force || declaredRemoved) operations.Add(change.Operation!);
                else destructive.Add(change);
            }

            foreach (var index in table.Indexes.Where(i => !current.Indexes.Contains((schema, i.Name))))
                online.AddRange(CreateIndexConcurrently(table, index));
            // A secondary key no longer declared is dropped (an index holds no data), before creating the new ones.
            foreach (var orphan in current.TableIndexes.Where(i => i.Schema == schema && i.Table == table.Name && IsDeclaredIndex(i.Name) && table.Indexes.All(x => x.Name != i.Name)))
                operations.Insert(0, new DropIndexOperation { Schema = schema, Table = table.Name, Name = orphan.Name });

            // Missing alternate keys (a relation pointing to SystemId) and foreign keys; extra ones are dropped,
            // because dropping a constraint loses no data.
            foreach (var unique in table.UniqueConstraints.Where(u => u != table.PrimaryKey && !current.Constraints.Contains((schema, u.Name))))
                operations.Add(new AddUniqueConstraintOperation { Schema = schema, Table = table.Name, Name = unique.Name, Columns = unique.Columns.Select(c => c.Name).ToArray() });
            foreach (var fk in table.ForeignKeyConstraints.Where(fk => !current.Constraints.Contains((schema, fk.Name))))
            {
                foreignKeys.Add(AddForeignKey(table, fk, notValid: true));
                online.Add(ValidateForeignKey(table, fk));
            }
            // A SetNull relation between per-company tables created before it was limited to its field, or a foreign key
            // without ON UPDATE CASCADE (predates record renaming): it is recreated.
            foreach (var fk in table.ForeignKeyConstraints.Where(fk => current.Constraints.Contains((schema, fk.Name))
                && ((SetsNullPartially(fk) && current.WholeSetNull.Contains((schema, fk.Name))) || current.WithoutUpdateCascade.Contains((schema, fk.Name)))))
            {
                operations.Add(new DropForeignKeyOperation { Schema = schema, Table = table.Name, Name = fk.Name });
                foreignKeys.Add(AddForeignKey(table, fk, notValid: true));
                online.Add(ValidateForeignKey(table, fk));
            }
            foreach (var orphan in current.ForeignKeys.Where(c => c.Schema == schema && c.Table == table.Name && table.ForeignKeyConstraints.All(fk => fk.Name != c.Name)))
                operations.Add(new DropForeignKeyOperation { Schema = schema, Table = table.Name, Name = orphan.Name });
        }

        // Tables declared [Obsoleted(Removed)] that still exist are dropped (the declaration is kept for one version for this).
        foreach (var (schema, name) in removedTables.Where(t => current.Tables.ContainsKey((t.Schema, t.Name))))
            operations.Add(new DropTableOperation { Schema = schema, Name = name });

        // A table that exists in an installed extension's schema but is no longer in the model is reported, never left
        // behind silently: a renamed class without [Table] would otherwise start empty while its data stays in the old table.
        // The platform's own schema also holds tables outside the model (file storage), so only extension schemas count.
        var declared = relational.Tables.Select(t => (t.Schema ?? "public", t.Name)).Concat(removedTables).ToHashSet();
        var platformSchemas = context.Metadata.Tables.Where(t => t.Extension.Id.StartsWith("dotfoundry", StringComparison.Ordinal)).Select(t => t.Schema).ToHashSet();
        foreach (var orphan in current.Tables.Keys.Where(t => !force && !platformSchemas.Contains(t.Schema) && !declared.Contains(t)).Order())
            destructive.Add(new SchemaChange($"{orphan.Item1}.{orphan.Item2}",
                $"Table exists in the database but not in the model (if its class was renamed, keep the table with [Table(\"{orphan.Item2}\")]).", true, null));

        operations.AddRange(foreignKeys);
        // A change waiting more than 15 seconds for a lock (a long query on the table) fails instead of queueing
        // every write behind it; it is retried later.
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

    /// <summary>One readable line per operation, for the validation report.</summary>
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
        // In declaration order (HasColumnOrder), not the relational model's order.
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
    /// A <c>SetNull</c> relation between two per-company tables: the foreign key is prefixed with <c>company_name</c> and on
    /// delete only the relation field is cleared (<c>ON DELETE SET NULL (field)</c>, PostgreSQL 15+); clearing the
    /// company too would violate its <c>NOT NULL</c>.
    /// </summary>
    private static bool SetsNullPartially(IForeignKeyConstraint fk)
        => fk.OnDeleteAction == ReferentialAction.SetNull && fk.Columns.Count > 1;

    /// <summary>How long a schema change waits for a lock before failing.</summary>
    public const string LockTimeout = "15s";

    private static string Columns(IEnumerable<IColumn> columns) => string.Join(", ", columns.Select(c => SqlIdentifiers.Quote(c.Name)));

    /// <summary>
    /// A foreign key. On an existing table it is added <c>NOT VALID</c> (it does not scan rows with the table locked) and
    /// <see cref="ValidateForeignKey"/> checks it afterwards without blocking writes.
    /// </summary>
    private static MigrationOperation ForeignKey(ITable table, IForeignKeyConstraint fk, string? setNullColumn, bool notValid)
    {
        if (!SetsNullPartially(fk) && !notValid) return AddForeignKeyOperation(table, fk);
        var onDelete = fk.OnDeleteAction switch
        {
            ReferentialAction.Cascade => "CASCADE",
            ReferentialAction.Restrict => "RESTRICT",
            ReferentialAction.SetDefault => "SET DEFAULT",
            ReferentialAction.SetNull when SetsNullPartially(fk) => setNullColumn is not null
                ? $"SET NULL ({SqlIdentifiers.Quote(setNullColumn)})"
                : $"SET NULL ({Columns(fk.Columns.Where(c => c.Name != DotFoundry.Metadata.MetadataCompiler.CompanyFieldName))})",
            ReferentialAction.SetNull => "SET NULL",
            _ => "NO ACTION",
        };
        return new SqlOperation
        {
            Sql = $"ALTER TABLE {SqlIdentifiers.Quote(table.Schema ?? "public")}.{SqlIdentifiers.Quote(table.Name)} ADD CONSTRAINT {SqlIdentifiers.Quote(fk.Name)} " +
                  $"FOREIGN KEY ({Columns(fk.Columns)}) REFERENCES {SqlIdentifiers.Quote(fk.PrincipalTable.Schema ?? "public")}.{SqlIdentifiers.Quote(fk.PrincipalTable.Name)} ({Columns(fk.PrincipalColumns)}) " +
                  $"ON DELETE {onDelete} ON UPDATE CASCADE{(notValid ? " NOT VALID" : "")};",
        };
    }

    private static SqlOperation ValidateForeignKey(ITable table, IForeignKeyConstraint fk) => new()
    {
        Sql = $"ALTER TABLE {SqlIdentifiers.Quote(table.Schema ?? "public")}.{SqlIdentifiers.Quote(table.Name)} VALIDATE CONSTRAINT {SqlIdentifiers.Quote(fk.Name)};",
        SuppressTransaction = true,
    };

    /// <summary>
    /// A new index on an existing table, without blocking its writes. A half-built one from an earlier attempt
    /// (invalid, which <see cref="ReadCurrentAsync"/> does not count) is dropped first.
    /// </summary>
    private static IEnumerable<SqlOperation> CreateIndexConcurrently(ITable table, ITableIndex index)
    {
        var schema = SqlIdentifiers.Quote(table.Schema ?? "public");
        yield return new SqlOperation { Sql = $"DROP INDEX CONCURRENTLY IF EXISTS {schema}.{SqlIdentifiers.Quote(index.Name)};", SuppressTransaction = true };
        yield return new SqlOperation
        {
            Sql = $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX CONCURRENTLY {SqlIdentifiers.Quote(index.Name)} ON {schema}.{SqlIdentifiers.Quote(table.Name)} ({Columns(index.Columns)})" +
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
        // Renaming a row (changing its key) carries along the rows that reference it.
        OnUpdate = ReferentialAction.Cascade,
    };

    private static AddColumnOperation AddColumn(ITable table, IColumn column)
    {
        // With a converter (an ExtensibleEnum is stored as its ordinal) the column type counts, not the property type.
        var mapping = column.PropertyMappings[0];
        var clrType = mapping.TypeMapping.Converter?.ProviderClrType ?? mapping.Property.ClrType;
        var operation = new AddColumnOperation
        {
            Schema = table.Schema, Table = table.Name, Name = column.Name,
            ClrType = clrType, ColumnType = column.StoreType, IsNullable = column.IsNullable,
            DefaultValueSql = column.DefaultValueSql, DefaultValue = column.DefaultValue,
        };
        // An autoincrement field is an identity column: PostgreSQL supplies the next number if the INSERT does not.
        if (IsIdentity(column))
        {
            operation.AddAnnotation(IdentityAnnotation, NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);
            return operation;
        }
        // A required column gets the default value of its .NET type in the database (0, false, '' …): a new
        // column is filled in existing rows, and an external INSERT that does not
        // name it keeps working. A different C# default value is applied when the runtime creates the row.
        if (!column.IsNullable && column.DefaultValue is null && column.DefaultValueSql is null)
            operation.DefaultValue = ClrDefault(Nullable.GetUnderlyingType(clrType) ?? clrType);
        return operation;
    }

    /// <summary>The annotation Npgsql's SQL generator uses to write <c>GENERATED BY DEFAULT AS IDENTITY</c>.</summary>
    private const string IdentityAnnotation = "Npgsql:ValueGenerationStrategy";

    /// <summary>Whether the column belongs to an autoincrement field (<c>PlatformDbContext</c> declares it identity).</summary>
    private static bool IsIdentity(IColumn column)
        => column.PropertyMappings.Any(m => m.Property.GetValueGenerationStrategy() == NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

    /// <summary>
    /// Turns an existing column into an identity: drops its default value (the 0 of required columns),
    /// adds the identity and advances the counter to the highest existing value, so the next row does not collide on the key.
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

    /// <summary>No longer autoincrement: the column keeps its values and gets the required columns' default 0 back.</summary>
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

    /// <summary>Whether it is the name of a secondary key declared with <c>[Index]</c>/<c>[Unique]</c> (those the synchronizer manages).</summary>
    private static bool IsDeclaredIndex(string name) => name.StartsWith("ix_", StringComparison.Ordinal) || name.StartsWith("ux_", StringComparison.Ordinal);

    /// <summary>What to do with an existing column: nothing, widen it, or a destructive change that must be rejected.</summary>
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
            ClrType = column.PropertyMappings[0].Property.ClrType, ColumnType = target, IsNullable = column.IsNullable,
            OldColumn = new AddColumnOperation { ColumnType = existing.DataType, IsNullable = existing.IsNullable },
        };

        if (typeChanged && !IsWidening(existing.DataType, target))
            return new SchemaChange(name, $"Type would change from {existing.DataType} to {target}.", true, alter);
        if (nullabilityTightened)
            return new SchemaChange(name, "Column would become NOT NULL.", true, alter);
        return new SchemaChange(name, typeChanged ? $"Widen {existing.DataType} to {target}." : "Allow NULL.", false, alter);
    }

    /// <summary>Only a varchar to a longer one or to text, and an integer to a larger one, widen without losing data.</summary>
    private static bool IsWidening(string from, string to)
    {
        static int? Length(string type) => type.StartsWith("character varying(", StringComparison.OrdinalIgnoreCase)
            ? int.Parse(type.AsSpan(18, type.Length - 19), CultureInfo.InvariantCulture) : null;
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
        /// <summary>Each table's indexes, to drop secondary keys that are no longer declared.</summary>
        public List<(string Schema, string Table, string Name)> TableIndexes { get; } = [];

        /// <summary>Composite foreign keys with <c>ON DELETE SET NULL</c> without a column list (they clear all columns).</summary>
        public HashSet<(string Schema, string Name)> WholeSetNull { get; } = [];

        /// <summary>Foreign keys without <c>ON UPDATE CASCADE</c>: renaming the row they point to would not carry them along.</summary>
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

/// <summary>What the synchronization applied.</summary>
public sealed record SchemaSyncReport(IReadOnlyList<string> Statements);

/// <summary>
/// What the synchronization would do (<see cref="SchemaSynchronizer.PlanAsync"/>): one readable line per change, the SQL
/// statements and the destructive changes that would be rejected.
/// </summary>
public sealed record SchemaPlan(IReadOnlyList<SchemaPlanItem> Changes, IReadOnlyList<string> Statements, IReadOnlyList<SchemaChange> Destructive, IReadOnlyList<MigrationCommand> Commands)
{
    public bool IsEmpty => Changes.Count == 0 && Destructive.Count == 0;
}

public enum SchemaPlanAction { Add, Change, Remove }

/// <summary>A plan change: <c>+</c> adds, <c>~</c> changes, <c>-</c> removes; <see cref="LosesData"/> if it deletes data.</summary>
public sealed record SchemaPlanItem(SchemaPlanAction Action, string Description, bool LosesData = false)
{
    public override string ToString() => $"{Action switch { SchemaPlanAction.Add => "+", SchemaPlanAction.Remove => "-", _ => "~" }} {Description}";
}

/// <summary>A change detected between the model and the database.</summary>
public sealed record SchemaChange(string Object, string Description, bool IsDestructive, MigrationOperation? Operation)
{
    public override string ToString() => $"{Object}: {Description}";
}

public sealed class DestructiveSchemaChangeException(IReadOnlyList<SchemaChange> changes)
    : Exception($"The schema needs {changes.Count} destructive change(s), which are rejected. Mark the field or table [Obsoleted] and move the data in an upgrade step, or synchronize with force.{Environment.NewLine}{string.Join(Environment.NewLine, changes)}")
{
    public IReadOnlyList<SchemaChange> Changes { get; } = changes;
}
