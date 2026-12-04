using System.Reflection;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Campos computed (03/12/2026, punto 2.1 del repaso): <c>Sql</c> en la misma consulta (orden, filtro y consultas del código),
/// <c>Value</c>/<c>ValueAsync</c>/<c>Batch</c> en memoria después de leer, <c>CalcFieldsAsync</c>, los operadores asíncronos
/// del SDK y los errores DF0150–DF0156.
/// </summary>
public class ComputedFieldsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Source = """
        namespace Comp;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using DotFoundry.Linq;

        [Table("order_line"), Caption("Order line")]
        public class OrderLine : TableEntity
        {
            [Key, MaxLength(10), Field("order_no")] public string OrderNo { get; set; } = "";
            [Key, Field("line_no")] public int LineNo { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
        }

        [Table("sales_order"), Caption("Sales order")]
        public class SalesOrder : TableEntity, IComputedFields<SalesOrder>
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [Field("quantity")] public decimal Quantity { get; set; }
            [Field("unit_price")] public decimal UnitPrice { get; set; }

            [Field("lines_total"), FlowField(FlowMethod.Sum, typeof(OrderLine), nameof(OrderLine.Amount))]
            [FlowFilter(nameof(OrderLine.OrderNo), Field = nameof(No))]
            public decimal LinesTotal { get; set; }

            [Computed] public decimal Total { get; private set; }
            [Computed] public decimal GrandTotal { get; private set; }
            [Computed] public string Label { get; private set; } = "";
            [Computed] public int LineCount { get; private set; }
            [Computed] public decimal Share { get; private set; }

            public static void Computed(ComputedBuilder<SalesOrder> c)
            {
                c.Field(x => x.Total).Sql(x => x.Quantity * x.UnitPrice);
                c.Field(x => x.GrandTotal).Sql(x => x.Total + x.LinesTotal);
                c.Field(x => x.Label).Value(x => x.No + ":" + x.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                c.Field(x => x.LineCount).ValueAsync(async (x, context) => await context.Data.Query<OrderLine>().CountAsync(l => l.OrderNo == x.No));
                c.Field(x => x.Share).Batch(async (rows, context) =>
                {
                    if (rows.Any(r => r.No == "BOOM")) throw new PlatformException("Boom.");
                    var all = await context.Data.Query<SalesOrder>().SumAsync(o => o.Quantity);
                    return rows.ToDictionary(r => r, r => all == 0 ? 0 : r.Quantity / all);
                });
            }
        }

        public static class Probe
        {
            public static async Task<List<string>> Big(IDataContext data)
                => await data.Query<SalesOrder>().Where(o => o.GrandTotal > 25).OrderByDescending(o => o.Total).Select(o => o.No).ToListAsync();

            public static async Task<int> ByLabel(IDataContext data) => await data.Query<SalesOrder>().CountAsync(o => o.Label == "x");

            public static async Task<string> Calc(IDataContext data, string no)
            {
                var order = await data.Query<SalesOrder>().FirstAsync(o => o.No == no);
                var before = order.GrandTotal + "/" + order.LineCount;
                await data.CalcFieldsAsync(order);
                var all = await data.Query<SalesOrder>().OrderBy(o => o.No).ToListAsync();
                await data.CalcFieldsAsync(all, o => o.Total);
                return before + " " + order.GrandTotal + "/" + order.LineCount + "/" + order.Label + " " + string.Join(",", all.Select(o => o.Total + ":" + o.GrandTotal));
            }
        }
        """;

    private static readonly Assembly Package = DynamicAssembly.Compile("t.comp", Source, "Comp");
    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static TableMetadata Orders => Model.Tables.Single(t => t.Name == "sales_order");
    private static TableMetadata Lines => Model.Tables.Single(t => t.Name == "order_line");

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void The_model_knows_which_computed_fields_are_sql_and_which_run_in_memory()
    {
        var total = Orders.Field("Total");
        Assert.Equal("total", total.Name);
        Assert.True(total.IsSqlCalculated);
        Assert.False(total.IsStored);
        Assert.True(total.IsCalculated);
        Assert.False(total.IsRequired);
        Assert.Equal(["LinesTotal", "Total", "GrandTotal"], Orders.FlowFields.Select(f => f.Property.Name));
        Assert.Equal(["Label", "LineCount", "Share"], Orders.MemoryComputedFields.Select(f => f.Property.Name));
        Assert.All(Orders.MemoryComputedFields, f => Assert.True(f.IsInMemory));
        Assert.Equal(["Total", "LinesTotal"], Orders.Field("GrandTotal").Computed!.Dependencies.Select(f => f.Property.Name));
        Assert.Equal([Lines], Orders.Field("GrandTotal").CalculationSources());
        Assert.DoesNotContain(Orders.StoredFields, f => f.IsComputed);
    }

    [Theory]
    [InlineData("[Computed] public int A { get; private set; }", "", MetadataErrorCodes.MissingComputedDefinition)]
    [InlineData("[Computed] public int A { get; private set; }", "c.Field(x => x.A);", MetadataErrorCodes.MissingComputedDefinition)]
    [InlineData("[Field(\"b\")] public int B { get; set; }", "c.Field(x => x.B).Value(x => 1);", MetadataErrorCodes.MissingComputedDefinition)]
    [InlineData("[Computed] public int A { get; private set; }", "c.Field(x => x.A).Value(x => 1); c.Field(x => x.A).Value(x => 2);", MetadataErrorCodes.InvalidComputedField)]
    [InlineData("[Computed] public int A { get; private set; }", "var a = c.Field(x => x.A); a.Value(x => 1); a.Sql(x => 2);", MetadataErrorCodes.InvalidComputedField)]
    [InlineData("[Computed, FlowField(FlowMethod.Count, typeof(T))] public int A { get; private set; }", "c.Field(x => x.A).Value(x => 1);", MetadataErrorCodes.InvalidComputedField)]
    [InlineData("[Computed] public int A { get; private set; } [Computed] public int B { get; private set; }", "c.Field(x => x.A).Value(x => 1); c.Field(x => x.B).Sql(x => x.A + 1);", MetadataErrorCodes.ComputedNotAllowedHere)]
    [InlineData("[Computed] public int A { get; private set; } [Computed] public int B { get; private set; }", "c.Field(x => x.A).Sql(x => x.B + 1); c.Field(x => x.B).Sql(x => x.A + 1);", MetadataErrorCodes.ComputedCycle)]
    [InlineData("[Computed] public int A { get; private set; }", "throw new System.InvalidOperationException(\"no\");", MetadataErrorCodes.MissingComputedDefinition)]
    public void Wrong_definitions_are_reported(string members, string definitions, string code)
    {
        var source = $$"""
            [Table("t")] public class T : TableEntity, IComputedFields<T>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                {{members}}
                public static void Computed(ComputedBuilder<T> c) { {{definitions}} }
            }
            """;
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.compbad", source))).Errors;
        Assert.Contains(errors, e => e.Code == code);
    }

    [Fact]
    public void Wrong_types_and_places_are_reported()
    {
        var other = """
            [Table("u")] public class U : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Table("t")] public class T : TableEntity, IComputedFields<U>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [Computed] public int A { get; private set; }
                public static void Computed(ComputedBuilder<U> c) { }
            }
            """;
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.compty", other))).Errors,
            e => e.Code == MetadataErrorCodes.InvalidComputedFieldsType);

        var virtualSql = """
            [Table("v", Type = TableType.Virtual)] public class V : TableEntity, IComputedFields<V>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [Computed] public int A { get; private set; }
                public static void Computed(ComputedBuilder<V> c) => c.Field(x => x.A).Sql(x => x.No.Length);
            }
            """;
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.compvi", virtualSql))).Errors,
            e => e.Code == MetadataErrorCodes.ComputedNotAllowedHere);

        var total = """
            [Table("t")] public class T : TableEntity, IComputedFields<T>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [Computed] public int A { get; private set; }
                public static void Computed(ComputedBuilder<T> c) => c.Field(x => x.A).Value(x => 1);
            }
            [Page] public class L : ListPage<T> { protected override void Build(ListBuilder<T> l) { l.Column(x => x.No); l.Column(x => x.A).Total(); } }
            """;
        Assert.Contains(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.comptot", total))).Errors,
            e => e.Code == MetadataErrorCodes.MemoryComputedInQuery);
    }

    [Fact]
    public void An_sql_expression_that_cannot_be_translated_is_DF0152()
    {
        var source = """
            [Table("t")] public class T : TableEntity, IComputedFields<T>
            {
                [Key, Field("no")] public string No { get; set; } = "";
                [Computed] public string A { get; private set; } = "";
                [Computed] public decimal B { get; private set; }
                public static string Shout(string text) => text.ToUpperInvariant() + "!";
                public static void Computed(ComputedBuilder<T> c)
                {
                    c.Field(x => x.A).Sql(x => Shout(x.No));
                    c.Field(x => x.B).Sql(x => x.No.Length * 2m);
                }
            }
            """;
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.compsql", source));
        var errors = ComputedChecks.Check(model, _ => true);
        var error = Assert.Single(errors, e => e.Contains("T.A"));
        Assert.DoesNotContain(errors, e => e.Contains("T.B") && Fail(e));
        Assert.StartsWith("DF0152", error);
        Assert.Contains("T.A", error);
    }

    private static bool Fail(string message) => throw new Xunit.Sdk.XunitException(message);

    private async Task SeedAsync()
    {
        await using var db = pg.CreateContext(Model);
        await db.Database.ExecuteSqlRawAsync("delete from t_comp.order_line; delete from t_comp.sales_order");
        void Order(string no, decimal quantity, decimal price)
        {
            var row = EntityTools.New(Orders);
            Orders.Field("No").SetValue(row, no);
            Orders.Field("Quantity").SetValue(row, quantity);
            Orders.Field("UnitPrice").SetValue(row, price);
            db.Add(row);
        }
        void Line(string order, int no, decimal amount)
        {
            var row = EntityTools.New(Lines);
            Lines.Field("OrderNo").SetValue(row, order);
            Lines.Field("LineNo").SetValue(row, no);
            Lines.Field("Amount").SetValue(row, amount);
            db.Add(row);
        }
        Order("A", 2, 10);
        Order("B", 1, 5);
        Order("C", 3, 4);
        Line("A", 1, 7);
        Line("A", 2, 3);
        Line("B", 1, 30);
        await db.SaveChangesAsync();
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }

    [Fact]
    public async Task A_list_brings_sql_fields_in_the_query_and_memory_fields_afterwards_and_sorts_and_filters_by_sql_ones()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        var page = await tables.ListAsync(Orders, new ListQuery { Sort = [new ListSort("GrandTotal", Descending: true)] });
        Assert.Empty(page.Warnings);
        string Row(TableEntity r) => string.Join("|", new[] { "No", "Total", "GrandTotal", "Label", "LineCount" }.Select(f => Orders.Field(f).GetValue(r) is decimal d ? d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(Orders.Field(f).GetValue(r), System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(["B|5|35|B:5.00|1", "A|20|30|A:20.00|2", "C|12|12|C:12.00|0"], page.Items.Select(Row));
        Assert.Equal([0.167m, 0.333m, 0.5m], page.Items.Select(r => Math.Round((decimal)Orders.Field("Share").GetValue(r)!, 3)));

        var filtered = await tables.ListAsync(Orders, new ListQuery { Filters = [new ListFilter("Total", ListOperator.GreaterThan, 10m)] });
        Assert.Equal(["A", "C"], filtered.Items.Select(r => (string)Orders.Field("No").GetValue(r)!).Order());

        var error = await Assert.ThrowsAsync<ListQueryException>(() => tables.ListAsync(Orders, new ListQuery { Sort = [new ListSort("Label")] }));
        Assert.Contains("DF0154", error.Message);

        var one = await tables.FindAsync(Orders, page.Items[1].SystemId);
        Assert.Equal("A:20.00", Orders.Field("Label").GetValue(one!.Entity));
        Assert.Equal(2, Orders.Field("LineCount").GetValue(one.Entity));
    }

    [Fact]
    public async Task A_failing_memory_field_stays_empty_and_comes_back_as_a_warning()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        await using (var db = pg.CreateContext(Model))
        {
            var row = EntityTools.New(Orders);
            Orders.Field("No").SetValue(row, "BOOM");
            Orders.Field("Quantity").SetValue(row, 1m);
            db.Add(row);
            await db.SaveChangesAsync();
        }
        var tables = new TableService(new Factory(pg, Model), TimeProvider.System);
        var page = await tables.ListAsync(Orders, new ListQuery());
        var warning = Assert.Single(page.Warnings);
        Assert.Contains("Boom.", warning);
        Assert.All(page.Items, r => Assert.Equal(0m, Orders.Field("Share").GetValue(r)));
        // Lo demás sí se calcula.
        Assert.Contains(page.Items, r => (int)Orders.Field("LineCount").GetValue(r)! == 2);
    }

    [Fact]
    public async Task Code_queries_translate_sql_fields_reject_memory_ones_and_CalcFieldsAsync_fills_both()
    {
        pg.SkipIfUnavailable();
        await SeedAsync();
        var probe = Package.GetType("Comp.Probe")!;
        await using var db = pg.CreateContext(Model);
        var big = await (Task<List<string>>)probe.GetMethod("Big")!.Invoke(null, [db.Data])!;
        Assert.Equal(["A", "B"], big);

        var error = await Assert.ThrowsAsync<PlatformException>(() => (Task<int>)probe.GetMethod("ByLabel")!.Invoke(null, [db.Data])!);
        Assert.Contains("DF0154", error.Message);

        var calc = await (Task<string>)probe.GetMethod("Calc")!.Invoke(null, [db.Data, "A"])!;
        // La consulta rastrea: la fila A de la segunda lectura es la misma que ya se calculó entera.
        Assert.Equal("0/0 30/2/A:20.00 20:30,5:0,12:0", calc);
    }
}
