using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

public class UnitOfWorkScopeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);

    private sealed class Factory(PostgresFixture pg) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(Model);
    }

    [Fact]
    public async Task Commits_on_success_and_rolls_back_on_exception()
    {
        pg.SkipIfUnavailable();
        var factory = new Factory(pg);
        await using (var setup = factory.CreateDbContext()) await pg.Synchronizer(setup).SynchronizeAsync();

        // Acción que termina: dos SaveChanges dentro, un commit al cerrar.
        await UnitOfWorkScope.RunAsync(factory, async db =>
        {
            db.Add(new Customer { No = "U1", Name = "Uno" });
            await db.SaveChangesAsync();
            db.Add(new Customer { No = "U2", Name = "Dos" });
        });

        // Acción que falla después de guardar: nada queda.
        await Assert.ThrowsAsync<FieldValidationException>(() => UnitOfWorkScope.RunAsync(factory, async db =>
        {
            db.Add(new Customer { No = "U3", Name = "Tres" });
            await db.SaveChangesAsync();
            db.Add(new Customer { Name = "sin número" }); // OnInsert lo rechaza
        }));

        // Commit intermedio explícito: lo anterior queda aunque lo siguiente falle.
        await Assert.ThrowsAsync<PlatformException>(async () =>
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory);
            scope.Context.Add(new Customer { No = "U4", Name = "Cuatro" });
            await scope.CommitAsync();
            scope.Context.Add(new Customer { No = "U5", Name = "Cinco" });
            throw new PlatformException("boom");
        });

        await using var check = factory.CreateDbContext();
        Assert.Equal(["U1", "U2", "U4"], await check.Set<Customer>().OrderBy(c => c.No).Select(c => c.No).ToListAsync());
    }
}
