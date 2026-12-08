using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.ControlPlane;
using Customer = Acme.Customers.Customer;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Quotas;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Organization quotas: environment counts and tiers by plan, storage measurement with its grace period and the
/// read-only environments it leads to; and everything allowed when quotas are off.
/// </summary>
public class QuotaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Plans_limit_environments_tiers_and_storage()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock,
            services => services.AddSingleton(new QuotaOptions { Enabled = true, GraceDays = 7 }), typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();
        var quotas = control.ServiceProvider.GetRequiredService<QuotaService>();
        var state = provider.GetRequiredService<QuotaState>();

        // Tiers and a plan with one sandbox, small tiers only and 1 MB of storage.
        await using (var context = registry.ControlPlane.CreateContext(control.ServiceProvider.GetRequiredService<EntityHooksInterceptor>()))
        {
            context.Add(new EnvironmentTier { Code = "s", Name = "Small", Rank = 1, MaxConnections = 5 });
            context.Add(new EnvironmentTier { Code = "l", Name = "Large", Rank = 3, MaxConnections = 40 });
            context.Add(new QuotaPlan { Code = "starter", Name = "Starter", MaxProduction = 1, MaxSandboxes = 1, MaxStorageMb = 1, MaxTierCode = "s", RequestsPerMinute = 600 });
            await context.SaveChangesAsync();
        }
        await service.SaveCustomerAsync("metered", "Metered", null);
        await quotas.SetPlanAsync("metered", "starter");
        Assert.Equal("starter", state.PlanOf("metered")!.Code);
        Assert.Null(state.PlanOf("default"));
        var unknown = await Assert.ThrowsAsync<PlatformException>(() => quotas.SetPlanAsync("metered", "gold"));
        Assert.Contains(QuotaErrors.Unknown, unknown.Message);

        // Environments: one production and one sandbox fit, a second of each does not.
        await service.RequestCreateAsync("metered", "metered-prod", EnvironmentType.Production, "Main");
        await provider.GetRequiredService<EnvironmentProvisioner>().CreateAsync("metered-prod", "Main");
        var production = await Assert.ThrowsAsync<PlatformException>(() => service.RequestCreateAsync("metered", "metered-prod-2", EnvironmentType.Production, "Main"));
        Assert.Contains(QuotaErrors.EnvironmentLimit, production.Message);
        await service.RequestCreateAsync("metered", "metered-test", EnvironmentType.Sandbox, "Main");
        var sandbox = await Assert.ThrowsAsync<PlatformException>(() => service.RequestCopyAsync("metered-prod", "metered-test-2", EnvironmentType.Sandbox));
        Assert.Contains(QuotaErrors.EnvironmentLimit, sandbox.Message);

        // Tiers: an owner up to the plan's largest, platform staff any.
        await service.SetSizeAsync("metered-prod", "s", alwaysOn: null, staff: false);
        var tier = await Assert.ThrowsAsync<PlatformException>(() => service.SetSizeAsync("metered-prod", "l", alwaysOn: null, staff: false));
        Assert.Contains(QuotaErrors.TierNotAllowed, tier.Message);
        await service.SetSizeAsync("metered-prod", "l", alwaysOn: null, staff: true);
        Assert.Equal("l", Assert.Single(await service.ListEnvironmentsAsync(), e => e.Environment.Name == "metered-prod").Environment.TierCode);

        // Storage: any environment database is over 1 MB. The first measurement starts the grace period; after it, the
        // organization only reads and deletes.
        var runtime = registry.Find("metered-prod")!;
        await using (var session = PlatformServices.Session(provider, runtime, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.Add(new Customer { No = "Q001", Name = "Before the limit" });
            await context.SaveChangesAsync();
        }
        await quotas.MeasureAsync();
        var quota = (await quotas.QuotasAsync())["metered"];
        Assert.True(quota.DatabaseBytes > 1024 * 1024);
        Assert.Equal(clock.GetUtcNow(), quota.OverLimitSince);
        Assert.False(quota.ReadOnly);
        Assert.False(state.IsReadOnly("metered"));

        clock.Advance(TimeSpan.FromDays(8));
        await quotas.MeasureAsync();
        Assert.True((await quotas.QuotasAsync())["metered"].ReadOnly);
        Assert.True(state.IsReadOnly("metered"));
        Assert.False(state.IsReadOnly("default"));
        await using (var session = PlatformServices.Session(provider, runtime, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.Add(new Customer { No = "Q002", Name = "Over the limit" });
            var blocked = await Assert.ThrowsAsync<PlatformException>(() => context.SaveChangesAsync());
            Assert.Contains(QuotaErrors.ReadOnly, blocked.Message);
        }
        await using (var session = PlatformServices.Session(provider, runtime, "Main"))
        {
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            var customer = await context.Set<Customer>().SingleAsync(c => c.No == "Q001");
            var upload = await Assert.ThrowsAsync<PlatformException>(() => session.ServiceProvider.GetRequiredService<DotFoundry.Files.IFileStorage>()
                .AttachAsync(customer, "big.txt", "text/plain", new MemoryStream("data"u8.ToArray())));
            Assert.Contains(QuotaErrors.ReadOnly, upload.Message);
        }
        await using (var session = PlatformServices.Session(provider, runtime, "Main"))
        {
            // Deleting frees space, so it is allowed; so are the platform's own tables.
            await using var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync();
            context.Remove(await context.Set<Customer>().SingleAsync(c => c.No == "Q001"));
            await context.SaveChangesAsync();
            context.Add(new DotFoundry.Runtime.JobQueue.JobQueueEntry { Id = Guid.CreateVersion7(), Job = "still-allowed" });
            await context.SaveChangesAsync();
        }

        // A larger plan: back under the limit, the organization writes again.
        await using (var context = registry.ControlPlane.CreateContext(control.ServiceProvider.GetRequiredService<EntityHooksInterceptor>()))
        {
            (await context.Set<QuotaPlan>().SingleAsync(p => p.Code == "starter")).MaxStorageMb = 100_000;
            await context.SaveChangesAsync();
        }
        await quotas.MeasureAsync();
        Assert.False(state.IsReadOnly("metered"));
        Assert.Null((await quotas.QuotasAsync())["metered"].OverLimitSince);
    }

    [Fact]
    public async Task Without_quotas_nothing_is_limited()
    {
        pg.SkipIfUnavailable();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var provider = PlatformServices.Build(pg, clock, typeof(Customer).Assembly);
        var registry = await PlatformServices.StartAsync(provider);
        await using var control = PlatformServices.Session(provider, registry.ControlPlane, company: null);
        var quotas = control.ServiceProvider.GetRequiredService<QuotaService>();
        await using (var context = registry.ControlPlane.CreateContext(control.ServiceProvider.GetRequiredService<EntityHooksInterceptor>()))
        {
            context.Add(new QuotaPlan { Code = "tiny", Name = "Tiny", MaxProduction = 1, MaxSandboxes = 1, MaxStorageMb = 1 });
            context.Add(new CustomerQuota { CustomerCode = "unmetered", PlanCode = "tiny", ReadOnly = true });
            await context.SaveChangesAsync();
        }
        await quotas.RefreshAsync();
        var state = provider.GetRequiredService<QuotaState>();
        Assert.Null(state.PlanOf("unmetered"));
        Assert.False(state.IsReadOnly("unmetered"));
        await quotas.MeasureAsync();
        var service = control.ServiceProvider.GetRequiredService<ControlPlaneService>();
        await service.SaveCustomerAsync("unmetered", "Unmetered", null);
        await service.RequestCreateAsync("unmetered", "free-one", EnvironmentType.Sandbox, "Main");
        await service.RequestCreateAsync("unmetered", "free-two", EnvironmentType.Sandbox, "Main");
        await service.RequestCreateAsync("unmetered", "free-production", EnvironmentType.Production, "Main");
        await service.RequestCreateAsync("unmetered", "free-production-2", EnvironmentType.Production, "Main");
    }
}
