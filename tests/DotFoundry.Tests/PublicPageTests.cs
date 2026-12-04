using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Northwind.Bookings;
using Northwind.Helpdesk;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;
using DotFoundry.UI;
using DotFoundry.UI.Services;

namespace DotFoundry.Tests;

/// <summary>Public pages (<c>[Page(Access = PageAccess.Public)]</c>) and <c>SourceTableView</c>.</summary>
public class PublicPageCompilerTests
{
    private const string Thing = """
        [Table("thing")] public class Thing : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("name")] public string Name { get; set; } = "";
            [Field("visible")] public bool Visible { get; set; }
        }
        """;

    [Fact]
    public void A_public_list_keeps_its_source_table_view()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.public", Thing + """
            [Page(Access = PageAccess.Public), Caption("Our things")]
            public class PublicThings : ListPage<Thing>
            {
                protected override void Build(ListBuilder<Thing> list)
                {
                    list.Column(t => t.Name);
                    list.SourceTableView(v => v.Where(t => t.Visible, "Yes"));
                }
            }
            """));
        var page = model.Pages.Single();
        Assert.True(page.IsPublic);
        var filter = Assert.Single(PageRoutes.TableView(page));
        Assert.Equal("Visible", filter.Property);
        Assert.Equal("our-things", PublicPages.Slug(page));
        Assert.Same(page, PublicPages.Find(model, "Our-Things"));
        Assert.Equal("public/our-things", PublicPages.For(page));
    }

    [Theory]
    [InlineData("""
        [Page(Access = PageAccess.Public)] public class P : ListPage<Thing>
        { protected override void Build(ListBuilder<Thing> list) { list.Column(t => t.Name); list.CardPage<C>(); } }
        [Page] public class C : CardPage<Thing> { protected override void Build(CardBuilder<Thing> card) => card.Group("G", g => g.Field(t => t.Name)); }
        """)]
    [InlineData("""
        [Page(Access = PageAccess.Public)] public class P : CardPage<Thing>
        {
            protected override void Build(CardBuilder<Thing> card) => card.Group("G", g => g.Field(t => t.Name));
            [PageAction("Run")] public void Run(Thing thing) { }
        }
        """)]
    [InlineData("""
        [Page(Access = PageAccess.Public, DelayedInsert = true)] public class P : ListPage<Thing>
        { protected override void Build(ListBuilder<Thing> list) => list.Column(t => t.Name); }
        """)]
    public void A_public_page_is_a_plain_form_or_a_read_only_list(string page)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.public", Thing + page)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidPublicPage);
    }
}

public class PublicPageRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_visitor_with_insert_only_can_send_the_public_form_and_read_the_public_list()
    {
        pg.SkipIfUnavailable();
        // What the Anonymous role would have with NW-HELPDESK-PUBLIC and NW-BOOKINGS-PUBLIC: insert tickets, read
        // services.
        var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), services =>
            services.AddScoped<IPermissions>(sp => PrincipalPermissions.For(EffectivePermissions.From([
                new PermissionSetEntry { ObjectType = PermissionObjectType.Table, ObjectName = "northwind_helpdesk.ticket", Insert = true },
                // NW-HELPDESK-PUBLIC's indirect permission: only for the subscriber that calculates the SLA.
                new PermissionSetEntry { ObjectType = PermissionObjectType.Table, ObjectName = "northwind_crm.account", Indirect = TablePermission.Read },
                new PermissionSetEntry { ObjectType = PermissionObjectType.Table, ObjectName = "northwind_helpdesk.sla_policy", Indirect = TablePermission.Read },
                new PermissionSetEntry { ObjectType = PermissionObjectType.Page, ObjectName = typeof(PublicTicketForm).FullName!, Execute = true },
                new PermissionSetEntry { ObjectType = PermissionObjectType.Table, ObjectName = "northwind_bookings.service", Read = true },
                new PermissionSetEntry { ObjectType = PermissionObjectType.Page, ObjectName = typeof(PublicServiceList).FullName!, Execute = true },
            ]), sp.GetRequiredService<IMetadataModelProvider>())), SampleExtensionsCompilerTests.Assemblies);
        await using var _ = provider;
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using var session = PlatformServices.Session(provider, production, "Main");
        var model = production.Models.Current;
        var tables = session.ServiceProvider.GetRequiredService<TableService>();

        var form = PublicPages.Find(model, "open-a-ticket")!;
        Assert.Equal(PageKind.Card, form.Kind);
        var ticket = (Ticket)EntityTools.New(form.Table);
        ticket.Subject = "The portal does not load";
        ticket.AccountNo = "NW-1000";
        var saved = await tables.SaveAsync(form, ticket, null);
        Assert.True(((Ticket)saved.Entity).No > 0);
        // The extension's subscriber sets the SLA, even though the visitor cannot read accounts or policies.
        Assert.NotNull(((Ticket)saved.Entity).DueAt);
        // Inserting is not reading: the ticket list stays closed to the visitor.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => tables.ListAsync(form.Table, new ListQuery()));

        var services = PublicPages.Find(model, "our-services")!;
        var listed = await tables.ListAsync(services.Table, new ListQuery { Filters = PageRoutes.TableView(services) });
        Assert.NotEmpty(listed.Items);
        Assert.All(listed.Items, s => Assert.True(((Service)s).Online));
        var all = await session.ServiceProvider.GetRequiredService<TableService>().ListAsync(services.Table, new ListQuery());
        Assert.True(all.Total > listed.Total, "the sample has services that are not bookable online");
    }
}
