using DotFoundry.Tables;
using DotFoundry.Testing;

namespace Acme.Template.Tests;

/// <summary>
/// La extensión instalada en una plataforma de verdad: una base de datos nueva en el PostgreSQL de la variable
/// DOTFOUNDRY_TEST_PG (sin ella, estas pruebas se saltan con DF0300) que se borra al terminar.
/// </summary>
public sealed class ItemsEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options.AddExtension<Item>();
}

/// <summary>Las tablas y las páginas como las usaría una persona: la ficha valida y guarda al salir, la lista ejecuta sus acciones.</summary>
public class ItemTests(ItemsEnvironment env) : IClassFixture<ItemsEnvironment>
{
    [Fact]
    public async Task The_card_rejects_a_negative_price_and_saves_when_closed()
    {
        await using var session = env.Session();
        var card = await session.OpenNewAsync<ItemCard>();
        await card.SetAsync((Item i) => i.No, "CARD-1");          // con la clave completa, la fila se inserta
        await card.SetAsync((Item i) => i.Description, "Bicycle");

        await Assert.ThrowsAsync<FieldValidationException>(() => card.SetAsync((Item i) => i.UnitPrice, -1m));
        await card.SetAsync((Item i) => i.UnitPrice, 250m);
        await card.CloseAsync();

        var item = await session.FindAsync<Item>(i => i.No == "CARD-1");
        Assert.Equal(("Bicycle", 250m), (item!.Description, item.UnitPrice));
    }

    [Fact]
    public async Task The_list_blocks_the_selected_items()
    {
        await using var session = env.Session();
        await session.InsertAsync([new Item { No = "LIST-1" }, new Item { No = "LIST-2" }]);

        var list = await session.OpenListAsync<ItemList>("No=LIST-*");
        await list.Select((Item i) => i.No == "LIST-1").InvokeAsync("Block");

        Assert.True((await session.FindAsync<Item>(i => i.No == "LIST-1"))!.Blocked);
        Assert.False((await session.FindAsync<Item>(i => i.No == "LIST-2"))!.Blocked);
    }

    [Fact]
    public async Task A_category_counts_its_items()
    {
        await using var session = env.Session();
        var bikes = await session.InsertAsync(new ItemCategory { Code = "BIKES", Description = "Bikes" });
        await session.InsertAsync([new Item { No = "CAT-1", CategoryCode = "BIKES" }, new Item { No = "CAT-2", CategoryCode = "BIKES" }]);

        var card = await session.OpenCardAsync<ItemCategoryCard>(bikes);
        Assert.Equal(2, card.Get((ItemCategory c) => c.ItemCount));
    }
}
