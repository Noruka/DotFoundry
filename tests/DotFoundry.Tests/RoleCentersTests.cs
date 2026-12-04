using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Role Centers: su compilación, los agregados de los widgets y el servicio de perfiles y disposiciones por usuario.</summary>
public class RoleCentersTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    // La extensión de sistema y la de ejemplo juntas, como en el host.
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(ExtensionCatalog).Assembly, typeof(Customer).Assembly);
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 10, 8, 0, 0, TimeSpan.Zero));
    private static readonly Guid Alice = Guid.NewGuid();
    private TableMetadata Customers => Model.Table(typeof(Customer));
    private Factory Db => new(pg, Model, Clock);
    private RoleCenterService Service => new(Db, new MetadataModelProvider(Model));

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model, time: Clock);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void Widgets_and_role_centers_compile_with_their_tables_and_default_layout()
    {
        var sales = Model.FindRoleCenter(typeof(SalesManagerRoleCenter).FullName!);
        Assert.NotNull(sales);
        Assert.Equal("Sales Manager", sales.Caption);
        Assert.Equal("SALES MANAGER", sales.Profile!.Code);
        Assert.True(sales.Profile.IsDefault);
        Assert.Equal(9, sales.Widgets.Count);

        // Colocación automática: cuatro indicadores de 3 columnas llenan la primera fila; el siguiente baja a la fila 4.
        var cues = sales.Widgets.Take(4).ToList();
        Assert.Equal([1, 4, 7, 10], cues.Select(w => w.Column));
        Assert.All(cues, w => Assert.Equal(1, w.Row));
        var list = sales.Widgets[4];
        Assert.Equal(typeof(LatestCustomersList), list.Widget.ClrType);
        Assert.Equal((1, 4, 5, 7), (list.Column, list.Row, list.ColumnSpan, list.RowSpan));

        var cue = Model.FindWidget(typeof(BlockedCustomersCue).FullName!);
        Assert.NotNull(cue);
        Assert.Equal(WidgetKind.Cue, cue.Kind);
        Assert.Same(Customers, cue.Table);
        var filter = Assert.Single(cue.Layout.Filters);
        Assert.Equal((nameof(Customer.Blocked), FilterOperator.IsTrue), (filter.Property.Name, filter.Operator));
        Assert.Equal(typeof(CustomerList), cue.Layout.OpensPageType);

        var links = Model.FindWidget(typeof(SalesLinks).FullName!)!;
        Assert.Null(links.Table);
        Assert.Equal(3, links.Layout.Links.Count);

        // La extensión de sistema aporta su propio Role Center; una posición fijada con At se respeta.
        var admin = Model.FindRoleCenter(typeof(AdministratorRoleCenter).FullName!)!;
        var chart = admin.Widgets.Single(w => w.Widget.ClrType == typeof(PackagesByStatusChart));
        Assert.Equal((6, 4), (chart.Column, chart.Row));
    }

    [Fact]
    public void A_widget_over_a_table_that_is_not_installed_is_an_error()
    {
        var assembly = DynamicAssembly.Compile("rc.bad", """
            [Table("thing")] public class Thing : TableEntity { [Field("name")] public string Name { get; set; } = ""; }
            public class Ghost : TableEntity { }
            [Caption("Ghosts")] public class GhostCue : CueWidget<Ghost> { protected override void Build(CueBuilder<Ghost> cue) { } }
            public class Home : RoleCenter { protected override void Build(RoleCenterBuilder rc) { rc.Widget<GhostCue>(); } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.TableWithoutId);
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.WidgetWithoutTable);
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.RoleCenterWithoutWidget);
    }

    [Fact]
    public async Task Widget_data_counts_sums_and_groups_in_sql()
    {
        pg.SkipIfUnavailable();
        var tables = new TableService(Db, Clock);
        for (var i = 1; i <= 6; i++)
            await tables.SaveAsync(Customers, new Customer { No = $"W{i:000}", Name = $"Widget {i}", CreditLimit = i * 100, Blocked = i % 3 == 0, Kind = (CustomerKind)(i % 2) }, null);
        var data = new WidgetDataService(Db, tables, Clock);

        Assert.Equal(6, await data.CueAsync(Model.FindWidget(typeof(CustomersCue).FullName!)!));
        Assert.Equal(2, await data.CueAsync(Model.FindWidget(typeof(BlockedCustomersCue).FullName!)!));
        Assert.Equal(2100, await data.CueAsync(Model.FindWidget(typeof(CreditLimitCue).FullName!)!));

        // Sin leer la tabla, el widget no se muestra ni calcula nada.
        var denied = new WidgetDataService(Db, new TableService(Db, Clock, new DenyTables(typeof(Customer))), Clock, new DenyTables(typeof(Customer)));
        Assert.False(denied.CanShow(Model.FindWidget(typeof(CustomersCue).FullName!)!));
        Assert.True(data.CanShow(Model.FindWidget(typeof(CustomersCue).FullName!)!));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => denied.CueAsync(Model.FindWidget(typeof(CustomersCue).FullName!)!));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => denied.ListAsync(Model.FindWidget(typeof(LatestCustomersList).FullName!)!));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => denied.ChartAsync(Model.FindWidget(typeof(CustomersByKindChart).FullName!)!));

        var byKind = await data.ChartAsync(Model.FindWidget(typeof(CustomersByKindChart).FullName!)!);
        Assert.Equal(2, byKind.Count);
        Assert.All(byKind, g => Assert.Equal(3, g.Value));
        var credit = await data.ChartAsync(Model.FindWidget(typeof(CreditByKindChart).FullName!)!);
        Assert.Equal([1200m, 900m], credit.Select(g => g.Value));
        Assert.Equal(CustomerKind.Company, credit[0].Key);

        var latest = await data.ListAsync(Model.FindWidget(typeof(LatestCustomersList).FullName!)!);
        Assert.Equal(6, latest.Count);

        // Los filtros del widget son los mismos con los que se abre la lista.
        var filters = WidgetDataService.Filters(Model.FindWidget(typeof(BlockedCustomersCue).FullName!)!.Layout);
        Assert.Equal(2, await tables.CountAsync(Customers, filters));
    }

    [Fact]
    public async Task Profiles_are_created_once_and_the_user_gets_the_default_or_the_assigned_one()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        var resolved = await service.ResolveAsync(Alice);
        Assert.False(resolved.IsAssigned);
        Assert.Equal("SALES MANAGER", resolved.Profile!.Code);
        Assert.Equal(typeof(SalesManagerRoleCenter), resolved.RoleCenter!.ClrType);

        var profiles = await service.ListProfilesAsync();
        Assert.Equal(["ADMINISTRATOR", "SALES MANAGER"], profiles.Select(p => p.Code).OrderBy(c => c));
        Assert.Single(profiles, p => p.IsDefault);

        // Volver a resolver no duplica ni toca lo que ya existe.
        await service.ResolveAsync(Guid.NewGuid());
        Assert.Equal(2, (await service.ListProfilesAsync()).Count);

        await service.SetUserProfileAsync(Alice, "ADMINISTRATOR");
        resolved = await service.ResolveAsync(Alice);
        Assert.True(resolved.IsAssigned);
        Assert.Equal(typeof(AdministratorRoleCenter), resolved.RoleCenter!.ClrType);

        await service.SetUserProfileAsync(Alice, null);
        Assert.False((await service.ResolveAsync(Alice)).IsAssigned);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetUserProfileAsync(Alice, "NOPE"));
    }

    [Fact]
    public async Task The_layout_is_saved_per_user_and_can_go_back_to_the_default()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        var roleCenter = Model.FindRoleCenter(typeof(SalesManagerRoleCenter).FullName!)!;
        var bob = Guid.NewGuid();

        var (widgets, custom) = await service.GetLayoutAsync(bob, roleCenter);
        Assert.False(custom);
        Assert.Equal(roleCenter.Widgets, widgets);

        await service.SaveLayoutAsync(bob, roleCenter,
        [
            new WidgetSlot(typeof(CustomersCue).FullName!, 1, 1, 6, 3),
            new WidgetSlot(typeof(InstalledExtensionsCue).FullName!, 7, 1, 6, 3),
            new WidgetSlot("Gone.Widget", 1, 4, 6, 3),
        ]);
        (widgets, custom) = await service.GetLayoutAsync(bob, roleCenter);
        Assert.True(custom);
        // El widget que ya no existe se omite; el de otra extensión entra con su posición.
        Assert.Equal([typeof(CustomersCue), typeof(InstalledExtensionsCue)], widgets.Select(w => w.Widget.ClrType));
        Assert.Equal((7, 1, 6, 3), (widgets[1].Column, widgets[1].Row, widgets[1].ColumnSpan, widgets[1].RowSpan));

        // Guardar otra vez sustituye; otro usuario no se ve afectado.
        await service.SaveLayoutAsync(bob, roleCenter, [new WidgetSlot(typeof(SalesLinks).FullName!, 1, 1, 3, 7)]);
        Assert.Single((await service.GetLayoutAsync(bob, roleCenter)).Widgets);
        Assert.False((await service.GetLayoutAsync(Guid.NewGuid(), roleCenter)).IsCustom);

        await service.ResetLayoutAsync(bob, roleCenter);
        (widgets, custom) = await service.GetLayoutAsync(bob, roleCenter);
        Assert.False(custom);
        Assert.Equal(roleCenter.Widgets.Count, widgets.Count);
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model, TimeProvider time) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, time: time);
    }
}
