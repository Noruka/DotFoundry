using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>El valor anterior de una fila en ganchos y suscriptores (<c>IDataContext.OriginalAsync</c>; punto 13).</summary>
public class PreviousValueTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("item")] public class Item : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [Field("price")] public decimal Price { get; set; }
            [MaxLength(100), Field("seen_before")] public string SeenBefore { get; set; } = "";

            public override async System.Threading.Tasks.Task OnModifyAsync(IDataContext data, System.Threading.CancellationToken cancellationToken)
            {
                var before = await data.OriginalAsync(this, cancellationToken);
                SeenBefore = before is null ? "none" : before.Price.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        [ExtendsTable(typeof(Item), Name = "item_color")] public class ItemColor : TableExtension<Item>
        {
            [MaxLength(20), Field("color")] public string Color { get; set; } = "";
        }

        [Table("price_change")] public class PriceChange : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [MaxLength(200), Field("text")] public string Text { get; set; } = "";
        }

        public class PriceEvents
        {
            // Después de escribir la base ya tiene el valor nuevo: el anterior sale de la foto del guardado.
            [DotFoundry.Events.EventSubscriber(typeof(Item), DotFoundry.Events.TableEvent.OnAfterModify)]
            public async System.Threading.Tasks.Task Log(Item item, IDataContext data, System.Threading.CancellationToken cancellationToken)
            {
                var before = await data.OriginalAsync(item, cancellationToken);
                await data.LoadExtensionsAsync(item, cancellationToken);
                var color = await data.OriginalAsync(item.Extension<ItemColor>(), cancellationToken);
                data.Add(new PriceChange { Text = $"{before?.Price}->{item.Price} {color?.Color}->{item.Extension<ItemColor>().Color}" });
            }
        }
        """;

    [Fact]
    public async Task Hooks_and_subscribers_see_the_stored_row()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), DynamicAssembly.Compile("t.xrec", Source));
        var registry = await PlatformServices.StartAsync(provider);
        await using var session = PlatformServices.Session(provider, registry.Default, "Main");
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var model = registry.Default.Models.Current;
        var item = model.Tables.Single(t => t.Name == "item" && !t.IsExtension);
        var log = model.Tables.Single(t => t.Name == "price_change");

        var row = EntityTools.New(item);
        item.Field("No").SetValue(row, "I1");
        item.Field("Price").SetValue(row, 10m);
        item.Field("ItemColor.Color").SetValue(row, "red");
        var saved = await tables.SaveAsync(item, row, null);

        // La ficha guarda una fila suelta: el valor anterior sale de la base, también el de la compañera.
        item.Field("Price").SetValue(saved.Entity, 12m);
        item.Field("ItemColor.Color").SetValue(saved.Entity, "blue");
        saved = await tables.SaveAsync(item, saved.Entity, saved.Version);
        Assert.Equal("10", item.Field("SeenBefore").GetValue(saved.Entity));

        // Una fila leída y cambiada en una acción: el valor anterior es lo que se leyó.
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using (var scope = await UnitOfWorkScope.BeginAsync(factory))
        {
            var tracked = await scope.Context.Data.QueryOf(item).SingleAsync();
            item.Field("Price").SetValue(tracked, 15m);
            Assert.Equal(12m, item.Field("Price").GetValue((await scope.Context.Data.OriginalAsync(tracked))!));
            await scope.CompleteAsync();
        }

        var texts = (await tables.ListAsync(log, new())).Items.Select(e => (string)log.Field("Text").GetValue(e)!).ToList();
        Assert.Equal(["10->12 red->blue", "12->15 blue->blue"], texts.Order());
        Assert.Equal("12", item.Field("SeenBefore").GetValue((await tables.FindAsync(item, row.SystemId))!.Entity));
    }

    [Fact]
    public async Task A_new_row_has_no_previous_value()
    {
        pg.SkipIfUnavailable();
        var model = DotFoundry.Metadata.MetadataCompiler.Compile(DynamicAssembly.Compile("acme.xrec2", """
            [Table("note")] public class Note : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            """));
        await using var context = pg.CreateContext(model);
        await pg.Synchronizer(context).SynchronizeAsync();
        var note = EntityTools.New(model.Tables.Single());
        context.Data.Add(note);
        Assert.Null(await context.Data.OriginalAsync(note));
        await context.SaveChangesAsync();
        // Suelta y ya guardada: la de la base.
        context.ChangeTracker.Clear();
        Assert.NotNull(await context.Data.OriginalAsync(note));
    }
}

internal static class DataContextQueryExtensions
{
    /// <summary>La consulta de <see cref="DataContext"/> sobre una tabla conocida solo por sus metadatos.</summary>
    public static IQueryable<TableEntity> QueryOf(this DataContext data, DotFoundry.Metadata.TableMetadata table)
        => (IQueryable<TableEntity>)typeof(DataContext).GetMethod(nameof(DataContext.Query), Type.EmptyTypes)!.MakeGenericMethod(table.ClrType).Invoke(data, null)!;
}
