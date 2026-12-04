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
/// Consultas declarativas (03/12/2026, punto 3.5 del repaso): uniones, agrupación y totales en una sola sentencia SQL, campos de
/// filtro antes de agrupar, filtros sobre totales, orden y Top, el id estable de cada fila, la lista sobre una consulta, solo
/// lectura y los errores DF0270–DF0278.
/// </summary>
public class QueryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Source = """
        namespace Q;
        using System.Collections.Generic;

        [Table("customer"), Caption("Customer")]
        public class Customer : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("blocked")] public bool Blocked { get; set; }
        }

        [Table("region", DataPerCompany = false)]
        public class Region : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
        }

        [Table("sales_invoice"), Caption("Sales invoice")]
        public class SalesInvoice : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(10), Field("customer_no"), TableRelation(typeof(Customer))] public string CustomerNo { get; set; } = "";
            [Field("posting_date")] public DateOnly PostingDate { get; set; }
            [Field("posted_at")] public DateTimeOffset? PostedAt { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
        }

        public class CustomerSalesRow : QueryRow
        {
            public string CustomerNo { get; set; } = "";
            public string CustomerName { get; set; } = "";
            public int Year { get; set; }
            public decimal Amount { get; set; }
            public int Invoices { get; set; }
            public DateOnly? PostingDateFilter { get; set; }
        }

        [Query("customer_sales")]
        public class CustomerSales : QueryDefinition<CustomerSalesRow>
        {
            protected override void Build(QueryBuilder<CustomerSalesRow> q)
            {
                var customer = q.From<Customer>().Where(c => c.Blocked, "No");
                var invoice = customer.Join<SalesInvoice>(QueryJoin.Inner).On(i => i.CustomerNo, c => c.No);
                q.Group(r => r.CustomerNo, customer, c => c.No);
                q.Group(r => r.CustomerName, customer, c => c.Name);
                q.Group(r => r.Year, invoice, i => i.PostingDate, DatePart.Year);
                q.Sum(r => r.Amount, invoice, i => i.Amount);
                q.Count(r => r.Invoices, invoice);
                q.FilterField(r => r.PostingDateFilter, invoice, i => i.PostingDate);
                q.OrderBy(r => r.CustomerNo).OrderBy(r => r.Year);
            }
        }

        public class CustomerTotalRow : QueryRow
        {
            public string CustomerNo { get; set; } = "";
            public decimal Amount { get; set; }
            public int Invoices { get; set; }
            public DateOnly? LastDate { get; set; }
        }

        [Query("customer_total")]
        public class CustomerTotals : QueryDefinition<CustomerTotalRow>
        {
            protected override void Build(QueryBuilder<CustomerTotalRow> q)
            {
                var customer = q.From<Customer>();
                var invoice = customer.Join<SalesInvoice>(QueryJoin.Left).On(i => i.CustomerNo, c => c.No);
                q.Group(r => r.CustomerNo, customer, c => c.No);
                q.Sum(r => r.Amount, invoice, i => i.Amount);
                q.Count(r => r.Invoices, invoice);
                q.Max(r => r.LastDate, invoice, i => i.PostingDate);
            }
        }

        public class TopCustomerRow : QueryRow
        {
            public string CustomerNo { get; set; } = "";
            public decimal Amount { get; set; }
        }

        [Query("top_customer")]
        public class TopCustomers : QueryDefinition<TopCustomerRow>
        {
            protected override void Build(QueryBuilder<TopCustomerRow> q)
            {
                var invoice = q.From<SalesInvoice>();
                q.Group(r => r.CustomerNo, invoice, i => i.CustomerNo);
                q.Sum(r => r.Amount, invoice, i => i.Amount);
                q.Where(r => r.Amount, ">100");
                q.OrderBy(r => r.Amount, descending: true).Top(1);
            }
        }

        public class CustomerRegionRow : QueryRow
        {
            public string CustomerNo { get; set; } = "";
            public string RegionCode { get; set; } = "";
        }

        [Query("customer_region")]
        public class CustomerRegions : QueryDefinition<CustomerRegionRow>
        {
            protected override void Build(QueryBuilder<CustomerRegionRow> q)
            {
                var customer = q.From<Customer>();
                var region = customer.Join<Region>(QueryJoin.Cross);
                q.Group(r => r.CustomerNo, customer, c => c.No);
                q.Group(r => r.RegionCode, region, r => r.Code);
            }
        }

        public class MonthlyRow : QueryRow
        {
            public int? Year { get; set; }
            public int? Month { get; set; }
            public decimal Amount { get; set; }
            public long Invoices { get; set; }
        }

        [Query("monthly_sales")]
        public class MonthlySales : QueryDefinition<MonthlyRow>
        {
            protected override void Build(QueryBuilder<MonthlyRow> q)
            {
                var invoice = q.From<SalesInvoice>().Where(i => i.PostedAt, "<>''");
                q.Group(r => r.Year, invoice, i => i.PostedAt, DatePart.Year);
                q.Group(r => r.Month, invoice, i => i.PostedAt, DatePart.Month);
                q.Sum(r => r.Amount, invoice, i => i.Amount);
                q.Count(r => r.Invoices);
            }
        }

        public class CustomerSalesList : ListPage<CustomerSalesRow>
        {
            protected override void Build(ListBuilder<CustomerSalesRow> list)
            {
                list.Column(r => r.CustomerNo);
                list.Column(r => r.Amount);
                list.DrillDown<SalesInvoiceList, SalesInvoice>().Link(i => i.CustomerNo, r => r.CustomerNo);
            }
        }

        public class SalesInvoiceList : ListPage<SalesInvoice>
        {
            protected override void Build(ListBuilder<SalesInvoice> list) => list.Column(i => i.CustomerNo);
        }

        [Page, ApiPage(Publisher = "acme", Group = "sales", EntityName = "customerSale", EntitySetName = "customerSales")]
        public class CustomerSalesApi : ApiPage<CustomerSalesRow>
        {
            protected override void Build(ApiBuilder<CustomerSalesRow> api)
            {
                api.Field(r => r.CustomerNo);
                api.Field(r => r.Amount);
            }
        }
        """;

    private static readonly Assembly Package = DynamicAssembly.Compile("t.qry", Source, "Qry");
    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static TableMetadata Table(string name) => Model.Tables.Single(t => t.Name == name);

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
        await context.Database.ExecuteSqlRawAsync("delete from t_qry.sales_invoice; delete from t_qry.customer; delete from t_qry.region");
        Add(context, "customer", ("No", "C1"), ("Name", "Ana"));
        Add(context, "customer", ("No", "C2"), ("Name", "Bea"));
        Add(context, "customer", ("No", "C3"), ("Name", "Blocked"), ("Blocked", true));
        Add(context, "customer", ("No", "C4"), ("Name", "No sales"));
        Add(context, "region", ("Code", "N"));
        Add(context, "region", ("Code", "S"));
        Invoice(context, "C1", new DateOnly(2025, 5, 1), 10m, new DateTimeOffset(2025, 5, 1, 10, 0, 0, TimeSpan.Zero));
        Invoice(context, "C1", new DateOnly(2026, 1, 15), 100m, new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero));
        Invoice(context, "C1", new DateOnly(2026, 2, 3), 50m, new DateTimeOffset(2026, 2, 3, 10, 0, 0, TimeSpan.Zero));
        Invoice(context, "C2", new DateOnly(2026, 2, 10), 70m, null);
        Invoice(context, "C3", new DateOnly(2026, 3, 1), 999m, new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        await context.SaveChangesAsync();
        // Otra empresa: una consulta no la ve.
        await using var other = pg.CreateContext(Model, company: "Other");
        Add(other, "customer", ("No", "C1"), ("Name", "Other Ana"));
        Invoice(other, "C1", new DateOnly(2026, 1, 1), 5000m, null);
        await other.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static void Add(PlatformDbContext context, string table, params (string Field, object? Value)[] values)
    {
        var row = EntityTools.New(Table(table));
        foreach (var (field, value) in values) Table(table).Field(field).SetValue(row, value);
        context.Add(row);
    }

    private static void Invoice(PlatformDbContext context, string customer, DateOnly date, decimal amount, DateTimeOffset? postedAt)
        => Add(context, "sales_invoice", ("CustomerNo", customer), ("PostingDate", date), ("Amount", amount), ("PostedAt", postedAt));

    private static object? V(TableEntity row, string field) => row.GetType().GetProperty(field)!.GetValue(row);

    private async Task<List<TableEntity>> RowsAsync(string query, FlowScope? scope = null)
    {
        await using var context = pg.CreateContext(Model);
        var rows = scope is null ? context.Query(Table(query)) : context.Query(Table(query), scope);
        return await TableQuery.OrderBy(rows, Table(query), []).Cast<TableEntity>().ToListAsync();
    }

    [Fact]
    public void Compiles_the_query_as_a_read_only_table()
    {
        var sales = Table("customer_sales");
        Assert.True(sales.IsQuery);
        Assert.False(sales.IsStored);
        Assert.Equal(["SystemId"], sales.PrimaryKey.Select(f => f.Property.Name));
        Assert.True(sales.Field("PostingDateFilter").IsFlowFilter);
        Assert.Equal(2, sales.Query!.DataItems.Count);
        Assert.True(sales.Query.IsGrouped);
        Assert.Equal([Table("customer"), Table("sales_invoice")], sales.Query.Sources);
        Assert.True(Table("customer_total").Query!.DataItems[1].Optional);
        // La página API de una consulta solo lee.
        var api = Model.Pages.Single(p => p.ClrType.Name == "CustomerSalesApi").Api!;
        Assert.False(api.InsertAllowed || api.ModifyAllowed || api.DeleteAllowed || api.WebhooksAllowed);
        var list = Model.Pages.Single(p => p.ClrType.Name == "CustomerSalesList");
        Assert.Equal("SalesInvoiceList", list.Layout.DrillDown!.Page.Name);
    }

    [Fact]
    public async Task Inner_join_groups_and_adds_up_in_one_statement()
    {
        if (!pg.IsAvailable) return;
        await using (var context = pg.CreateContext(Model))
        {
            var sql = context.Query(Table("customer_sales")).ToQueryString();
            Assert.Contains("GROUP BY", sql);
            Assert.Contains("JOIN", sql);
            Assert.Contains("md5", sql);
        }
        var rows = await RowsAsync("customer_sales");
        // C3 está bloqueado (filtro fijo), C4 no tiene facturas (unión interna); la otra empresa no cuenta.
        Assert.Equal(["C1|2025|10|1", "C1|2026|150|2", "C2|2026|70|1"],
            rows.Select(r => $"{V(r, "CustomerNo")}|{V(r, "Year")}|{V(r, "Amount"):0.##}|{V(r, "Invoices")}"));
        Assert.Equal("Ana", V(rows[0], "CustomerName"));
    }

    [Fact]
    public async Task Left_join_keeps_rows_without_partner()
    {
        if (!pg.IsAvailable) return;
        var rows = await RowsAsync("customer_total");
        Assert.Equal(["C1|160|3|2026-02-03", "C2|70|1|2026-02-10", "C3|999|1|2026-03-01", "C4|0|0|"],
            rows.Select(r => $"{V(r, "CustomerNo")}|{V(r, "Amount"):0.##}|{V(r, "Invoices")}|{V(r, "LastDate"):yyyy-MM-dd}"));
    }

    [Fact]
    public async Task Cross_join_pairs_every_row()
    {
        if (!pg.IsAvailable) return;
        var rows = await RowsAsync("customer_region");
        Assert.Equal(8, rows.Count);
        Assert.Equal(8, rows.Select(r => r.SystemId).Distinct().Count());
    }

    [Fact]
    public async Task Date_parts_group_a_DateTimeOffset_by_year_and_month()
    {
        if (!pg.IsAvailable) return;
        var rows = await RowsAsync("monthly_sales");
        Assert.Equal(["2025-5:10:1", "2026-1:100:1", "2026-2:50:1", "2026-3:999:1"],
            rows.Select(r => $"{V(r, "Year")}-{V(r, "Month")}:{V(r, "Amount"):0.##}:{V(r, "Invoices")}"));
    }

    [Fact]
    public async Task Filter_field_filters_before_grouping_and_having_after()
    {
        if (!pg.IsAvailable) return;
        var table = Table("customer_sales");
        var scope = FlowScope.From(table, [ListFilter.Of("PostingDateFilter", "2026-02-01..2026-12-31")], DateTimeOffset.UtcNow);
        var rows = await RowsAsync("customer_sales", scope);
        Assert.Equal(["C1:50:1", "C2:70:1"], rows.Select(r => $"{V(r, "CustomerNo")}:{V(r, "Amount"):0.##}:{V(r, "Invoices")}"));

        // HAVING Amount > 100 y Top 1 por importe: C3 (999).
        var top = await RowsAsync("top_customer");
        Assert.Equal(["C3:999"], top.Select(r => $"{V(r, "CustomerNo")}:{V(r, "Amount"):0.##}"));
    }

    [Fact]
    public async Task The_list_filters_sorts_pages_and_counts_over_totals()
    {
        if (!pg.IsAvailable) return;
        var service = new TableService(new Factory(pg, Model), TimeProvider.System);
        var table = Table("customer_sales");
        var page = await service.ListAsync(table, new ListQuery
        {
            Filters = [ListFilter.Of("Amount", ">20"), ListFilter.Of("PostingDateFilter", "2026-01-01..2026-12-31")],
            Sort = [new ListSort("Amount", Descending: true)],
            Take = 1,
        });
        Assert.Equal(2, page.Total);
        Assert.Equal("C1", V(Assert.Single(page.Items), "CustomerNo"));
        Assert.Equal(150m, V(page.Items[0], "Amount"));
        Assert.Equal(3, await service.CountAsync(table, []));

        // El id es estable entre lecturas y la fila se encuentra por él.
        var again = await service.ListAsync(table, new ListQuery
        {
            Filters = [ListFilter.Of("Amount", ">20"), ListFilter.Of("PostingDateFilter", "2026-01-01..2026-12-31")],
            Sort = [new ListSort("Amount", Descending: true)],
            Take = 1,
        });
        Assert.Equal(page.Items[0].SystemId, again.Items[0].SystemId);
        var found = await service.FindAsync(table, page.Items[0].SystemId);
        Assert.Equal("C1", V(found!.Entity, "CustomerNo"));

        // Totales de la barra sobre la consulta.
        var totals = await service.TotalsAsync(table, new ListQuery(), [(table.Field("Amount"), DotFoundry.Pages.TotalKind.Sum)]);
        Assert.Equal(230m, totals[0]);
    }

    [Fact]
    public async Task A_widget_groups_over_a_query()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        var table = Table("customer_sales");
        var groups = await TableAggregates.GroupAsync(context.Query(table), table, table.Field("CustomerNo"), table.Field("Amount"));
        Assert.Equal(["C1:160", "C2:70"], groups.OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Sum:0.##}"));
    }

    [Fact]
    public async Task Code_reads_a_query_with_filters_and_cannot_write_it()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        var data = context.Data;
        var rowType = Package.GetType("Q.CustomerSalesRow")!;
        var method = typeof(QueryTests).GetMethod(nameof(ReadWithFilter), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(rowType);
        var amounts = await (Task<List<decimal>>)method.Invoke(null, [data])!;
        Assert.Equal([150m, 70m], amounts);

        var row = (TableEntity)Activator.CreateInstance(rowType)!;
        var error = Assert.Throws<PlatformException>(() => data.Add(row));
        Assert.Contains("DF0277", error.Message);

        var service = new TableService(new Factory(pg, Model), TimeProvider.System);
        Assert.False(service.Can(Table("customer_sales"), DotFoundry.Security.TablePermission.Insert));
        Assert.True(service.Can(Table("customer_sales"), DotFoundry.Security.TablePermission.Read));
        var save = await Assert.ThrowsAsync<PlatformException>(() => service.SaveAsync(Table("customer_sales"), row, null));
        Assert.Contains("DF0277", save.Message);
    }

    private static async Task<List<decimal>> ReadWithFilter<TRow>(IDataContext data) where TRow : DotFoundry.Queries.QueryRow
    {
        var r = System.Linq.Expressions.Expression.Parameter(typeof(TRow), "r");
        var field = System.Linq.Expressions.Expression.Lambda<Func<TRow, object?>>(
            System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Property(r, "PostingDateFilter"), typeof(object)), r);
        var rows = await data.Query<TRow>(f => f.Set(field, "2026-01-01..2026-12-31")).ToListAsync();
        return [.. rows.OrderBy(x => (string)V(x, "CustomerNo")!).Select(x => (decimal)V(x, "Amount")!)];
    }

    [Theory]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) => q.Group(r => r.No, q.From<C>(), c => c.No); }
        """, "DF0270")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { } }
        """, "DF0271")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); c.Join<I>(); q.Group(r => r.No, c, x => x.No); } }
        """, "DF0272")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; public decimal Amount { get; set; } public string Extra { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); q.Group(r => r.No, c, x => x.No); q.Sum(r => r.Amount, c, x => x.Amount); } }
        """, "DF0273")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; public decimal? Amount { get; set; } }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); var i = c.Join<I>(QueryJoin.Left).On(x => x.CustomerNo, x => x.No); q.Group(r => r.No, c, x => x.No); q.Min(r => r.Amount, i, x => x.Amount); q.Group(r => r.No, c, x => x.No); } }
        """, "DF0273")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>().Where(x => x.Amount, "abc"); q.Group(r => r.No, c, x => x.No); } }
        """, "DF0274")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); q.Group(r => r.No, c, x => x.No); q.Top(0); } }
        """, "DF0275")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); q.Group(r => r.No, c, x => x.No); } }
        public class RCard : CardPage<R> { protected override void Build(CardBuilder<R> card) { } }
        """, "DF0276")]
    [InlineData("""
        public class R : QueryRow { public string No { get; set; } = ""; }
        [Query("q1")] public class Q1 : QueryDefinition<R> { protected override void Build(QueryBuilder<R> q) { var c = q.From<C>(); q.Group(r => r.No, c, x => x.No); } }
        public class RList : ListPage<R> { protected override void Build(ListBuilder<R> list) { list.OpensCard<ICard>(r => r.No); list.DrillDown<IList, I>().Link(i => i.CustomerNo, r => r.No); } }
        public class IList : ListPage<I> { protected override void Build(ListBuilder<I> list) { } }
        public class ICard : CardPage<I> { protected override void Build(CardBuilder<I> card) { } }
        """, "DF0278")]
    public void Reports_invalid_queries(string code, string expected)
    {
        var source = $$"""
            namespace QE;
            [Table("c")] public class C : TableEntity { [Key, MaxLength(10), Field("no")] public string No { get; set; } = ""; [Field("amount")] public decimal Amount { get; set; } }
            [Table("i")] public class I : TableEntity { [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; } [MaxLength(10), Field("customer_no")] public string CustomerNo { get; set; } = ""; [Field("amount")] public decimal Amount { get; set; } }
            {{code}}
            """;
        Exception? error = null;
        try
        {
            var assembly = DynamicAssembly.Compile("t.qe" + Guid.NewGuid().ToString("N")[..6], source);
            MetadataCompiler.Compile(assembly);
        }
        catch (Exception e)
        {
            error = e;
        }
        Assert.NotNull(error);
        Assert.Contains(expected, error!.ToString());
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
