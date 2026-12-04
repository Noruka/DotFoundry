using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Buscador de las listas, drill-down de los campos calculados y lookup con la lista completa (03/12/2026, puntos 4.1–4.3
/// del repaso) sobre Acme y Fabrikam: la búsqueda en texto, números, fechas, enumerados y campos de extensión, junto a los
/// filtros y en «borrar todas las que coinciden»; los filtros del drill-down; las listas por defecto y declaradas; y los
/// errores del compilador <c>DF0140</c>–<c>DF0142</c>.
/// </summary>
public class SearchDrillDownLookupTests(FleetTestEnvironment env) : IClassFixture<FleetTestEnvironment>
{
    private static readonly string[] Fields = ["No", "Name", "CreditLimit", "CustomerSince", "Status", "CustomerFleet.FleetManager", "Balance"];

    private static async Task SeedAsync(TableService tables, TableMetadata customers)
    {
        if ((await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.StartsWith, "SR")] })).Items.Count > 0)
            return;
        var alpha = new Customer { No = "SR01", Name = "Alpha Traders", CreditLimit = 4321, CustomerSince = new DateOnly(2024, 3, 15) };
        alpha.Extension<CustomerFleet>().FleetManager = "Zelda Quinn";
        await tables.SaveAsync(customers, alpha, null);
        await tables.SaveAsync(customers, new Customer { No = "SR02", Name = "Beta Supplies", CreditLimit = 100, Status = CustomerStatus.OnHold }, null);
        await tables.SaveAsync(customers, new Customer { No = "SR03", Name = "Gamma alpha", CreditLimit = 200, Blocked = true }, null);
    }

    private static async Task<List<string>> SearchAsync(TableService tables, TableMetadata customers, string text, params ListFilter[] filters)
    {
        var page = await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.StartsWith, "SR"), .. filters, ListFilter.Search(Fields, text)] });
        return [.. page.Items.Cast<Customer>().Select(c => c.No).Order()];
    }

    [Fact]
    public async Task Search_finds_text_numbers_dates_enums_and_extension_fields_together_with_filters()
    {
        await using var session = env.Admin;
        var tables = session.Services.GetRequiredService<TableService>();
        var customers = session.Table<Customer>();
        await SeedAsync(tables, customers);

        // Texto: «contiene», sin distinguir mayúsculas, en cualquiera de los campos (con O).
        Assert.Equal(["SR01", "SR03"], await SearchAsync(tables, customers, "ALPHA"));
        // Número y fecha: igualdad, solo si el texto es de ese tipo.
        Assert.Equal(["SR01"], await SearchAsync(tables, customers, "4321"));
        Assert.Equal(["SR01"], await SearchAsync(tables, customers, "2024-03-15"));
        // Enumerado: por su caption.
        Assert.Equal(["SR02"], await SearchAsync(tables, customers, "hold"));
        // El campo que añade Fabrikam.
        Assert.Equal(["SR01"], await SearchAsync(tables, customers, "zelda"));
        // Con los filtros, Y.
        Assert.Equal(["SR03"], await SearchAsync(tables, customers, "alpha", new ListFilter("Blocked", ListOperator.IsTrue)));
        // Nada que coincida, nada; un calculado de la lista no se busca (Balance se ignora).
        Assert.Empty(await SearchAsync(tables, customers, "no such thing"));
        Assert.Equal(3, await tables.CountAsync(customers, [new ListFilter("No", ListOperator.StartsWith, "SR"), ListFilter.Search(Fields, " ")]));
    }

    [Fact]
    public async Task Deleting_every_matching_row_only_deletes_what_the_search_shows()
    {
        await using var session = env.Admin;
        var tables = session.Services.GetRequiredService<TableService>();
        var customers = session.Table<Customer>();
        await tables.SaveAsync(customers, new Customer { No = "SD01", Name = "Delete me" }, null);
        await tables.SaveAsync(customers, new Customer { No = "SD02", Name = "Keep me" }, null);

        ListFilter[] filters = [new ListFilter("No", ListOperator.StartsWith, "SD"), ListFilter.Search(["Name"], "delete")];
        Assert.Equal(1, await tables.CountAsync(customers, filters));
        Assert.Equal(1, await tables.DeleteAsync(customers, filters));
        var left = await tables.ListAsync(customers, new ListQuery { Filters = [new ListFilter("No", ListOperator.StartsWith, "SD")] });
        Assert.Equal(["SD02"], left.Items.Cast<Customer>().Select(c => c.No));
    }

    [Fact]
    public async Task Drill_down_filters_follow_the_calculation_and_open_the_rows_it_adds_up()
    {
        await using var session = env.Admin;
        var tables = session.Services.GetRequiredService<TableService>();
        var customers = session.Table<Customer>();
        var invoices = session.Table<SalesInvoice>();
        await tables.SaveAsync(customers, new Customer { No = "DD01", Name = "Drill" }, null);
        await tables.SaveAsync(invoices, new SalesInvoice { No = "DD-1", CustomerNo = "DD01", Amount = 100, Open = true }, null);
        await tables.SaveAsync(invoices, new SalesInvoice { No = "DD-2", CustomerNo = "DD01", Amount = 50, Open = false }, null);
        var customer = new Customer { No = "DD01" };

        // Field = No: el número del cliente; Const = true: solo las abiertas.
        var balance = FlowFields.DrillDownFilters(customers.Field("Balance"), customer)!;
        Assert.Equal([new ListFilter("CustomerNo", ListOperator.Equals, "DD01")], balance);
        var open = FlowFields.DrillDownFilters(customers.Field("OpenAmount"), customer)!;
        Assert.Contains(new ListFilter("Open", ListOperator.Equals, true), open);
        var rows = await tables.ListAsync(invoices, new ListQuery { Filters = open });
        Assert.Equal(["DD-1"], rows.Items.Cast<SalesInvoice>().Select(i => i.No));
        // Un campo guardado no tiene drill-down.
        Assert.Null(FlowFields.DrillDownFilters(customers.Field("Name"), customer));
    }

    [Fact]
    public void Drill_down_takes_the_filter_text_and_the_flow_filter_value()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.drill", Source));
        var parent = model.Tables.Single(t => t.ClrType.Name == "Parent");
        var row = (TableEntity)Activator.CreateInstance(parent.ClrType)!;
        parent.Field("No").SetValue(row, "P1");
        var total = parent.Field("Total");

        // Sin «Filter totals by», el FlowFilter no filtra (como el total).
        Assert.Equal([new ListFilter("ParentNo", ListOperator.Equals, "P1"), ListFilter.Of("Amount", "<>0")], FlowFields.DrillDownFilters(total, row)!);
        var scope = FlowScope.From(parent, [ListFilter.Of("DateFilter", "2026-01-01..2026-01-31")], DateTimeOffset.UtcNow);
        Assert.Contains(ListFilter.Of("Date", "2026-01-01..2026-01-31"), FlowFields.DrillDownFilters(total, row, scope)!);
        // Sin valor en la fila, «vacío» (una igualdad con null no filtraría).
        parent.Field("No").SetValue(row, null);
        Assert.Contains(new ListFilter("ParentNo", ListOperator.IsEmpty), FlowFields.DrillDownFilters(total, row)!);

        // Las listas: la declarada, o la primera de la tabla.
        var lines = model.Tables.Single(t => t.ClrType.Name == "Line");
        Assert.Equal("LineList", model.DrillDownPageFor(lines)!.ClrType.Name);
        Assert.Equal("LineLookup", model.LookupPageFor(lines)!.ClrType.Name);
        Assert.Equal("ParentList", model.LookupPageFor(parent)!.ClrType.Name);
        // SearchIn y Searchable(false) llegan a la disposición.
        Assert.Equal(["Name"], model.Pages.Single(p => p.ClrType.Name == "ParentList").Layout.SearchIn!.Select(p => p.Name));
        Assert.False(model.Pages.Single(p => p.ClrType.Name == "LineLookup").Layout.Searchable);
    }

    [Fact]
    public void The_samples_declare_their_drill_down_and_lookup_lists()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        Assert.Equal(typeof(SalesInvoiceList), model.DrillDownPageFor(model.Table(typeof(SalesInvoice)))!.ClrType);
        Assert.Equal(typeof(CustomerList), model.LookupPageFor(model.Table(typeof(Customer)))!.ClrType);
    }

    private const string Source = """
        [Table("parent")] public class Parent : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string? No { get; set; }
            [MaxLength(30), Field("name")] public string Name { get; set; } = "";
            [Field("date_filter"), FlowFilterField] public DateOnly? DateFilter { get; set; }
            [Field("total"), FlowField(FlowMethod.Sum, typeof(Line), nameof(Line.Amount))]
            [FlowFilter(nameof(Line.ParentNo), Field = nameof(No))]
            [FlowFilter(nameof(Line.Amount), Filter = "<>0")]
            [FlowFilter(nameof(Line.Date), Field = nameof(DateFilter))]
            public decimal Total { get; set; }
        }

        [Table("line", DrillDownPage = typeof(LineList), LookupPage = typeof(LineLookup))] public class Line : TableEntity
        {
            [Key, MaxLength(10), Field("no")] public string No { get; set; } = "";
            [MaxLength(10), Field("parent_no")] public string? ParentNo { get; set; }
            [Field("date")] public DateOnly Date { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
        }

        [Page] public class ParentList : ListPage<Parent> { protected override void Build(ListBuilder<Parent> list) { list.Column(p => p.No); list.SearchIn(p => p.Name); } }
        [Page] public class LineFirst : ListPage<Line> { protected override void Build(ListBuilder<Line> list) { list.Column(l => l.No); } }
        [Page] public class LineList : ListPage<Line> { protected override void Build(ListBuilder<Line> list) { list.Column(l => l.No); } }
        [Page] public class LineLookup : ListPage<Line> { protected override void Build(ListBuilder<Line> list) { list.Column(l => l.No); list.Searchable(false); } }
        """;

    [Theory]
    [InlineData("""
        [Page] public class AList : ListPage<A> { protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); list.SearchIn(a => a.Total); } }
        """, "DF0140", "cannot be searched")]
    [InlineData("""
        [Page] public class AList : ListPage<A> { protected override void Build(ListBuilder<A> list) { list.Column(a => a.No); } }
        [Page] public class BList : ListPage<B> { protected override void Build(ListBuilder<B> list) { list.Column(b => b.No); } }
        [Table("c", DrillDownPage = typeof(AList))] public class C : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        """, "DF0141", "DrillDownPage of table C")]
    [InlineData("""
        [Page] public class ACard : CardPage<A> { protected override void Build(CardBuilder<A> card) { card.Group("G", g => g.Field(a => a.No)); } }
        [Table("c", LookupPage = typeof(ACard))] public class C : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
        """, "DF0142", "LookupPage of table C")]
    public void Rejects_bad_search_fields_and_table_pages(string pages, string code, string message)
    {
        var source = """
            [Table("a")] public class A : TableEntity
            {
                [Key, MaxLength(5), Field("no")] public string No { get; set; } = "";
                [Field("total"), FlowField(FlowMethod.Count, typeof(B))] public int Total { get; set; }
            }
            [Table("b")] public class B : TableEntity { [Key, MaxLength(5), Field("no")] public string No { get; set; } = ""; }
            """ + pages;
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.searchbad", source)));
        Assert.Contains(error.Errors, e => e.Code == code && e.Message.Contains(message));
    }
}
