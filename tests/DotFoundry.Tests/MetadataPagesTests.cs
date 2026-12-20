using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Linq;
using DotFoundry.Tables;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>The model's tables, fields and pages as virtual tables.</summary>
public class MetadataPagesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void Field_types_use_the_Business_Central_names()
    {
        Assert.Equal("Text", MetadataTables.TypeName(typeof(string)));
        Assert.Equal("Decimal", MetadataTables.TypeName(typeof(decimal?)));
        Assert.Equal("Date", MetadataTables.TypeName(typeof(DateOnly)));
        Assert.Equal("Enum (FuelType)", MetadataTables.TypeName(typeof(FuelType?)));
        Assert.Equal("JSON", MetadataTables.TypeName(typeof(System.Text.Json.JsonDocument)));
    }

    [Fact]
    public async Task Tables_fields_and_pages_are_listed_with_their_extensions_and_rows_are_counted()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, services =>
        {
            services.AddScoped<TableSources>();
            services.AddScoped<MetadataInformationService>();
            services.AddTableSource<TableInformation, TableInformationSource>();
            services.AddTableSource<FieldInformation, MetadataTableSource<FieldInformation>>();
            services.AddTableSource<PageInformation, MetadataTableSource<PageInformation>>();
            services.AddTableSource<PageActionInformation, MetadataTableSource<PageActionInformation>>();
            services.AddTableSource<EnumValueInformation, MetadataTableSource<EnumValueInformation>>();
            services.AddTableSource<PermissionInformation, MetadataTableSource<PermissionInformation>>();
        }, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var model = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>().Current;

        async Task<List<T>> Rows<T>() where T : DotFoundry.Tables.TableEntity
            => [.. (await tables.ListAsync(model.Table(typeof(T)), ListQuery.All)).Items.Cast<T>()];

        // Tables: customers with their estimated rows, and Fabrikam's companion table as a table extension.
        var info = await Rows<TableInformation>();
        var customer = info.Single(t => t.TableName == "acme_customers.customer");
        Assert.Equal(TableInformationKind.Normal, customer.Kind);
        Assert.True(customer.PerCompany);
        Assert.NotNull(customer.SizeKb);
        var fleet = info.Single(t => t.TableName == "fabrikam_vehicles.customer");
        Assert.Equal(TableInformationKind.TableExtension, fleet.Kind);
        Assert.Contains(info, t => t.TableName == "dotfoundry.table_information" && t.Kind == TableInformationKind.Virtual);

        // Fields: table extension fields appear on the base table, with their Class.Property key and their extension.
        var fields = await Rows<FieldInformation>();
        var discount = fields.Single(f => f.TableName == "acme_customers.customer" && f.FieldKey == "CustomerFleet.FleetDiscount");
        Assert.Equal("fleet_discount", discount.ColumnName);
        Assert.Equal("Decimal", discount.DataType);
        Assert.Equal("Fabrikam Vehicles", discount.ExtensionName);
        var no = fields.Single(f => f.TableName == "acme_customers.customer" && f.FieldKey == "No");
        Assert.True(no.IsKey);
        Assert.NotNull(no.Length);
        Assert.Contains(fields, f => f.TableName == "fabrikam_vehicles.vehicle" && f.Relation == "acme_customers.customer");
        Assert.Contains(fields, f => f.FieldClass == FieldInformationClass.FlowField && f.ColumnName == "");

        // Pages: the customer card says which page extension modifies it.
        var pages = await Rows<PageInformation>();
        var card = pages.Single(p => p.PageName == typeof(CustomerCard).FullName);
        Assert.Equal("acme_customers.customer", card.TableName);
        Assert.Contains("Fabrikam Vehicles (CustomerCardFleet)", card.ExtendedBy);

        // Page actions, including those a page extension adds.
        var actions = await Rows<PageActionInformation>();
        Assert.Contains(actions, a => a.PageName == typeof(TableInformationList).FullName && a.ActionName == "Fields" && a.Area == DotFoundry.Pages.ActionArea.Navigation);
        Assert.Contains(actions, a => a.PageName == typeof(CustomerCard).FullName && a.FromPageExtension && a.ExtensionName == "Fabrikam Vehicles");

        // Enum values: Fabrikam's addition to Acme's extensible enum, with the extension that adds it.
        var values = await Rows<EnumValueInformation>();
        var review = values.Single(v => v.EnumName == typeof(CustomerStatus).FullName && v.Ordinal == 50000);
        Assert.Equal("FleetReview", review.ValueName);
        Assert.Equal("Fabrikam Vehicles", review.ExtensionName);

        // Permissions of a set declared in code.
        var permissions = await Rows<PermissionInformation>();
        Assert.Contains(permissions, p => p.SetCode == "FLEET" && p.ObjectKind == PermissionObjectKind.Table && p.ObjectName == "acme_customers.customer" && p.ObjectCaption == "Customer" && p.Read && !p.Modify);
        Assert.Contains(permissions, p => p.SetCode == "FLEET" && p.ObjectKind == PermissionObjectKind.Page && p.ObjectName == typeof(CustomerCard).FullName && p.ObjectCaption == model.Pages.Single(m => m.ClrType == typeof(CustomerCard)).Caption && p.ObjectCaption.Length > 0);

        // Actual count, per company.
        var metadata = session.ServiceProvider.GetRequiredService<MetadataInformationService>();
        var customers = model.Table(typeof(Customer));
        var row = DotFoundry.Runtime.EntityTools.New(customers);
        customers.Field("No").Property.SetValue(row, "MP001");
        customers.Field("Name").Property.SetValue(row, "Metadata");
        await tables.SaveAsync(customers, row, null);
        var counts = await metadata.CountAsync("acme_customers.customer", CancellationToken.None);
        Assert.Contains(counts, c => c.Company == PostgresFixture.Company && c.Records >= 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.CountAsync("dotfoundry.table_information", CancellationToken.None));
    }

    [Fact]
    public async Task Extension_code_queries_the_metadata_tables_in_memory()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var factory = session.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<PlatformDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        IDataContext data = db.Data;

        var extensions = await data.Query<ExtensionInformation>().ToListAsync();
        var fabrikam = extensions.Single(e => e.ExtensionName == "Fabrikam Vehicles");
        Assert.Contains("acme.customers", fabrikam.Dependencies);
        Assert.True(fabrikam.TableCount > 0);
        Assert.Equal(EnumInformationKind.Extensible, (await data.Query<EnumInformation>().FirstAsync(e => e.EnumName == typeof(CustomerStatus).FullName)).Kind);
        Assert.Contains(await data.Query<QueryInformation>().ToListAsync(), q => q.ExtensionName == "Acme Customers" && q.Sources.Contains("acme_customers.customer"));
        Assert.Contains(await data.Query<PermissionSetInformation>().ToListAsync(), s => s.Code == "PAGE INSPECTION" && s.TableCount == 11);
        Assert.Equal(0, await data.Query<TableInformation>().Where(t => t.TableName == "acme_customers.customer").Select(t => t.Records ?? 0).FirstAsync());

        // Any other virtual table is read through its source only.
        var error = Assert.Throws<PlatformException>(() => data.Query<PlatformTimeZone>());
        Assert.Contains("DF0490", error.Message);
    }
}
