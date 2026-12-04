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

        // An action that completes: two SaveChanges inside, one commit on close.
        await UnitOfWorkScope.RunAsync(factory, async db =>
        {
            db.Add(new Customer { No = "U1", Name = "One" });
            await db.SaveChangesAsync();
            db.Add(new Customer { No = "U2", Name = "Two" });
        });

        // An action that fails after saving: nothing remains.
        await Assert.ThrowsAsync<FieldValidationException>(() => UnitOfWorkScope.RunAsync(factory, async db =>
        {
            db.Add(new Customer { No = "U3", Name = "Three" });
            await db.SaveChangesAsync();
            db.Add(new Customer { Name = "no number" }); // OnInsert rejects it
        }));

        // Explicit intermediate commit: earlier work stays even if later work fails.
        await Assert.ThrowsAsync<PlatformException>(async () =>
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(factory);
            scope.Context.Add(new Customer { No = "U4", Name = "Four" });
            await scope.CommitAsync();
            scope.Context.Add(new Customer { No = "U5", Name = "Five" });
            throw new PlatformException("boom");
        });

        await using var check = factory.CreateDbContext();
        Assert.Equal(["U1", "U2", "U4"], await check.Set<Customer>().OrderBy(c => c.No).Select(c => c.No).ToListAsync());
    }
}
