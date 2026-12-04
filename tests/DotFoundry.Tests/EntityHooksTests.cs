using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

public class EntityHooksTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);

    [Fact]
    public void Defaults_come_from_csharp_and_Validate_restores_the_value_when_rejected()
    {
        var customer = (Customer)EntityTools.New(Model.Table(typeof(Customer)));
        Assert.Equal(1000m, customer.CreditLimit);

        var field = Model.Table(typeof(Customer)).Field(nameof(Customer.CreditLimit));
        EntityTools.Validate(customer, field, 250m);
        Assert.Equal(250m, customer.CreditLimit);

        var error = Assert.Throws<FieldValidationException>(() => EntityTools.Validate(customer, field, -1m));
        Assert.Equal(nameof(Customer.CreditLimit), error.FieldName);
        Assert.Equal(250m, customer.CreditLimit);
    }

    [Fact]
    public async Task Saving_fills_system_fields_and_runs_OnInsert_and_OnModify()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 10, 8, 0, 0, TimeSpan.Zero));
        await using var context = pg.CreateContext(Model, time: clock);
        await pg.Synchronizer(context).SynchronizeAsync();
        // La otra prueba de la clase comparte la base y también inserta: se parte de la tabla vacía, en cualquier orden.
        await context.Set<Customer>().ExecuteDeleteAsync();

        var customer = new Customer();
        customer.No = "C001";
        customer.Name = "Ana";
        context.Add(customer);
        await context.SaveChangesAsync();

        Assert.NotEqual(Guid.Empty, customer.SystemId);
        Assert.Equal(7, customer.SystemId.Version);
        Assert.Equal(clock.GetUtcNow(), customer.SystemCreatedAt);
        Assert.Equal(DevelopmentUser.Id, customer.SystemCreatedBy);
        Assert.Equal(customer.SystemCreatedAt, customer.SystemModifiedAt);

        clock.Advance(TimeSpan.FromMinutes(5));
        customer.Name = "Ana García";
        await context.SaveChangesAsync();
        Assert.Equal(clock.GetUtcNow(), customer.SystemModifiedAt);
        Assert.NotEqual(customer.SystemCreatedAt, customer.SystemModifiedAt);

        // OnInsert: TestField(No) rechaza una fila sin número y nada llega a la base de datos.
        context.Add(new Customer { Name = "Sin número" });
        var error = await Assert.ThrowsAsync<FieldValidationException>(() => context.SaveChangesAsync());
        Assert.Equal(nameof(Customer.No), error.FieldName);
        context.ChangeTracker.Clear();
        Assert.Equal(1, await context.Set<Customer>().CountAsync());

        // La consulta genérica que usará la UI devuelve lo mismo que la tipada.
        Assert.Equal("Ana García", ((Customer)await context.Query(Model.Table(typeof(Customer))).SingleAsync()).Name);
    }

    [Fact]
    public async Task Concurrency_uses_xmin()
    {
        pg.SkipIfUnavailable();
        await using var a = pg.CreateContext(Model);
        await pg.Synchronizer(a).SynchronizeAsync();
        a.Add(new Customer { No = "C002", Name = "Luis" });
        await a.SaveChangesAsync();

        await using var b = pg.CreateContext(Model);
        var fromB = await b.Set<Customer>().SingleAsync(c => c.No == "C002");
        fromB.Name = "Luis B";
        await b.SaveChangesAsync();

        var fromA = await a.Set<Customer>().SingleAsync(c => c.No == "C002");
        fromA.Name = "Luis A";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => a.SaveChangesAsync());
    }
}
