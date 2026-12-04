using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Campos JSON (punto 1): <c>JsonDocument</c> en una columna <c>jsonb</c>, filtrado y ordenado por <c>Campo/clave</c> (<c>DF0113</c>).</summary>
public class JsonFieldTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("document")] public class Document : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Field("values")] public System.Text.Json.JsonDocument Values { get; set; } = System.Text.Json.JsonDocument.Parse("{}");
            [Field("extra")] public System.Text.Json.JsonDocument? Extra { get; set; }
        }
        """;

    [Fact]
    public void A_JsonDocument_property_is_a_json_field()
    {
        var table = MetadataCompiler.Compile(DynamicAssembly.Compile("t.json1", Source)).Tables.Single(t => t.Name == "document");
        Assert.True(table.Field("Values").IsJson);
        Assert.True(table.Field("Values").IsRequired);
        Assert.False(table.Field("Extra").IsRequired);
        Assert.Equal(DotFoundry.Pages.FieldControl.Textarea, FieldControls.Default(table.Field("Values")));
    }

    [Theory]
    [InlineData("[Key, Field(\"doc\")] public System.Text.Json.JsonDocument Doc { get; set; } = null!;")]
    [InlineData("[Unique, Field(\"doc\")] public System.Text.Json.JsonDocument? Doc { get; set; }")]
    public void A_json_field_cannot_be_a_key_or_unique_WK0113(string property)
    {
        var assembly = DynamicAssembly.Compile("t.json2", $$"""[Table("thing")] public class Thing : TableEntity { {{property}} }""");
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors, e => e.Code == MetadataErrorCodes.InvalidJsonField);
    }

    [Fact]
    public async Task Json_fields_are_jsonb_and_filter_and_sort_by_a_key_path()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.json3", Source));
        var table = model.Tables.Single(t => t.Name == "document");
        await using (var context = pg.CreateContext(model))
        {
            var report = await pg.Synchronizer(context).SynchronizeAsync();
            Assert.Contains(report.Statements, s => s.Contains("values jsonb NOT NULL"));
            Assert.Empty((await pg.Synchronizer(context).SynchronizeAsync()).Statements);
        }

        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        await service.SaveAsync(table, Row(table, "D1", """{"department": "SALES", "amount": 1200, "address": {"city": "Oslo"}}"""), null);
        await service.SaveAsync(table, Row(table, "D2", """{"department": "HR", "amount": 300, "address": {"city": "Bergen"}}"""), null);
        await service.SaveAsync(table, Row(table, "D3", """{"amount": 50}"""), null);

        async Task<string[]> Nos(params ListFilter[] filters)
            => [.. (await service.ListAsync(table, new ListQuery { Filters = filters })).Items.Select(e => (string)table.Field("No").GetValue(e)!)];

        Assert.Equal(["D1"], await Nos(new ListFilter("Values/department", ListOperator.Equals, "sales")));
        Assert.Equal(["D1", "D2"], await Nos(ListFilter.Of("Values/department", "SA*|HR")));
        Assert.Equal(["D2"], await Nos(ListFilter.Of("Values/address/city", "Berg*")));
        // Una clave que la fila no tiene es null: «vacío» la encuentra.
        Assert.Equal(["D3"], await Nos(ListFilter.Of("Values/department", "''")));
        var sorted = await service.ListAsync(table, new ListQuery { Sort = [new ListSort("Values/address/city", Descending: false)] });
        Assert.Equal(["D2", "D1", "D3"], sorted.Items.Select(e => (string)table.Field("No").GetValue(e)!));

        // El documento entero vuelve tal cual y se puede cambiar.
        var d2 = (await service.ListAsync(table, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "D2")] })).Items.Single();
        var found = (await service.FindAsync(table, d2.SystemId))!;
        Assert.Equal(300, ((JsonDocument)table.Field("Values").GetValue(found.Entity)!).RootElement.GetProperty("amount").GetInt32());
        table.Field("Values").SetValue(found.Entity, JsonDocument.Parse("""{"department": "SALES"}"""));
        await service.SaveAsync(table, found.Entity, found.Version);
        Assert.Equal(["D1", "D2"], await Nos(new ListFilter("Values/department", ListOperator.Equals, "SALES")));

        // En el código, Npgsql traduce también un número: d.Values.RootElement.GetProperty("amount").GetDecimal() > 1000.
        await using (var context = pg.CreateContext(model))
        {
            var e = System.Linq.Expressions.Expression.Parameter(table.ClrType, "d");
            var amount = System.Linq.Expressions.Expression.Call(
                System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Property(e, "Values"), "RootElement"),
                    typeof(JsonElement).GetMethod(nameof(JsonElement.GetProperty), [typeof(string)])!, System.Linq.Expressions.Expression.Constant("amount")),
                typeof(JsonElement).GetMethod(nameof(JsonElement.GetDecimal))!);
            var predicate = System.Linq.Expressions.Expression.Lambda(System.Linq.Expressions.Expression.GreaterThan(amount, System.Linq.Expressions.Expression.Constant(1000m)), e);
            var source = context.Query(table);
            var filtered = source.Provider.CreateQuery(System.Linq.Expressions.Expression.Call(typeof(Queryable), nameof(Queryable.Where), [table.ClrType], source.Expression, System.Linq.Expressions.Expression.Quote(predicate)));
            Assert.Equal(["D1"], (await TableQuery.ToListAsync(filtered)).Select(r => (string)table.Field("No").GetValue(r)!));
        }

        await Assert.ThrowsAsync<ListQueryException>(() => Nos(new ListFilter("Values", ListOperator.Equals, "x")));
        await Assert.ThrowsAsync<ListQueryException>(() => Nos(new ListFilter("No/x", ListOperator.Equals, "x")));
    }

    [Fact]
    public async Task A_required_json_column_added_to_a_table_with_rows_starts_as_an_empty_object()
    {
        pg.SkipIfUnavailable();
        var before = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.json5", """
            [Table("document")] public class Document : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            """));
        await using (var context = pg.CreateContext(before))
        {
            await pg.Synchronizer(context).SynchronizeAsync();
            var row = (TableEntity)Activator.CreateInstance(before.Tables.Single().ClrType)!;
            before.Tables.Single().Field("No").SetValue(row, "OLD");
            context.Add(row);
            await context.SaveChangesAsync();
        }
        var after = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.json5", Source));
        await using (var context = pg.CreateContext(after))
        {
            await pg.Synchronizer(context).SynchronizeAsync();
            var table = after.Tables.Single(t => t.Name == "document");
            var old = (await new TableService(new Factory(pg, after), TimeProvider.System).ListAsync(table, new ListQuery())).Items.Single();
            Assert.Equal("{}", ((JsonDocument)table.Field("Values").GetValue(old)!).RootElement.GetRawText());
            Assert.Null(table.Field("Extra").GetValue(old));
        }
    }

    [Fact]
    public void In_memory_rows_filter_by_a_key_path_too()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.json4", Source));
        var table = model.Tables.Single(t => t.Name == "document");
        var rows = new[] { Row(table, "A", """{"k": "x"}"""), Row(table, "B", """{"k": 5}"""), Row(table, "C", "{}") };
        var typed = typeof(Enumerable).GetMethod(nameof(Enumerable.Cast))!.MakeGenericMethod(table.ClrType).Invoke(null, [rows])!;
        var source = Queryable.AsQueryable((System.Collections.IEnumerable)typed);
        var result = TableQuery.Where(source, table, [ListFilter.Of("Values/k", "x|5")], DateTimeOffset.UtcNow).Cast<TableEntity>().Select(e => (string)table.Field("No").GetValue(e)!);
        Assert.Equal(["A", "B"], result);
    }

    private static TableEntity Row(TableMetadata table, string no, string json)
    {
        var row = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        table.Field("No").SetValue(row, no);
        table.Field("Values").SetValue(row, JsonDocument.Parse(json));
        return row;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
