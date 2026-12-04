using System.Reflection;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Northwind.Crm;
using Northwind.Subscriptions;
using UglyToad.PdfPig;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Reporting;
using DotFoundry.Reports;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Reports;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Informes (13/11/2026): el compilador (DF0250–DF0256), la lectura del dataset y los motores de PDF y Excel.</summary>
public class ReportCompilerTests
{
    private static readonly MetadataModel Samples = MetadataCompiler.Compile(SampleExtensionsCompilerTests.Assemblies);

    private const string Tables = """
        [Table("rc_customer")] public class Customer : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("name")] public string Name { get; set; } = "";
            [Field("balance")] public decimal Balance { get; set; }
            [Media, Field("logo")] public Guid? Logo { get; set; }
        }
        [Table("rc_order")] public class Order : TableEntity
        {
            [Key, Field("no")] public int No { get; set; }
            [Field("customer_no")] public string CustomerNo { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
        }
        [Table("rc_other")] public class Other : TableEntity { [Key, Field("no")] public int No { get; set; } }
        """;

    private static IReadOnlyList<MetadataError> Errors(string code)
        => Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.rc", Tables + code))).Errors;

    [Fact]
    public void The_sample_reports_compile_with_their_dataset_and_page_placements()
    {
        Assert.Equal(["account-list", "sales-pipeline", "subscription-invoice"], Samples.Reports.Select(r => r.Name).Order());
        var pipeline = Samples.FindReport("sales-pipeline")!;
        Assert.Equal("Sales Pipeline", pipeline.SourceCaption);
        Assert.Equal(typeof(PipelineReportOptions), pipeline.Options!.ClrType);
        var opportunities = pipeline.FindItem(typeof(Opportunity))!;
        Assert.Equal(1, opportunities.Depth);
        Assert.True(opportunities.RequiredByParent);
        Assert.Equal([("AccountNo", "No")], opportunities.Link.Select(l => (l.Field.Key, l.ParentField.Key)));
        // El orden siempre termina en la clave, para leer por lotes sin repetir filas.
        Assert.Equal(["Stage", "No"], opportunities.OrderBy.Select(o => o.Field.Key));
        Assert.Equal("Days to close", opportunities.Columns[^1].Key);
        Assert.True(pipeline.HasRequest);

        var list = Samples.FindPage(typeof(AccountList).FullName!)!;
        Assert.Equal(["sales-pipeline", "account-list"], list.Reports.Select(r => r.Report.Name));
        var invoiceCard = Samples.FindPage(typeof(SubscriptionInvoiceCard).FullName!)!;
        Assert.True(invoiceCard.Reports.Single().Promoted);
        Assert.Equal("Print", invoiceCard.Reports.Single().Caption);
        Assert.Equal("printer", invoiceCard.Reports.Single().Icon);
        // Los conjuntos de permisos de las muestras dan sus informes.
        Assert.Contains(Samples.PermissionSets, s => s.Code == "NW-CRM" && s.Reports.Any(r => r.ClrType == typeof(SalesPipelineReport)));
    }

    [Fact]
    public void A_report_without_attribute_with_a_bad_name_or_a_repeated_name_is_WK0250()
    {
        var errors = Errors("""
            public class NoAttribute : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>(); }
            [Report("Bad Name")] public class BadName : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>(); }
            [Report("same")] public class One : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>(); }
            [Report("same")] public class Two : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Order>(); }
            [Report("throws")] public class Throws : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => throw new InvalidOperationException("boom"); }
            """);
        Assert.Equal(4, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidReport, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("boom"));
    }

    [Fact]
    public void A_dataset_with_a_missing_table_a_repeated_table_or_a_wrong_link_is_WK0251()
    {
        var errors = Errors("""
            public class NotATable : TableEntity { public int No { get; set; } }
            [Report("empty")] public class Empty : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) { } }
            [Report("missing")] public class Missing : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<NotATable>(); }
            [Report("twice")] public class Twice : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) { d.Item<Customer>(); d.Item<Customer>(); } }
            [Report("link")] public class Link : ReportDefinition
            {
                protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>().Item<Order>((c, o) => o.Amount > 0);
            }
            """);
        Assert.True(errors.Count >= 4, string.Join("\n", errors));
        Assert.Equal(4, errors.Count(e => e.Code == MetadataErrorCodes.InvalidReportDataItem));
    }

    [Fact]
    public void A_layout_that_does_not_match_the_dataset_is_WK0252()
    {
        var errors = Errors("""
            [Report("pdf")] public class PdfReport : ReportDefinition
            {
                protected override void Dataset(DatasetBuilder<NoReportOptions> d) { d.Item<Customer>(); d.Item<Other>(); }
                protected override void Pdf(PdfLayout<NoReportOptions> pdf) => pdf
                    .ForEach<Customer>(c => c.Table<Order>().Image(x => x.Logo))
                    .Table<Customer>(t => t.Column(x => x.Name, total: true));
            }
            [Report("excel")] public class ExcelReport : ReportDefinition
            {
                protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>();
                protected override void Excel(ExcelLayout<NoReportOptions> excel) => excel.Sheet<Customer>("a/b").Sheet<Order>("Orders");
            }
            """);
        Assert.Equal(4, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidReportLayout, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("Order"));
        Assert.Contains(errors, e => e.Message.Contains("a/b"));
    }

    [Fact]
    public void A_computed_column_with_a_repeated_name_or_a_type_that_is_not_a_value_is_WK0253()
    {
        var errors = Errors("""
            [Report("compute")] public class Compute : ReportDefinition
            {
                protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>()
                    .Compute("Name", c => 1)
                    .Compute("List", c => new System.Collections.Generic.List<int>())
                    .Compute("Twice", c => 1).Compute("Twice", c => 2);
            }
            """);
        Assert.Equal(3, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidReportCompute, e.Code));
    }

    [Fact]
    public void A_filter_order_or_column_that_is_not_a_field_is_WK0254()
    {
        var errors = Errors("""
            [Report("fields")] public class Fields : ReportDefinition
            {
                protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>()
                    .RequestFilters(c => c.Logo)
                    .OrderBy(c => c.Name.Length)
                    .Columns(c => c.No, c => c.SystemModifiedBy);
            }
            """);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidReportField, e.Code));
    }

    [Fact]
    public void Options_that_are_not_a_virtual_table_are_WK0255()
    {
        var errors = Errors("""
            [Report("options")] public class WithOptions : ReportDefinition<Order>
            {
                protected override void Dataset(DatasetBuilder<Order> d) => d.Item<Customer>();
            }
            """);
        Assert.Equal(MetadataErrorCodes.InvalidReportOptions, Assert.Single(errors).Code);
    }

    [Fact]
    public void A_report_on_a_page_of_another_table_is_WK0256()
    {
        var errors = Errors("""
            [Report("customers")] public class Customers : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>(); }
            [Page, PageReport(typeof(Customers))] public class OrderList : ListPage<Order> { protected override void Build(ListBuilder<Order> l) => l.Column(o => o.No); }
            [Page, PageReport(typeof(string))] public class CustomerList : ListPage<Customer> { protected override void Build(ListBuilder<Customer> l) => l.Column(o => o.No); }
            """);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidPageReport, e.Code));
    }

    [Fact]
    public void A_permission_set_grants_reports_by_type_or_all()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.rc", Tables + """
            [Report("customers")] public class Customers : ReportDefinition { protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>(); }
            [DotFoundry.Security.PermissionSet("ONE", "One")] public class One : DotFoundry.Security.PermissionSetDefinition
            { protected override void Build(DotFoundry.Security.PermissionSetBuilder p) => p.Report<Customers>(); }
            [DotFoundry.Security.PermissionSet("ALL", "All")] public class All : DotFoundry.Security.PermissionSetDefinition
            { protected override void Build(DotFoundry.Security.PermissionSetBuilder p) => p.AllReports(); }
            """));
        Assert.Equal(["Customers"], model.PermissionSets.Single(s => s.Code == "ONE").Reports.Select(r => r.ClrType.Name));
        Assert.Equal(["Customers"], model.PermissionSets.Single(s => s.Code == "ALL").Reports.Select(r => r.ClrType.Name));
    }
}

/// <summary>La ejecución de informes contra PostgreSQL: lectura por lotes, filtros, opciones, permisos y los dos motores.</summary>
public class ReportRunnerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Assembly Extension = DynamicAssembly.Compile("t.reports", """
        public enum Status { Open, Closed }
        [Table("rr_customer")] public class Customer : TableEntity
        {
            [Key, System.ComponentModel.DataAnnotations.MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Field("name")] public string Name { get; set; } = "";
            [Field("city")] public string? City { get; set; }
        }
        [Table("rr_order")] public class Order : TableEntity
        {
            [Key, Field("no")] public int No { get; set; }
            [Field("customer_no")] public string CustomerNo { get; set; } = "";
            [Field("date")] public DateOnly Date { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
            [Field("status")] public Status Status { get; set; }
        }
        [Table("rr_options", Type = TableType.Virtual)] public class Options : TableEntity
        {
            [Field("min_amount")] public decimal MinAmount { get; set; }
        }
        [Report("orders"), Caption("Orders by Customer")] public class OrdersReport : ReportDefinition<Options>
        {
            protected override void Dataset(DatasetBuilder<Options> d)
            {
                var customers = d.Item<Customer>().RequestFilters(c => c.No, c => c.City).OrderBy(c => c.Name);
                customers.Item<Order>((c, o) => o.CustomerNo == c.No)
                    .Where((options, o) => o.Amount >= options.MinAmount)
                    .RequestFilters(o => o.Status)
                    .Columns(o => o.No, o => o.Date, o => o.Amount, o => o.Status)
                    .Compute("Double", o => o.Amount * 2)
                    .ComputeAsync("Customer name", async (scope, o) => { await System.Threading.Tasks.Task.Yield(); return scope.Parent<Customer>()!.Name; })
                    .RequiredByParent();
            }

            protected override void Pdf(PdfLayout<Options> pdf) => pdf
                .Title("Orders by Customer")
                .Text(s => $"From {s.Options.MinAmount:0}")
                .ForEach<Customer>(c => c
                    .Heading(x => $"{x.No} {x.Name}")
                    .Table<Order>(t => t.Column(o => o.No).Column(o => o.Amount, total: true).Column("Customer name").GroupBy(o => o.Status)));

            protected override void Excel(ExcelLayout<Options> excel) => excel
                .Sheet<Order>("Orders", s => s.WithParent<Customer>(c => c.Name).Column(o => o.No).Column(o => o.Date).Column(o => o.Amount).Column(o => o.Status).Column("Double").Totals());
        }
        [Report("plain")] public class PlainReport : ReportDefinition
        {
            protected override void Dataset(DatasetBuilder<NoReportOptions> d) => d.Item<Customer>().Item<Order>((c, o) => o.CustomerNo == c.No);
        }
        """);

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Extension);
    private static ReportMetadata Orders => Model.FindReport("orders")!;
    private static TableMetadata CustomerTable => Model.Tables.Single(t => t.ClrType.Name == "Customer");
    private static TableMetadata OrderTable => Model.Tables.Single(t => t.ClrType.Name == "Order");

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
        if (await context.Query(CustomerTable).Cast<TableEntity>().AnyAsync()) return;
        // Siete clientes (uno sin pedidos) con dos pedidos cada uno: más que los lotes de la prueba.
        for (var i = 1; i <= 7; i++)
        {
            context.Add(Entity(CustomerTable, ("No", $"C{i:00}"), ("Name", $"Customer {8 - i}"), ("City", i % 2 == 0 ? "Madrid" : "Lisboa")));
            if (i == 7) continue;
            context.Add(Entity(OrderTable, ("No", i * 10 + 1), ("CustomerNo", $"C{i:00}"), ("Date", new DateOnly(2026, 11, i)), ("Amount", 100m * i), ("Status", Enum.Parse(OrderTable.Field("Status").ClrType, "Open"))));
            context.Add(Entity(OrderTable, ("No", i * 10 + 2), ("CustomerNo", $"C{i:00}"), ("Date", new DateOnly(2026, 11, i)), ("Amount", 10m), ("Status", Enum.Parse(OrderTable.Field("Status").ClrType, "Closed"))));
        }
        await context.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableEntity Entity(TableMetadata table, params (string Field, object? Value)[] values)
    {
        var entity = (TableEntity)Activator.CreateInstance(table.ClrType)!;
        foreach (var (field, value) in values) table.Field(field).SetValue(entity, value);
        return entity;
    }

    private ReportRunner Runner(ReportLimits? limits = null, IPermissions? permissions = null)
    {
        var factory = new Factory(pg, Model);
        var clock = TimeProvider.System;
        return new ReportRunner(new MetadataModelProvider(Model), new TableService(factory, clock, permissions), new DevelopmentUser(), clock, factory,
            [new PdfReportRenderer(), new ExcelReportRenderer()], limits ?? new ReportLimits(), Runtime.Extensibility.ExtensionExecution.EmptyHost, permissions);
    }

    private static object OptionsWith(decimal min)
    {
        var options = (TableEntity)Activator.CreateInstance(Orders.Options!.ClrType)!;
        Orders.Options.Field("MinAmount").SetValue(options, min);
        return options;
    }

    [Fact]
    public async Task The_dataset_is_read_in_batches_linked_to_each_parent_with_computed_columns()
    {
        pg.SkipIfUnavailable();
        // Lotes de 2 filas y de 2 padres: el resultado tiene que ser el mismo que de una vez.
        var data = await Runner(new ReportLimits(BatchSize: 2) { ParentBatch = 2 }).ReadAsync(Orders, new ReportRequest { Options = OptionsWith(0) });
        var customers = data.RowsOf(Orders.Items[0]);
        // C07 no tiene pedidos y el nivel de pedidos es RequiredByParent: no sale. El orden es por nombre.
        Assert.Equal(["Customer 2", "Customer 3", "Customer 4", "Customer 5", "Customer 6", "Customer 7"], customers.Select(c => CustomerTable.Field("Name").GetValue(c.Entity)));
        var orders = Orders.Items[0].Children[0];
        Assert.All(customers, c => Assert.Equal(2, c.ChildrenOf(orders).Count));
        Assert.All(customers, c => Assert.All(c.ChildrenOf(orders), o => Assert.Equal(c.Entity, o.Parent!.Entity)));
        var first = customers[0].ChildrenOf(orders)[0];
        Assert.Equal(1200m, first.Value(orders.Columns.Single(c => c.Key == "Double")));
        Assert.Equal("Customer 2", first.Value(orders.Columns.Single(c => c.Key == "Customer name")));
        Assert.Equal(7 + 12, data.RowCount);   // los siete clientes leídos (también el que se quita después) y sus doce pedidos
    }

    [Fact]
    public async Task Options_and_request_filters_narrow_the_dataset()
    {
        pg.SkipIfUnavailable();
        var request = new ReportRequest
        {
            Options = OptionsWith(300),
            Filters = new Dictionary<Type, IReadOnlyDictionary<string, string>>
            {
                [CustomerTable.ClrType] = new Dictionary<string, string> { ["City"] = "Madrid" },
                [OrderTable.ClrType] = new Dictionary<string, string> { ["Status"] = "Open" },
            },
        };
        var data = await Runner().ReadAsync(Orders, request);
        // Madrid son los pares (C02, C04, C06); con importe de 300 o más quedan C04 (400) y C06 (600).
        Assert.Equal(["C06", "C04"], data.RowsOf(Orders.Items[0]).Select(c => CustomerTable.Field("No").GetValue(c.Entity)));
        Assert.Contains(data.AppliedFilters(), f => f.Contains("Madrid"));

        // Las filas concretas del primer nivel (la ficha o la selección desde la que se abrió).
        var c04 = data.RowsOf(Orders.Items[0]).Single(c => (string)CustomerTable.Field("No").GetValue(c.Entity)! == "C04").Entity.SystemId;
        var one = await Runner().ReadAsync(Orders, new ReportRequest { Options = OptionsWith(0), Records = [c04] });
        Assert.Single(one.RowsOf(Orders.Items[0]));
    }

    [Fact]
    public async Task Too_many_rows_stop_the_report_with_a_message()
    {
        pg.SkipIfUnavailable();
        var error = await Assert.ThrowsAsync<PlatformException>(() => Runner(new ReportLimits(MaxRows: 5, BatchSize: 2)).ReadAsync(Orders, new ReportRequest()));
        Assert.Contains("5", error.Message);
    }

    [Fact]
    public async Task Running_a_report_needs_its_permission_and_reading_its_tables()
    {
        pg.SkipIfUnavailable();
        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() => Runner(permissions: new NoReports()).RenderAsync(Orders, ReportFormat.Pdf, new ReportRequest()));
        Assert.Contains("Orders by Customer", denied.Message);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Runner(permissions: new DenyTables(OrderTable.ClrType)).RenderAsync(Orders, ReportFormat.Excel, new ReportRequest()));
    }

    [Fact]
    public async Task The_pdf_has_the_title_the_sections_the_groups_and_the_totals()
    {
        pg.SkipIfUnavailable();
        var output = await Runner().RenderAsync(Orders, ReportFormat.Pdf, new ReportRequest { Options = OptionsWith(0) });
        Assert.Equal("application/pdf", output.ContentType);
        Assert.EndsWith(".pdf", output.FileName);
        Assert.StartsWith("Orders by Customer", output.FileName);
        using var pdf = PdfDocument.Open(output.Content);
        var text = string.Join("\n", pdf.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        Assert.Contains("Orders by Customer", text);
        Assert.Contains("C06 Customer 2", text);
        Assert.Contains("Customer 7", text);
        Assert.DoesNotContain("C07", text);
        // Agrupado por estado, con el subtotal de cada grupo y el total de cada tabla.
        Assert.Contains("Status: Open", text);
        Assert.Contains("Total Closed", text);
        Assert.Contains("610.00", text.Replace(",", ""));   // 600 + 10, total de C06 (el formato de número depende de la cultura)
    }

    [Fact]
    public async Task The_default_pdf_and_excel_come_from_the_dataset()
    {
        pg.SkipIfUnavailable();
        var plain = Model.FindReport("plain")!;
        var pdf = await Runner().RenderAsync(plain, ReportFormat.Pdf, new ReportRequest());
        using (var document = PdfDocument.Open(pdf.Content))
        {
            var text = string.Join(" ", document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
            Assert.Contains("PlainReport", text);
            Assert.Contains("C07", text);   // sin RequiredByParent, el cliente sin pedidos sale
            Assert.Matches("Page 1 of \\d", text);   // el diseño por defecto numera las páginas
        }
        var excel = await Runner().RenderAsync(plain, ReportFormat.Excel, new ReportRequest());
        using var workbook = new XLWorkbook(new MemoryStream(excel.Content));
        Assert.Equal(2, workbook.Worksheets.Count);
        var orders = workbook.Worksheets.Worksheet(2);
        // La hoja de un nivel hijo empieza con la clave de su padre.
        Assert.Equal("Customer No", orders.Cell(1, 1).GetString());
        Assert.Equal(13, orders.LastRowUsed()!.RowNumber());
    }

    [Fact]
    public async Task The_excel_has_typed_cells_parent_columns_autofilter_and_subtotals()
    {
        pg.SkipIfUnavailable();
        var output = await Runner().RenderAsync(Orders, ReportFormat.Excel, new ReportRequest { Options = OptionsWith(0) });
        Assert.EndsWith(".xlsx", output.FileName);
        using var workbook = new XLWorkbook(new MemoryStream(output.Content));
        var sheet = workbook.Worksheet("Orders");
        Assert.Equal(["Customer Name", "No", "Date", "Amount", "Status", "Double"], Enumerable.Range(1, 6).Select(c => sheet.Cell(1, c).GetString()));
        Assert.Equal("Customer 2", sheet.Cell(2, 1).GetString());
        Assert.Equal(XLDataType.Number, sheet.Cell(2, 4).DataType);
        Assert.Equal(600m, (decimal)sheet.Cell(2, 4).GetDouble());
        Assert.Equal(XLDataType.DateTime, sheet.Cell(2, 3).DataType);
        Assert.Equal("Open", sheet.Cell(2, 5).GetString());
        Assert.NotNull(sheet.AutoFilter);
        Assert.Equal(1, sheet.SheetView.SplitRow);
        var totals = sheet.Cell(14, 4);
        Assert.Equal("SUBTOTAL(9,D2:D13)", totals.FormulaA1);
        Assert.Equal("Total", sheet.Cell(14, 1).GetString());
    }

    [Fact]
    public void The_request_survives_its_trip_through_the_inbox_as_json()
    {
        var request = new ReportRequest
        {
            Options = OptionsWith(250),
            Filters = new Dictionary<Type, IReadOnlyDictionary<string, string>> { [CustomerTable.ClrType] = new Dictionary<string, string> { ["City"] = "Madrid|Lisboa" } },
            Records = [Guid.NewGuid()],
        };
        var back = ReportRequestJson.Read(Orders, ReportRequestJson.Write(Orders, request));
        Assert.Equal(250m, Orders.Options!.Field("MinAmount").GetValue((TableEntity)back.Options!));
        Assert.Equal("Madrid|Lisboa", back.FiltersOf(CustomerTable.ClrType)["City"]);
        Assert.Equal(request.Records, back.Records);
    }

    private sealed class NoReports : IPermissions
    {
        public bool IsSuper => false;
        public bool Can(Type entityType, TablePermission permission) => true;
        public bool CanRun(Type pageType) => true;
        public bool CanRunReport(Type reportType) => false;
        public void Require(Type entityType, TablePermission permission) { }
        public void RequireRun(Type pageType) { }
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
