using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Secondary keys (<c>[Index]</c>, <c>[Unique]</c>, <c>DF0110</c>): PostgreSQL indexes and per-company uniqueness.
/// </summary>
public class IndexTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Documents = """
        [Table("document"), Index(nameof(Kind), nameof(Date))]
        public class Document : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Unique, MaxLength(40), Field("external_id")] public string ExternalId { get; set; } = "";
            [MaxLength(20), Field("kind")] public string Kind { get; set; } = "";
            [Field("date")] public DateOnly Date { get; set; }
        }
        """;

    [Fact]
    public void Index_and_unique_become_table_indexes()
    {
        var table = MetadataCompiler.Compile(DynamicAssembly.Compile("t.ix1", Documents)).Tables.Single(t => t.Name == "document");
        Assert.Equal(2, table.Indexes.Count);
        var plain = table.Indexes.Single(i => !i.Unique);
        Assert.Equal("ix_document_kind_date", plain.Name);
        Assert.Equal(["Kind", "Date"], plain.Fields.Select(f => f.Property.Name));
        var unique = table.Indexes.Single(i => i.Unique);
        Assert.Equal("ux_document_external_id", unique.Name);
    }

    [Theory]
    [InlineData("[Index]", "without fields")]
    [InlineData("[Index(\"Missing\")]", "names 'Missing'")]
    [InlineData("[Index(nameof(Total))]", "names 'Total'")]
    [InlineData("[Index(nameof(Kind), nameof(Kind))]", "twice")]
    [InlineData("[Index(nameof(Kind)), Index(nameof(Kind), Unique = true)]", "twice")]
    public void Wrong_indexes_are_DF0110(string attribute, string message)
    {
        var assembly = DynamicAssembly.Compile("t.ix2", $$"""
            [Table("line")] public class Line : TableEntity, IComputedFields<Line> { [Key, Field("no")] public int No { get; set; } [Computed] public int Total { get; private set; } public static void Computed(ComputedBuilder<Line> c) => c.Field(x => x.Total).Count<Order>(); }
            {{attribute}}
            [Table("order")] public class Order : TableEntity, IComputedFields<Order>
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(20), Field("kind")] public string Kind { get; set; } = "";
                [Computed] public int Total { get; private set; }
                public static void Computed(ComputedBuilder<Order> c) => c.Field(x => x.Total).Count<Line>();
            }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.First(e => e.Code == MetadataErrorCodes.InvalidIndex);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void Long_index_names_fit_postgres()
    {
        var name = MetadataCompiler.IndexName("ux", new string('t', 40), new string('c', 40));
        Assert.Equal(63, name.Length);
        Assert.NotEqual(name, MetadataCompiler.IndexName("ux", new string('t', 40), new string('c', 39) + "d"));
    }

    [Fact]
    public async Task Unique_fields_are_unique_per_company_and_ignore_empty_text()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ix3", Documents));
        var table = model.Tables.Single(t => t.Name == "document");
        await using (var context = pg.CreateContext(model))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("CREATE UNIQUE INDEX ux_document_external_id") && s.Contains("company_name, external_id") && s.Contains("WHERE \"external_id\" <> ''"));
            Assert.Contains(report.Statements, s => s.Contains("CREATE INDEX ix_document_kind_date"));
            Assert.Empty((await pg.Synchronizer(context).SynchronizeAsync()).Statements);
        }

        var service = new TableService(new Factory(pg, model, "Main"), TimeProvider.System);
        await service.SaveAsync(table, Row(table, "D1", "E1"), null);
        // Empty does not count: two rows without an external identifier coexist.
        await service.SaveAsync(table, Row(table, "D2", ""), null);
        await service.SaveAsync(table, Row(table, "D3", ""), null);
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(table, Row(table, "D4", "E1"), null));
        Assert.Equal("ExternalId", error.FieldName);
        Assert.Contains("'E1'", error.Message);
        // In another company the same value is free.
        await new TableService(new Factory(pg, model, "Other"), TimeProvider.System).SaveAsync(table, Row(table, "D1", "E1"), null);
    }

    [Fact]
    public async Task Removing_an_index_drops_it()
    {
        pg.SkipIfUnavailable();
        var before = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ix4", Documents));
        await using (var context = pg.CreateContext(before))
            await pg.Synchronizer(context).SynchronizeAsync();
        var after = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.ix4", Documents.Replace(", Index(nameof(Kind), nameof(Date))", "").Replace("[Unique, ", "[")));
        await using (var context = pg.CreateContext(after))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("DROP INDEX") && s.Contains("ux_document_external_id"));
            Assert.Contains(report.Statements, s => s.Contains("DROP INDEX") && s.Contains("ix_document_kind_date"));
        }
    }

    private static TableEntity Row(TableMetadata table, string no, string externalId)
    {
        var row = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        table.Field("No").SetValue(row, no);
        table.Field("ExternalId").SetValue(row, externalId);
        return row;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model, string company) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, company: company);
    }
}
