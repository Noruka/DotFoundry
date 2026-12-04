using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>El servicio genérico de tabla que usa el cliente: lista, busca, guarda con concurrencia y borra con ganchos.</summary>
public class TableServiceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 10, 8, 0, 0, TimeSpan.Zero));
    private TableMetadata Table => Model.Table(typeof(Customer));
    private TableService Service => new(new Factory(pg, Model, Clock), Clock);

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model, time: Clock);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Insert_find_update_and_concurrency()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        var saved = await service.SaveAsync(Table, new Customer { No = "S001", Name = "Nueva" }, version: null);
        Assert.NotEqual(Guid.Empty, saved.Entity.SystemId);

        var found = await service.FindAsync(Table, saved.Entity.SystemId);
        Assert.NotNull(found);
        Assert.Equal("Nueva", ((Customer)found.Entity).Name);
        Assert.Equal(saved.Version, found.Version);

        // Dos personas leen la misma fila; la segunda en guardar pierde.
        var other = await service.FindAsync(Table, saved.Entity.SystemId);
        ((Customer)found.Entity).Name = "Primera";
        var first = await service.SaveAsync(Table, found.Entity, found.Version);
        Assert.NotEqual(found.Version, first.Version);

        ((Customer)other!.Entity).Name = "Segunda";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SaveAsync(Table, other.Entity, other.Version));

        var reread = await service.FindAsync(Table, saved.Entity.SystemId);
        Assert.Equal("Primera", ((Customer)reread!.Entity).Name);
        Assert.Null(await service.FindAsync(Table, Guid.NewGuid()));
    }

    [Fact]
    public async Task Hooks_reject_and_roll_back_the_whole_action()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(Table, new Customer { Name = "Sin número" }, null));
        Assert.Equal(nameof(Customer.No), error.FieldName);
        var page = await service.ListAsync(Table, new ListQuery { Filters = [new ListFilter(nameof(Customer.Name), ListOperator.Equals, "Sin número")] });
        Assert.Equal(0, page.Total);
    }

    [Fact]
    public async Task List_pages_and_delete_removes_the_whole_filtered_selection()
    {
        pg.SkipIfUnavailable();
        var service = Service;
        for (var i = 1; i <= 7; i++)
            await service.SaveAsync(Table, new Customer { No = $"L{i:000}", Name = $"Lista {i}", Blocked = i % 2 == 0 }, null);

        var page = await service.ListAsync(Table, new ListQuery
        {
            Filters = [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "L")],
            Sort = [new ListSort(nameof(Customer.No), Descending: true)],
            Skip = 2,
            Take = 3,
        });
        Assert.Equal(7, page.Total);
        Assert.Equal(["L005", "L004", "L003"], page.Items.Cast<Customer>().Select(c => c.No));

        var blocked = new ListFilter(nameof(Customer.Blocked), ListOperator.IsTrue);
        var prefix = new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "L");
        Assert.Equal(3, await service.CountAsync(Table, [prefix, blocked]));
        Assert.Equal(3, await service.DeleteAsync(Table, [prefix, blocked]));
        Assert.Equal(4, await service.CountAsync(Table, [prefix]));

        var two = (await service.ListAsync(Table, new ListQuery { Filters = [prefix], Take = 2 }, count: false)).Items.Select(e => e.SystemId).ToList();
        Assert.Equal(2, await service.DeleteAsync(Table, two));
        Assert.Equal(2, await service.CountAsync(Table, [prefix]));
    }

    /// <summary>Factoría mínima sobre la base de la prueba, con el reloj falso.</summary>
    private sealed class Factory(PostgresFixture pg, MetadataModel model, TimeProvider time) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, time: time);
    }
}
