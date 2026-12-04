using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using DotFoundry.ControlPlane;
using Customer = Acme.Customers.Customer;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Environments as databases: startup with the default environment, create, copy and delete from the control plane,
/// and companies.
/// </summary>
public class EnvironmentsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Startup_creates_the_default_environment_and_environments_are_created_copied_and_deleted()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 10, 15, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var provisioner = provider.GetRequiredService<EnvironmentProvisioner>();

        // Startup with an empty control plane: default customer and production environment, with its first company.
        var production = Assert.Single(registry.Environments);
        Assert.Equal("production", production.Name);
        Assert.Same(production, registry.Default);
        Assert.Equal(EnvironmentType.Production, production.Type);
        Assert.StartsWith(pg.DatabaseName + "_default_production", new NpgsqlConnectionStringBuilder(production.ConnectionString).Database);
        await using (var session = PlatformServices.Session(provider, production, company: null))
        {
            var companies = await session.ServiceProvider.GetRequiredService<CompanyService>().ListAsync();
            Assert.Equal(["Main"], companies.Select(c => c.Name));
            Assert.Equal("Main", await session.ServiceProvider.GetRequiredService<CompanyService>().ResolveAsync("missing"));
        }

        // A row in production, to check that the copy brings it and the new environment does not.
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
            await using var context = await factory.CreateDbContextAsync();
            context.Add(new Customer { No = "P001", Name = "Only in production" });
            await context.SaveChangesAsync();
            // And a file: copying the environment also copies its storage prefix.
            var customer = await context.Set<Customer>().SingleAsync();
            await session.ServiceProvider.GetRequiredService<DotFoundry.Files.IFileStorage>().AttachAsync(customer, "contract.txt", "text/plain", new MemoryStream("signed"u8.ToArray()));
        }

        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();

        // New customer and name validation.
        await service.SaveCustomerAsync("Acme", "Acme Corp", "it@acme.example");
        var acme = Assert.Single(await service.ListCustomersAsync(), c => c.Code == "acme");
        Assert.Equal("Acme Corp", acme.Name);
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("acme", "Bad Name!", EnvironmentType.Sandbox, "CRONUS"));
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("acme", "production", EnvironmentType.Sandbox, "CRONUS"));
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("acme", registry.ControlPlane.Name, EnvironmentType.Sandbox, "CRONUS"));
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("nobody", "x-env", EnvironmentType.Sandbox, "CRONUS"));
        await Assert.ThrowsAsync<PlatformException>(() => service.DeleteCustomerAsync("default"));

        // Create: the screen registers the row and the job (run by hand here) creates the database with its first
        // company.
        var requested = await service.RequestCreateAsync("acme", "Acme-Sandbox", EnvironmentType.Sandbox, "CRONUS");
        Assert.Equal("acme-sandbox", requested.Name);
        Assert.Equal(EnvironmentState.Creating, requested.State);
        await provisioner.CreateAsync("acme-sandbox", "CRONUS");
        var sandbox = Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "acme-sandbox");
        Assert.Equal(EnvironmentState.Active, sandbox.Environment.State);
        Assert.Equal(clock.GetUtcNow(), sandbox.Environment.ReadyAt);
        Assert.Equal("Acme Corp", sandbox.CustomerName);
        Assert.Equal(1, sandbox.Companies);
        var sandboxRuntime = registry.Find("acme-sandbox")!;
        Assert.Equal(EnvironmentType.Sandbox, sandboxRuntime.Type);
        await using (var session = PlatformServices.Session(provider, sandboxRuntime, "CRONUS"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            Assert.Equal(0, await context.Set<Customer>().CountAsync());
            Assert.Equal(["CRONUS"], (await context.Set<Company>().ToListAsync()).Select(c => c.Name));
        }

        // A GUID as customer code, written in any form: it is stored lowercase with hyphens, its environment gets a
        // database with a valid name and the /{tenant}/{environment} address finds it.
        const string tenantId = "77f3b87b-3ce3-472c-b539-8f7f349b4feb";
        await service.SaveCustomerAsync("{77F3B87B-3CE3-472C-B539-8F7F349B4FEB}", "Contoso", null);
        Assert.Single(await service.ListCustomersAsync(), c => c.Code == tenantId);
        var guidRequested = await service.RequestCreateAsync(tenantId.ToUpperInvariant(), "contoso-production-environment", EnvironmentType.Production, "Main");
        Assert.Equal(tenantId, guidRequested.CustomerCode);
        Assert.True(guidRequested.DatabaseName.Length <= 63);
        Assert.Matches("^[a-z0-9_]+$", guidRequested.DatabaseName);
        await provisioner.CreateAsync("contoso-production-environment", "Main");
        var guidEnvironment = Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "contoso-production-environment");
        Assert.Equal(EnvironmentState.Active, guidEnvironment.Environment.State);
        var guidRuntime = registry.Find("contoso-production-environment")!;
        Assert.Equal(guidRequested.DatabaseName, guidRuntime.DatabaseName);
        Assert.Equal($"/{tenantId}/contoso-production-environment", DotFoundry.UI.EnvironmentAddress.Prefix(guidRuntime));
        Assert.Same(guidRuntime, DotFoundry.UI.EnvironmentAddress.Find(registry, tenantId.ToUpperInvariant(), "contoso-production-environment"));
        Assert.Null(DotFoundry.UI.EnvironmentAddress.Find(registry, "acme", "contoso-production-environment"));
        await Assert.ThrowsAsync<PlatformException>(() => service.DeleteCustomerAsync(tenantId));
        await service.RequestDeleteAsync("contoso-production-environment");
        await provisioner.DeleteAsync("contoso-production-environment");
        await service.DeleteCustomerAsync(tenantId.ToUpperInvariant());
        Assert.DoesNotContain(await service.ListCustomersAsync(), c => c.Code == tenantId);

        // Copy production to a sandbox: data and companies travel along.
        var copyRequested = await service.RequestCopyAsync("production", "production-copy", EnvironmentType.Sandbox);
        Assert.Equal(EnvironmentState.Copying, copyRequested.State);
        Assert.Equal("production", copyRequested.CopiedFrom);
        Assert.Equal("default", copyRequested.CustomerCode);
        await provisioner.CopyAsync("production", "production-copy");
        var copy = Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "production-copy");
        Assert.Equal(EnvironmentState.Active, copy.Environment.State);
        await using (var session = PlatformServices.Session(provider, registry.Find("production-copy")!, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            var row = Assert.Single(await context.Set<Customer>().ToListAsync());
            Assert.Equal("Only in production", row.Name);
            var files = session.ServiceProvider.GetRequiredService<DotFoundry.Files.IFileStorage>();
            var attachment = Assert.Single(await files.AttachmentsAsync(row));
            using var reader = new StreamReader(await files.OpenReadAsync(attachment.Id));
            Assert.Equal("signed", await reader.ReadToEndAsync());
        }
        Assert.Contains("(1 files)", copy.Environment.StatusMessage);
        var blobs = provider.GetRequiredService<DotFoundry.Runtime.Storage.IBlobStore>();
        var copyPrefix = DotFoundry.Runtime.Storage.FileStorage.EnvironmentPrefix(copy.Environment.DatabaseName);
        // And the original keeps working after its connections were closed for the copy.
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            Assert.Equal(1, await context.Set<Customer>().CountAsync());
        }
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestCopyAsync("nope", "x", EnvironmentType.Sandbox));

        // Delete: it disappears from the sessions, the database and the control plane.
        await service.RequestDeleteAsync("production-copy");
        await provisioner.DeleteAsync("production-copy");
        Assert.Null(registry.Find("production-copy"));
        Assert.Empty(await blobs.ListAsync(copyPrefix).ToListAsync());
        Assert.Single(await blobs.ListAsync(DotFoundry.Runtime.Storage.FileStorage.EnvironmentPrefix(production.DatabaseName)).ToListAsync());
        Assert.DoesNotContain(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "production-copy");
        await using (var admin = new NpgsqlConnection(pg.ConnectionString))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand("select count(*) from pg_database where datname = @name", admin);
            cmd.Parameters.AddWithValue("name", copy.Environment.DatabaseName);
            Assert.Equal(0L, await cmd.ExecuteScalarAsync());
        }
        await Assert.ThrowsAsync<PlatformException>(() => service.RequestDeleteAsync("production-copy"));

        // The deleted environment's database and files go to the recycle bin; a production copy is kept the same way
        // and both are purged after the retention days.
        var snapshots = provider.GetRequiredService<EnvironmentSnapshots>();
        var trash = Assert.Single(await snapshots.ListAsync(), s => s.Kind == SnapshotKind.Trash && s.Source == copy.Environment.DatabaseName);
        Assert.Single(await blobs.ListAsync(DotFoundry.Runtime.Storage.FileStorage.EnvironmentPrefix(trash.Database)).ToListAsync());
        var backup = await snapshots.BackupAsync(production, "a test");
        Assert.Contains(await snapshots.ListAsync(), s => s.Database == backup && s.Kind == SnapshotKind.Backup && s.Reason == "a test" && s.Source == production.DatabaseName);
        await using (var session = PlatformServices.Session(provider, production, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            Assert.Equal(1, await context.Set<Customer>().CountAsync());
        }
        await snapshots.PurgeAsync(CancellationToken.None);
        Assert.Equal(3, (await snapshots.ListAsync()).Count);
        clock.Advance(TimeSpan.FromDays(8));
        await snapshots.PurgeAsync(CancellationToken.None);
        Assert.Empty(await snapshots.ListAsync());
        Assert.Empty(await blobs.ListAsync(DotFoundry.Runtime.Storage.FileStorage.EnvironmentPrefix(trash.Database)).ToListAsync());

        // Another process starts: it loads the active environments from the control plane and does not create a
        // default.
        await using var restarted = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var restartedRegistry = await PlatformServices.StartAsync(restarted);
        Assert.Equal(["acme-sandbox", "production"], restartedRegistry.Environments.Select(e => e.Name));
    }

    [Theory]
    [InlineData("acme", true)]
    [InlineData("77f3b87b-3ce3-472c-b539-8f7f349b4feb", true)]
    [InlineData("1234", true)]
    [InlineData("a", false)]
    [InlineData("-acme", false)]
    [InlineData("Acme", false)]
    [InlineData("acme_corp", false)]
    [InlineData("12345678901234567890123456789012345678901", false)]
    public void Customer_codes_accept_guids_and_short_codes(string code, bool valid)
        => Assert.Equal(valid, EnvironmentProvisioner.IsValidCustomerCode(code));

    [Theory]
    [InlineData(" Acme ", "acme")]
    [InlineData("77F3B87B-3CE3-472C-B539-8F7F349B4FEB", "77f3b87b-3ce3-472c-b539-8f7f349b4feb")]
    [InlineData("{77f3b87b-3ce3-472c-b539-8f7f349b4feb}", "77f3b87b-3ce3-472c-b539-8f7f349b4feb")]
    [InlineData("77f3b87b3ce3472cb5398f7f349b4feb", "77f3b87b-3ce3-472c-b539-8f7f349b4feb")]
    public void Customer_codes_are_normalized(string code, string expected)
        => Assert.Equal(expected, EnvironmentProvisioner.NormalizeCustomerCode(code));

    [Fact]
    public async Task Companies_are_created_and_deleted_with_their_rows()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, TimeProvider.System, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;

        await using var session = PlatformServices.Session(provider, production, "Main");
        var companies = session.ServiceProvider.GetRequiredService<CompanyService>();
        var created = await companies.CreateAsync("  Second ", null);
        Assert.Equal("Second", created.Name);
        Assert.Equal("Second", created.DisplayName);
        await Assert.ThrowsAsync<PlatformException>(() => companies.CreateAsync("Second", null));
        await Assert.ThrowsAsync<PlatformException>(() => companies.CreateAsync(new string('x', 31), null));

        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            context.Add(new Customer { No = "S001", Name = "In Second", CompanyName = "Second" });
            context.Add(new Customer { No = "S001", Name = "In Main" });
            await context.SaveChangesAsync();
        }

        // Deleting Second removes its rows and keeps Main's; the last company cannot be deleted.
        Assert.Equal(1, await companies.DeleteAsync("Second"));
        Assert.Equal(["Main"], (await companies.ListAsync()).Select(c => c.Name));
        await using (var context = await factory.CreateDbContextAsync())
        {
            context.CurrentCompany = null;
            var row = Assert.Single(await context.Set<Customer>().Where(c => c.No == "S001").ToListAsync());
            Assert.Equal("In Main", row.Name);
            // The database is shared by the class: the other test counts production rows and must not depend on order.
            context.Remove(row);
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<PlatformException>(() => companies.DeleteAsync("Main"));
        await Assert.ThrowsAsync<PlatformException>(() => companies.DeleteAsync("Nope"));
    }

    [Fact]
    public async Task Company_changes_notify_the_open_sessions_of_the_environment()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, TimeProvider.System, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Default;
        var notices = 0;
        void Count() => notices++;
        production.CompaniesChanged += Count;
        // A failing listener (a closed tab) does not stop the others or the change itself.
        void Fail() => throw new InvalidOperationException("closed circuit");
        production.CompaniesChanged += Fail;
        try
        {
            await using var session = PlatformServices.Session(provider, production, "Main");
            var companies = session.ServiceProvider.GetRequiredService<CompanyService>();

            await companies.CreateAsync("Notified", null);
            Assert.Equal(1, notices);

            var renamed = await companies.RenameAsync("Notified", "  Notified Ltd ");
            Assert.Equal("Notified Ltd", renamed.DisplayName);
            Assert.Equal("Notified Ltd", (await companies.ListAsync()).Single(c => c.Name == "Notified").DisplayName);
            Assert.Equal(2, notices);

            // A rejected change publishes nothing.
            await Assert.ThrowsAsync<PlatformException>(() => companies.CreateAsync("Notified", null));
            await Assert.ThrowsAsync<PlatformException>(() => companies.DeleteAsync("Nope"));
            Assert.Equal(2, notices);

            await companies.DeleteAsync("Notified");
            Assert.Equal(3, notices);
            Assert.DoesNotContain(await companies.ListAsync(), c => c.Name == "Notified");
        }
        finally
        {
            production.CompaniesChanged -= Count;
            production.CompaniesChanged -= Fail;
        }
    }
}
