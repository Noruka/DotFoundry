using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

public class SchemaSynchronizerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string V1 = """
        [Table("customer")] public class Customer : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("credit_limit")] public decimal CreditLimit { get; set; }
        }
        """;

    [Fact]
    public async Task Creates_schema_table_columns_and_indexes_and_is_idempotent()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.one", V1));
        await using var context = pg.CreateContext(model);

        var report = await pg.Synchronizer(context).SynchronizeAsync();
        Assert.Contains(report.Statements, s => s.Contains("CREATE SCHEMA", StringComparison.OrdinalIgnoreCase) && s.Contains("acme_one"));
        Assert.Contains(report.Statements, s => s.Contains("CREATE TABLE acme_one.customer"));
        Assert.Contains(report.Statements, s => s.Contains("CREATE UNIQUE INDEX \"IX_customer_system_id\""));

        var columns = await ColumnsAsync("acme_one", "customer");
        Assert.Equal(["no", "name", "credit_limit", "company_name", "system_id", "system_created_at", "system_created_by", "system_modified_at", "system_modified_by"], columns.Select(c => c.Name));
        Assert.Equal("character varying(20)", columns[0].Type);
        Assert.Equal("numeric", columns[2].Type);

        var again = await pg.Synchronizer(context).SynchronizeAsync();
        Assert.Empty(again.Statements);
    }

    [Fact]
    public async Task An_index_on_an_existing_table_is_built_online_and_a_foreign_key_is_checked_afterwards()
    {
        pg.SkipIfUnavailable();
        await using (var v1 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.online", V1))))
            await pg.Synchronizer(v1).SynchronizeAsync();

        // v2: an index on the existing table and another table with a relation to it.
        const string v2Code = """
            [Table("customer"), Index(nameof(Name))] public class Customer : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(50), Field("name")] public string Name { get; set; } = "";
                [Field("credit_limit")] public decimal CreditLimit { get; set; }
            }
            [Table("order")] public class Order : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(20), Field("customer_no"), TableRelation(typeof(Customer))] public string? CustomerNo { get; set; }
            }
            """;
        await using var v2 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.online", v2Code)));
        var report = await pg.Synchronizer(v2).SynchronizeAsync();
        Assert.Contains(report.Statements, s => s.StartsWith("SET lock_timeout", StringComparison.Ordinal));
        Assert.Contains(report.Statements, s => s.Contains("INDEX CONCURRENTLY", StringComparison.Ordinal) && s.Contains("customer"));
        Assert.Empty((await pg.Synchronizer(v2).SynchronizeAsync()).Statements);
        await using var connection = new NpgsqlConnection(pg.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand("select count(*) from pg_index i join pg_class c on c.oid = i.indexrelid join pg_namespace n on n.oid = c.relnamespace where n.nspname = 'acme_online' and not i.indisvalid", connection);
        Assert.Equal(0L, await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Renaming_a_class_or_property_changes_nothing_and_new_fields_and_widening_are_applied()
    {
        pg.SkipIfUnavailable();
        await using (var v1 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.two", V1))))
        {
            await pg.Synchronizer(v1).SynchronizeAsync();
            await v1.Database.ExecuteSqlRawAsync("insert into acme_two.customer (no, name, credit_limit, company_name, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values ('C1', 'Ana', 10, 'Main', gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid())");
        }

        // v2: the class and property are renamed (same physical name), name grows and a mandatory field appears.
        const string v2Code = """
            [Table("customer")] public class Client : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string Number { get; set; } = "";
                [MaxLength(100), Field("name")] public string Name { get; set; } = "";
                [Field("credit_limit")] public decimal CreditLimit { get; set; }
                [Field("blocked")] public bool Blocked { get; set; }
            }
            """;
        await using var v2 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.two", v2Code)));
        var report = await pg.Synchronizer(v2).SynchronizeAsync();

        Assert.DoesNotContain(report.Statements, s => s.Contains("DROP", StringComparison.OrdinalIgnoreCase) || s.Contains("RENAME", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Statements, s => s.Contains("ADD blocked boolean NOT NULL DEFAULT FALSE"));
        Assert.Contains(report.Statements, s => s.Contains("ALTER COLUMN name TYPE character varying(100)"));
        var columns = await ColumnsAsync("acme_two", "customer");
        Assert.Equal("character varying(100)", columns.Single(c => c.Name == "name").Type);
        Assert.Contains(columns, c => c.Name == "blocked");
        Assert.Equal(1, await v2.Database.SqlQueryRaw<int>("select count(*)::int as \"Value\" from acme_two.customer").SingleAsync());
    }

    [Fact]
    public async Task Destructive_changes_are_rejected_unless_forced()
    {
        pg.SkipIfUnavailable();
        await using (var v1 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.three", V1))))
            await pg.Synchronizer(v1).SynchronizeAsync();

        // credit_limit is dropped, name shrinks and does not change type.
        const string v2Code = """
            [Table("customer")] public class Customer : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(10), Field("name")] public string Name { get; set; } = "";
            }
            """;
        await using var v2 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.three", v2Code)));
        var error = await Assert.ThrowsAsync<DestructiveSchemaChangeException>(() => pg.Synchronizer(v2).SynchronizeAsync());
        Assert.Equal(2, error.Changes.Count);
        Assert.Contains(error.Changes, c => c.Object == "acme_three.customer.credit_limit");
        Assert.Contains(error.Changes, c => c.Object == "acme_three.customer.name" && c.Description.Contains("Type would change"));
        Assert.Contains("[Obsoleted]", error.Message);

        var forced = await pg.Synchronizer(v2).SynchronizeAsync(force: true);
        Assert.Contains(forced.Statements, s => s.Contains("DROP COLUMN credit_limit"));
        Assert.DoesNotContain((await ColumnsAsync("acme_three", "customer")).Select(c => c.Name), n => n == "credit_limit");
    }

    [Fact]
    public async Task Renaming_a_class_or_property_without_a_declared_name_is_rejected_with_the_name_to_keep()
    {
        pg.SkipIfUnavailable();
        const string v1Code = """
            public class Customer : TableEntity
            {
                [Key, MaxLength(20)] public string No { get; set; } = "";
                public decimal CreditLimit { get; set; }
            }
            """;
        await using (var v1 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.renames", v1Code))))
            await pg.Synchronizer(v1).SynchronizeAsync();

        const string v2Code = """
            public class Client : TableEntity
            {
                [Key, MaxLength(20)] public string No { get; set; } = "";
                public decimal CreditLimit { get; set; }
            }
            """;
        await using (var v2 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.renames", v2Code))))
        {
            var error = await Assert.ThrowsAsync<DestructiveSchemaChangeException>(() => pg.Synchronizer(v2).SynchronizeAsync());
            var change = Assert.Single(error.Changes);
            Assert.Equal("acme_renames.customer", change.Object);
            Assert.Contains("[Table(\"customer\")]", change.Description);
        }

        const string v3Code = """
            public class Customer : TableEntity
            {
                [Key, MaxLength(20)] public string No { get; set; } = "";
                public decimal CreditLine { get; set; }
            }
            """;
        await using var v3 = pg.CreateContext(MetadataCompiler.Compile(DynamicAssembly.Compile("acme.renames", v3Code)));
        var columnError = await Assert.ThrowsAsync<DestructiveSchemaChangeException>(() => pg.Synchronizer(v3).SynchronizeAsync());
        var column = Assert.Single(columnError.Changes);
        Assert.Equal("acme_renames.customer.credit_limit", column.Object);
        Assert.Contains("[Field(\"credit_limit\")]", column.Description);
    }

    [Fact]
    public async Task Two_extensions_can_have_a_table_with_the_same_name()
    {
        pg.SkipIfUnavailable();
        var a = DynamicAssembly.Compile("ext.a", "[Table(\"customer\")] public class Customer : TableEntity { [Field(\"name\")] public string Name { get; set; } = \"\"; }", "ExtA");
        var b = DynamicAssembly.Compile("ext.b", "namespace Other { [Table(\"customer\")] public class OtherCustomer : TableEntity { [Field(\"email\")] public string Email { get; set; } = \"\"; } }", "ExtB");
        await using var context = pg.CreateContext(MetadataCompiler.Compile(a, b));
        var report = await pg.Synchronizer(context).SynchronizeAsync();
        Assert.Contains(report.Statements, s => s.Contains("CREATE TABLE ext_a.customer"));
        Assert.Contains(report.Statements, s => s.Contains("CREATE TABLE ext_b.customer"));
    }

    private async Task<List<(string Name, string Type)>> ColumnsAsync(string schema, string table)
    {
        await using var connection = new NpgsqlConnection(pg.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            select a.attname, format_type(a.atttypid, a.atttypmod) from pg_attribute a
            join pg_class c on c.oid = a.attrelid join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = @s and c.relname = @t and a.attnum > 0 and not a.attisdropped order by a.attnum
            """, connection);
        cmd.Parameters.AddWithValue("s", schema);
        cmd.Parameters.AddWithValue("t", table);
        var result = new List<(string, string)>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result.Add((reader.GetString(0), reader.GetString(1)));
        return result;
    }
}
