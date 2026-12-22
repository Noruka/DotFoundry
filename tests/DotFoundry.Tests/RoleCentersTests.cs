using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Platform;
using DotFoundry.Tables;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Role Centers: compilation, widget aggregates and the per-user profile and layout service.</summary>
public class RoleCentersTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    // The system extension and the sample one together, as in the host.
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

        // Automatic placement: four 3-column KPIs fill the first row; the next one goes to row 4.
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

        // The system extension contributes its own Role Center; a position fixed with At is respected.
        var admin = Model.FindRoleCenter(typeof(AdministratorRoleCenter).FullName!)!;
        var chart = admin.Widgets.Single(w => w.Widget.ClrType == typeof(PackagesByStatusChart));
        Assert.Equal((6, 7), (chart.Column, chart.Row));
        Assert.Empty(Overlaps(admin));
    }

    [Fact]
    public void A_widget_that_would_cover_an_earlier_one_moves_down_below_it()
    {
        var assembly = DynamicAssembly.Compile("rc.overlap", """
            [Caption("One")] public class OneLinks : LinksWidget { protected override void Build(LinksBuilder links) { } }
            [Caption("Two")] public class TwoLinks : LinksWidget { protected override void Build(LinksBuilder links) { } }
            [Caption("Three")] public class ThreeLinks : LinksWidget { protected override void Build(LinksBuilder links) { } }
            [Caption("Four")] public class FourLinks : LinksWidget { protected override void Build(LinksBuilder links) { } }
            public class Home : RoleCenter
            {
                protected override void Build(RoleCenterBuilder rc)
                {
                    rc.Widget<OneLinks>().Size(12, 3);
                    rc.Widget<TwoLinks>().Size(6, 3);
                    rc.Widget<ThreeLinks>().At(4, 4).Size(6, 5);
                    rc.Widget<FourLinks>().At(10, 4).Size(3, 2);
                }
            }
            """);
        var home = MetadataCompiler.Compile(assembly).RoleCenters.Single();

        Assert.Equal([(1, 1), (1, 4), (4, 7), (10, 4)], home.Widgets.Select(w => (w.Column, w.Row)));
        Assert.Empty(Overlaps(home));
    }

    private static IEnumerable<(string, string)> Overlaps(RoleCenterMetadata roleCenter) =>
        from a in roleCenter.Widgets
        from b in roleCenter.Widgets
        where a != b && a.Column < b.Column + b.ColumnSpan && b.Column < a.Column + a.ColumnSpan
              && a.Row < b.Row + b.RowSpan && b.Row < a.Row + a.RowSpan
        select (a.Widget.Name, b.Widget.Name);

    [Fact]
    public void A_widget_over_a_table_that_is_not_installed_is_an_error()
    {
        var assembly = DynamicAssembly.Compile("rc.bad", """
            [Table("thing")] public class Thing : TableEntity { [Field("name")] public string Name { get; set; } = ""; }
            public abstract class Ghost : TableEntity { }
            [Caption("Ghosts")] public class GhostCue : CueWidget<Ghost> { protected override void Build(CueBuilder<Ghost> cue) { } }
            public class Home : RoleCenter { protected override void Build(RoleCenterBuilder rc) { rc.Widget<GhostCue>(); } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly));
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

        // Without reading the table, the widget is neither shown nor calculated.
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

        // The widget's filters are the same ones the list opens with.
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

        // Resolving again neither duplicates nor touches what already exists.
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
        // A widget that no longer exists is skipped; one from another extension comes in with its position.
        Assert.Equal([typeof(CustomersCue), typeof(InstalledExtensionsCue)], widgets.Select(w => w.Widget.ClrType));
        Assert.Equal((7, 1, 6, 3), (widgets[1].Column, widgets[1].Row, widgets[1].ColumnSpan, widgets[1].RowSpan));

        // Saving again replaces; another user is not affected.
        await service.SaveLayoutAsync(bob, roleCenter, [new WidgetSlot(typeof(SalesLinks).FullName!, 1, 1, 3, 7)]);
        Assert.Single((await service.GetLayoutAsync(bob, roleCenter)).Widgets);
        Assert.False((await service.GetLayoutAsync(Guid.NewGuid(), roleCenter)).IsCustom);

        await service.ResetLayoutAsync(bob, roleCenter);
        (widgets, custom) = await service.GetLayoutAsync(bob, roleCenter);
        Assert.False(custom);
        Assert.Equal(roleCenter.Widgets.Count, widgets.Count);
    }

    [Fact]
    public async Task The_role_center_choice_lists_every_role_center_of_the_model()
    {
        var rows = await new RoleCenterPageSource(new MetadataModelProvider(Model)).ReadAsync(TableSourceQuery.All, CancellationToken.None);
        Assert.Equal(Model.RoleCenters.Select(r => r.Name).Order(), rows.Select(r => r.Name).Order());
        var sales = Assert.Single(rows, r => r.Name == typeof(SalesManagerRoleCenter).FullName);
        Assert.Equal(Model.Table(typeof(Customer)).Extension.Name, sales.ExtensionName);
        Assert.NotNull(Model.Table(typeof(Profile)).Fields.Single(f => f.Name == "role_center").Relation);
    }

    [Fact]
    public async Task A_profile_whose_role_center_is_gone_is_removed_with_its_assignments()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        await service.ResolveAsync(Alice);
        var dave = Guid.NewGuid();
        await UnitOfWorkScope.RunAsync(Db, context =>
        {
            foreach (var profile in context.Set<Profile>()) profile.IsDefault = false;
            context.Add(new Profile { Code = "GONE", Caption = "Gone", RoleCenter = "Removed.Extension.GoneRoleCenter", IsDefault = true });
            context.Add(new UserProfile { UserId = dave, ProfileCode = "GONE" });
            return Task.CompletedTask;
        });

        var resolved = await service.ResolveAsync(dave);
        Assert.False(resolved.IsAssigned);
        var profiles = await service.ListProfilesAsync();
        Assert.DoesNotContain(profiles, p => p.Code == "GONE");
        Assert.Single(profiles, p => p.IsDefault);
        Assert.False((await service.ListUserProfilesAsync()).ContainsKey(dave));
        Assert.Equal(resolved.Profile!.Code, Assert.Single(profiles, p => p.IsDefault).Code);

        // Back to the declared default for the other tests of this class.
        await UnitOfWorkScope.RunAsync(Db, context =>
        {
            foreach (var profile in context.Set<Profile>()) profile.IsDefault = profile.Code == "SALES MANAGER";
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void The_role_center_of_a_profile_shows_only_its_caption()
    {
        var relation = Model.Table(typeof(Profile)).Fields.Single(f => f.Name == "role_center").Relation!;
        Assert.False(relation.ShowKey);
        Assert.Equal("caption", relation.DisplayField!.Name);
    }

    [Fact]
    public async Task Entering_the_environment_registers_the_user_once()
    {
        pg.SkipIfUnavailable();
        var users = new EnvironmentUsers(Db, Clock);
        var carol = Guid.NewGuid();
        Assert.DoesNotContain(carol, await users.ListAsync());

        await users.RegisterAsync(carol);
        await users.RegisterAsync(carol);
        await users.RegisterAsync(Guid.Empty);
        Assert.Contains(carol, await users.ListAsync());
        Assert.DoesNotContain(Guid.Empty, await users.ListAsync());

        await users.ForgetAsync(carol);
        Assert.DoesNotContain(carol, await users.ListAsync());
    }

    [Fact]
    public async Task Two_people_opening_home_for_the_first_time_at_once_both_get_their_role_center()
    {
        pg.SkipIfUnavailable();
        for (var round = 0; round < 5; round++)
        {
            await using (var context = Db.CreateDbContext())
                await context.Set<Profile>().ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Service.ResolveAsync(Guid.NewGuid()))));
        }
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model, TimeProvider time) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, time: time);
    }
}
