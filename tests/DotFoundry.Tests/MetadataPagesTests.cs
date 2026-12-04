using Acme.Customers;
using Fabrikam.Vehicles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Punto 5.4 del repaso: las tablas, los campos y las páginas del modelo como tablas virtuales.</summary>
public class MetadataPagesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void Field_types_use_the_Business_Central_names()
    {
        Assert.Equal("Text", MetadataInformationService.TypeName(typeof(string)));
        Assert.Equal("Decimal", MetadataInformationService.TypeName(typeof(decimal?)));
        Assert.Equal("Date", MetadataInformationService.TypeName(typeof(DateOnly)));
        Assert.Equal("Enum (FuelType)", MetadataInformationService.TypeName(typeof(FuelType?)));
        Assert.Equal("JSON", MetadataInformationService.TypeName(typeof(System.Text.Json.JsonDocument)));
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
            services.AddTableSource<FieldInformation, FieldInformationSource>();
            services.AddTableSource<PageInformation, PageInformationSource>();
        }, typeof(Customer).Assembly, typeof(Vehicle).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, PostgresFixture.Company);
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var model = session.ServiceProvider.GetRequiredService<IMetadataModelProvider>().Current;

        async Task<List<T>> Rows<T>() where T : DotFoundry.Tables.TableEntity
            => [.. (await tables.ListAsync(model.Table(typeof(T)), ListQuery.All)).Items.Cast<T>()];

        // Tablas: la de clientes con sus filas estimadas y la compañera de Fabrikam como extensión de tabla.
        var info = await Rows<TableInformation>();
        var customer = info.Single(t => t.TableName == "acme_customers.customer");
        Assert.Equal(TableInformationKind.Normal, customer.Kind);
        Assert.True(customer.PerCompany);
        Assert.NotNull(customer.SizeKb);
        var fleet = info.Single(t => t.TableName == "fabrikam_vehicles.customer");
        Assert.Equal(TableInformationKind.TableExtension, fleet.Kind);
        Assert.Contains(info, t => t.TableName == "dotfoundry.table_information" && t.Kind == TableInformationKind.Virtual);

        // Campos: los de la extensión de tabla salen en la tabla base, con su clave Clase.Propiedad y su extensión.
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

        // Páginas: la ficha de clientes dice qué extensión de página la modifica.
        var pages = await Rows<PageInformation>();
        var card = pages.Single(p => p.PageName == typeof(CustomerCard).FullName);
        Assert.Equal("acme_customers.customer", card.TableName);
        Assert.Contains("Fabrikam Vehicles (CustomerCardFleet)", card.ExtendedBy);

        // Contar de verdad, por empresa.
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
}
