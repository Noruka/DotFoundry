using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Totals under a list (<c>Total()</c>, <c>ShowCount()</c>, <c>DF0320</c>): calculated in SQL over all rows matching
/// the filters (including a FlowField filter), and over a selection.
/// </summary>
public class ListTotalsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("customer")] public class Customer : TableEntity, IComputedFields<Customer>
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("sales"), Computed] public decimal Sales { get; private set; }
            public static void Computed(ComputedBuilder<Customer> c) => c.Field(x => x.Sales).Sum<SalesLine>(l => l.Amount, (x, l) => l.CustomerNo == x.No);
        }

        [Table("sales_line")] public class SalesLine : TableEntity
        {
            [Key, AutoIncrement, Field("line_no")] public int LineNo { get; set; }
            [MaxLength(20), Field("customer_no")] public string CustomerNo { get; set; } = "";
            [Field("quantity")] public int Quantity { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
            [Field("discount")] public double? Discount { get; set; }
        }

        [Page] public class SalesLines : ListPartPage<SalesLine>
        {
            protected override void Build(ListBuilder<SalesLine> list)
            {
                list.Column(l => l.CustomerNo);
                list.Column(l => l.Quantity).Total();
                list.Column(l => l.Amount).Total().Format("N2");
                list.Column(l => l.Discount).Total(TotalKind.Max);
                list.ShowCount();
            }
        }

        [Page] public class Customers : ListPage<Customer>
        {
            protected override void Build(ListBuilder<Customer> list) { list.Column(c => c.No); list.Column(c => c.Sales).Total(TotalKind.Average); }
        }
        """;

    [Fact]
    public void Totals_and_count_are_in_the_page_layout()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.totals", Source));
        var lines = model.Pages.Single(p => p.Name.EndsWith("SalesLines"));
        Assert.True(lines.Layout.ShowCount);
        Assert.Equal([null, TotalKind.Sum, TotalKind.Sum, TotalKind.Max], lines.Layout.Columns.Select(c => c.Total));
    }

    [Theory]
    [InlineData("list.Column(l => l.CustomerNo).Total();", "which is not a number")]
    [InlineData("list.FilterField(l => l.Amount).Total();", "which is not a list column")]
    public void A_wrong_total_on_a_list_is_DF0320(string declaration, string message)
    {
        var assembly = DynamicAssembly.Compile("t.totals.bad", Source + $$"""
            [Page] public class Bad : ListPage<SalesLine> { protected override void Build(ListBuilder<SalesLine> list) { list.Column(l => l.Quantity); {{declaration}} } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidTotal, error.Code);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void A_total_on_a_card_is_DF0320()
    {
        var assembly = DynamicAssembly.Compile("t.totals.card", Source + """
            [Page] public class Card : CardPage<SalesLine> { protected override void Build(CardBuilder<SalesLine> card) => card.Group("General", g => g.Field(l => l.Amount).Total()); }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidTotal, error.Code);
    }

    [Fact]
    public async Task Totals_are_calculated_in_sql_over_the_filter_and_the_selection()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.totalsdb", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var customer = model.Tables.Single(t => t.Name == "customer");
        var line = model.Tables.Single(t => t.Name == "sales_line");

        await service.SaveAsync(customer, Row(customer, ("No", "C1")), null);
        await service.SaveAsync(customer, Row(customer, ("No", "C2")), null);
        var saved = new List<Guid>();
        foreach (var (no, quantity, amount, discount) in new[] { ("C1", 2, 10.5m, (double?)5), ("C1", 3, 20m, null), ("C2", 1, 100m, 15d) })
            saved.Add((await service.SaveAsync(line, Row(line, ("CustomerNo", no), ("Quantity", quantity), ("Amount", amount), ("Discount", discount)), null)).Entity.SystemId);

        var totals = new[] { (line.Field("Quantity"), TotalKind.Sum), (line.Field("Amount"), TotalKind.Sum), (line.Field("Discount"), TotalKind.Max), (line.Field("Amount"), TotalKind.Average), (line.Field("Quantity"), TotalKind.Min) };
        Assert.Equal([6m, 130.5m, 15m, 43.5m, 1m], await service.TotalsAsync(line, new ListQuery(), totals));

        // Over the list's filter, not only the loaded rows.
        var c1 = new ListQuery { Filters = [ListFilter.Of("CustomerNo", "C1")], Take = 1 };
        Assert.Equal([5m, 30.5m, 5m, 15.25m, 2m], await service.TotalsAsync(line, c1, totals));

        // No rows: the sum is 0 and the rest have no value.
        var none = new ListQuery { Filters = [ListFilter.Of("CustomerNo", "C9")] };
        Assert.Equal([0m, 0m, null, null, null], await service.TotalsAsync(line, none, totals));

        // The selected rows, within the filter.
        Assert.Equal([3m, 20m, null, 20m, 3m], await service.TotalsAsync(line, c1, totals, [saved[1], saved[2]]));

        // A FlowField is totaled too (the average of each customer's subquery).
        var sales = new[] { (customer.Field("Sales"), TotalKind.Average) };
        Assert.Equal([65.25m], await service.TotalsAsync(customer, new ListQuery(), sales));
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).SetValue(entity, value);
        return entity;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
