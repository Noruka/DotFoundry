using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Personalization;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Personalización de páginas (13/11/2026): orden, ocultos y anchos sobre lo que declara el código, la del perfil con la
/// del usuario encima, lo bloqueado que no se oculta, DF0321 y los favoritos y recientes del buscador.
/// </summary>
public class PersonalizationTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("gadget")] public class Gadget : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Required, MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [MaxLength(50), Field("color")] public string Color { get; set; } = "";
            [Field("weight")] public decimal Weight { get; set; }
            [Field("price")] public decimal Price { get; set; }
        }

        [Page(UsageCategory.Lists)] public class Gadgets : ListPage<Gadget>
        {
            protected override void Build(ListBuilder<Gadget> list)
            {
                list.Column(g => g.No);
                list.Column(g => g.Name);
                list.Column(g => g.Color);
                list.Column(g => g.Weight).Hidden();
                list.Column(g => g.Price).Locked();
            }
        }

        public class GadgetCard : CardPage<Gadget>
        {
            protected override void Build(CardBuilder<Gadget> card)
            {
                card.Group("General", g => { g.Field(x => x.No); g.Field(x => x.Name); g.Field(x => x.Color); });
                card.Group("Details", g => { g.Field(x => x.Weight); g.Field(x => x.Price); });
            }
        }
        """;

    private static PageMetadata Page(MetadataModel model, string name) => model.Pages.Single(p => p.ClrType.Name == name);

    [Fact]
    public void The_saved_order_applies_and_what_the_code_added_later_goes_after_its_predecessor()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.pers.order", Source));
        var list = Page(model, "Gadgets");
        Assert.Equal(["No", "Name", "Color", "Weight", "Price"], PersonalizedLayout.Columns(list, PagePersonalization.Empty).Select(c => c.Key));
        // Hidden() del código: oculta, pero se puede mostrar.
        Assert.True(PersonalizedLayout.Columns(list, PagePersonalization.Empty).Single(c => c.Key == "Weight").Hidden);

        // Guardado antes de que existieran Color y Price, con una clave que ya no existe.
        var saved = new PagePersonalization
        {
            Columns = [new("Name", Width: "240px"), new("Gone"), new("No"), new("Weight", Hidden: false)],
        };
        var columns = PersonalizedLayout.Columns(list, saved);
        // Color va detrás de Name (su anterior en el código) y Price detrás de Weight.
        Assert.Equal(["Name", "Color", "No", "Weight", "Price"], columns.Select(c => c.Key));
        Assert.Equal("240px", columns[0].Width);
        Assert.False(columns.Single(c => c.Key == "Weight").Hidden);
    }

    [Fact]
    public void The_key_required_and_locked_fields_are_never_hidden()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.pers.locked", Source));
        var list = Page(model, "Gadgets");
        var saved = new PagePersonalization { Columns = [new("No", Hidden: true), new("Name", Hidden: true), new("Price", Hidden: true), new("Color", Hidden: true)] };
        var columns = PersonalizedLayout.Columns(list, saved).ToDictionary(c => c.Key);
        Assert.False(columns["No"].Hidden);
        Assert.False(columns["Name"].Hidden);
        Assert.False(columns["Price"].Hidden);
        Assert.True(columns["Price"].Locked);
        Assert.True(columns["Color"].Hidden);
    }

    [Fact]
    public void A_card_shows_its_groups_and_fields_in_the_personalized_order()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.pers.card", Source));
        var card = Page(model, "GadgetCard");
        var saved = new PagePersonalization
        {
            Groups = [new("Details", Collapsed: true), new("General")],
            Fields = new Dictionary<string, IReadOnlyList<PersonalizedItem>> { ["General"] = [new("Color"), new("No"), new("Name")], ["Details"] = [new("Weight", Hidden: true)] },
        };
        var groups = PersonalizedLayout.VisibleGroups(card, saved);
        Assert.Equal(["Details", "General"], groups.Select(g => g.Caption));
        Assert.True(groups[0].Collapsed);
        Assert.Equal(["Price"], groups[0].Fields.Select(f => f.Property.Name));
        Assert.Equal(["Color", "No", "Name"], groups[1].Fields.Select(f => f.Property.Name));

        // Un grupo oculto no se pinta.
        Assert.Equal(["General"], PersonalizedLayout.VisibleGroups(card, new PagePersonalization { Groups = [new("Details", Hidden: true)] }).Select(g => g.Caption));
    }

    [Fact]
    public void The_users_personalization_goes_over_the_profiles_and_bad_json_counts_as_empty()
    {
        var profile = new PagePersonalization { Columns = [new("Color")], Parts = [new("Lines", Hidden: true)] };
        var user = new PagePersonalization { Columns = [new("Name")] };
        var merged = PagePersonalization.Merge(profile, user);
        Assert.Equal("Name", merged.Columns.Single().Key);
        Assert.True(merged.Parts.Single().Hidden);

        Assert.Equal(merged.ToJson(), PagePersonalization.FromJson(merged.ToJson()).ToJson());
        Assert.True(PagePersonalization.FromJson("{not json").IsEmpty);
        Assert.True(PagePersonalization.FromJson(null).IsEmpty);
    }

    [Theory]
    [InlineData("list.Column(g => g.Color).Hidden().Locked();")]
    [InlineData("list.Column(g => g.No).Hidden();")]
    [InlineData("list.Column(g => g.Name).Hidden();")]
    public void Hiding_what_cannot_be_hidden_is_rejected(string column)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.pers.bad", Source + $$"""
            public class Bad : ListPage<Gadget> { protected override void Build(ListBuilder<Gadget> list) { {{column}} } }
            """))).Errors.Single();
        Assert.Equal("DF0321", error.Code);
    }

    [Fact]
    public async Task Profile_and_user_personalizations_and_bookmarks_are_stored()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(typeof(ExtensionCatalog).Assembly, DynamicAssembly.Compile("t.pers.db", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var factory = new Factory(pg, model);
        var user = Guid.NewGuid();
        await using (var context = pg.CreateContext(model))
        {
            // Sin tocar lo de otras pruebas: un perfil propio asignado al usuario y las filas de esta página.
            if (!await context.Set<Profile>().AnyAsync(p => p.Code == "PERS-SALES"))
                context.Add(new Profile { Code = "PERS-SALES", Caption = "Sales", RoleCenter = "Home" });
            context.Add(new UserProfile { UserId = user, ProfileCode = "PERS-SALES" });
            var page = Page(model, "Gadgets").Name;
            context.Set<PagePersonalizationEntry>().RemoveRange(context.Set<PagePersonalizationEntry>().Where(r => r.Page == page));
            await context.SaveChangesAsync();
        }
        var service = new PersonalizationService(factory);
        var list = Page(model, "Gadgets");

        await service.SaveAsync(list, PersonalizationScope.Profile, "PERS-SALES", new PagePersonalization { Columns = [new("Color")], FactBoxes = [new(FactBoxKeys.Attachments, Hidden: true)] });
        var loaded = await service.LoadAsync(list, user);
        Assert.Equal("Color", loaded.Columns.Single().Key);

        await service.SaveAsync(list, PersonalizationScope.User, user.ToString(), new PagePersonalization { Columns = [new("Name", Width: "300px")] });
        loaded = await service.LoadAsync(list, user);
        Assert.Equal("300px", loaded.Columns.Single().Width);
        Assert.True(loaded.FactBoxes.Single().Hidden);

        // Restaurar el del usuario deja el del perfil.
        await service.SaveAsync(list, PersonalizationScope.User, user.ToString(), PagePersonalization.Empty);
        Assert.Equal("Color", (await service.LoadAsync(list, user)).Columns.Single().Key);
        Assert.True((await service.ReadAsync(list, PersonalizationScope.User, user.ToString())).IsEmpty);

        // Personalizar un perfil exige poder modificar la tabla.
        var denied = new PersonalizationService(factory, new DenyTables(typeof(PagePersonalizationEntry)));
        Assert.False(denied.CanPersonalizeProfiles);
        await Assert.ThrowsAsync<DotFoundry.Security.PermissionDeniedException>(() => denied.SaveAsync(list, PersonalizationScope.Profile, "PERS-SALES", PagePersonalization.Empty));

        // Favoritos y recientes.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero));
        var bookmarks = new PageBookmarkService(factory, clock);
        await bookmarks.TouchAsync(user, "A");
        clock.Advance(TimeSpan.FromMinutes(1));
        await bookmarks.TouchAsync(user, "B");
        await bookmarks.SetFavoriteAsync(user, "A", true);
        var listed = await bookmarks.ListAsync(user);
        Assert.Equal(["A"], listed.Favorites);
        Assert.Equal(["B", "A"], listed.Recent);
        Assert.True(await bookmarks.IsFavoriteAsync(user, "A"));
        await bookmarks.SetFavoriteAsync(user, "A", false);
        Assert.Empty((await bookmarks.ListAsync(user)).Favorites);
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}

/// <summary>Páginas incrustadas (13/11/2026): solo una ficha o un diagrama, nunca de configuración (DF0326).</summary>
public class EmbeddedPageCompilerTests
{
    [Theory]
    [InlineData("public class Bad : ListPage<Gizmo> { protected override void Build(ListBuilder<Gizmo> list) => list.Column(g => g.No); }")]
    [InlineData("public class Bad : CardPage<GizmoSetup> { protected override void Build(CardBuilder<GizmoSetup> card) => card.Group(\"General\", g => g.Field(s => s.Prefix)); }")]
    public void Only_a_card_or_a_diagram_can_be_embedded(string page)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.embed.bad", $$"""
            [Table("gizmo")] public class Gizmo : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Table("gizmo_setup")] public class GizmoSetup : SetupTable { [MaxLength(10), Field("prefix")] public string Prefix { get; set; } = ""; }
            [Page(Access = PageAccess.Embedded)] {{page}}
            """))).Errors.Single();
        Assert.Equal("DF0326", error.Code);
    }

    [Fact]
    public void A_card_can_be_embedded()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.embed.ok", """
            [Table("gizmo")] public class Gizmo : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Page(Access = PageAccess.Embedded)] public class GizmoCard : CardPage<Gizmo> { protected override void Build(CardBuilder<Gizmo> card) => card.Group("General", g => g.Field(x => x.No)); }
            """));
        var card = model.Pages.Single();
        Assert.True(card.IsEmbeddable);
        Assert.False(card.IsPublic);
    }
}
