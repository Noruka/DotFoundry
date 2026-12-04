using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northwind.Crm;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.NumberSeries;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Tablas de configuración y series numéricas (Shiruka, 15/10/2026, puntos 14 y 8 del plan SaaS): metadatos y aritmética.</summary>
public class NumberSeriesCompilerTests
{
    [Theory]
    [InlineData("INV-0009", 1, "INV-0010")]
    [InlineData("A99", 1, "A100")]
    [InlineData("2026-001-X", 10, "2026-011-X")]
    [InlineData("OPP-00001", 1, "OPP-00002")]
    public void Increment_works_like_IncStr(string from, int by, string expected) => Assert.Equal(expected, NumberText.Increment(from, by));

    [Fact]
    public void Numbers_compare_by_value_within_the_same_prefix()
    {
        Assert.True(NumberText.Compare("A9", "A10") < 0);
        Assert.True(NumberText.Compare("INV-0100", "INV-0099") > 0);
        Assert.Equal(0, NumberText.Compare("X-001", "X-001"));
        Assert.Throws<PlatformException>(() => NumberText.Increment("ABC", 1));
    }

    [Fact]
    public void Setup_tables_and_numbered_fields_compile_and_leave_the_key_to_the_platform()
    {
        var model = MetadataCompiler.Compile(typeof(NoSeries).Assembly, typeof(Account).Assembly);
        var setup = model.Table(typeof(CrmSetup));
        Assert.True(setup.IsSetup);
        Assert.Equal(["PrimaryKey"], setup.BusinessKey.Select(f => f.Property.Name));
        Assert.Empty(setup.KeyToFill);
        var account = model.Table(typeof(Account));
        var no = account.Field(nameof(Account.No));
        Assert.Equal((setup, nameof(CrmSetup.AccountNos)), (no.NumberSeries!.Setup, no.NumberSeries.SetupField.Property.Name));
        Assert.Empty(account.KeyToFill);
        // [NoSeriesCode] es una relación con dotfoundry.no_series (si la plataforma está en el modelo).
        Assert.Equal(model.Table(typeof(NoSeries)), setup.Field(nameof(CrmSetup.AccountNos)).Relation!.Table);
        Assert.True(model.FindPage(typeof(CrmSetupPage).FullName!) is { Kind: DotFoundry.Pages.PageKind.Card });
    }

    [Theory]
    [InlineData("""[Table("my_setup")] public class MySetup : SetupTable { [Key, MaxLength(10), Field("code")] public string Code { get; set; } = ""; }""", "DF0080")]
    [InlineData("""
        [Table("my_setup")] public class MySetup : SetupTable { [MaxLength(10), Field("nos")] public string Nos { get; set; } = ""; [Field("count")] public int Count { get; set; } }
        [Table("doc")] public class Doc : TableEntity { [Key, Field("no"), NumberSeries(typeof(MySetup), nameof(MySetup.Nos))] public int No { get; set; } }
        """, "DF0081")]
    [InlineData("""
        [Table("my_setup")] public class MySetup : SetupTable { [Field("count")] public int Count { get; set; } }
        [Table("doc")] public class Doc : TableEntity { [Key, MaxLength(20), Field("no"), NumberSeries(typeof(MySetup), nameof(MySetup.Count))] public string No { get; set; } = ""; }
        """, "DF0081")]
    [InlineData("""
        [Table("other")] public class Other : TableEntity { [Key, MaxLength(10), Field("nos")] public string Nos { get; set; } = ""; }
        [Table("doc")] public class Doc : TableEntity { [Key, MaxLength(20), Field("no"), NumberSeries(typeof(Other), nameof(Other.Nos))] public string No { get; set; } = ""; }
        """, "DF0081")]
    [InlineData("""
        [Table("my_setup")] public class MySetup : SetupTable { [MaxLength(10), Field("nos")] public string Nos { get; set; } = ""; }
        [Table("doc")] public class Doc : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; [MaxLength(20), Field("ref"), NumberSeries(typeof(MySetup), nameof(MySetup.Nos))] public string Ref { get; set; } = ""; }
        """, "DF0081")]
    public void Invalid_setup_tables_and_number_series_are_reported(string code, string expected)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.series", code, assemblyName: "Series" + Guid.NewGuid().ToString("N")))).Errors.First();
        Assert.Equal(expected, error.Code);
    }
}

/// <summary>Series numéricas contra PostgreSQL: el servicio, la numeración al insertar y la configuración de una sola fila.</summary>
public class NumberSeriesRuntimeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(NoSeries).Assembly);

    private async Task<PlatformDbContext> FreshAsync(string series, params NoSeriesLine[] lines)
    {
        var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
        await context.Set<NoSeries>().Where(s => s.Code == series).ExecuteDeleteAsync();
        context.Data.Add(new NoSeries { Code = series, Description = series, DateOrder = true });
        foreach (var line in lines) context.Data.Add(line);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return context;
    }

    private Factory Contexts => new(pg, Model);

    [Fact]
    public async Task Numbers_follow_the_line_for_the_date_and_stop_at_the_end()
    {
        pg.SkipIfUnavailable();
        await using (await FreshAsync("INV",
            new NoSeriesLine { SeriesCode = "INV", StartingNo = "INV-2026-001", EndingNo = "INV-2026-003" },
            new NoSeriesLine { SeriesCode = "INV", StartingDate = new DateOnly(2027, 1, 1), StartingNo = "INV-2027-001" })) { }

        await using var scope = await UnitOfWorkScope.BeginAsync(Contexts);
        var numbers = new NumberSeriesService(scope.Context);
        var day = new DateOnly(2026, 10, 15);
        Assert.Equal("INV-2026-001", await numbers.PeekNextNoAsync("INV", day));
        Assert.Equal("INV-2026-001", await numbers.GetNextNoAsync("INV", day));
        Assert.Equal("INV-2026-002", await numbers.GetNextNoAsync("INV", day));
        // La línea de 2027 manda a partir de su fecha.
        Assert.Equal("INV-2027-001", await numbers.GetNextNoAsync("INV", new DateOnly(2027, 2, 1)));
        // Orden de fecha: en una línea ya usada el 15/10 no se numera con una fecha anterior.
        var order = await Assert.ThrowsAsync<PlatformException>(() => numbers.GetNextNoAsync("INV", day.AddDays(-1)));
        Assert.Contains("on a date before 2026-10-15", order.Message);
        await Assert.ThrowsAsync<PlatformException>(() => numbers.GetNextNoAsync("NOPE"));
        await scope.CompleteAsync();
    }

    [Fact]
    public async Task The_last_number_closes_the_line_and_manual_numbers_need_the_flag()
    {
        pg.SkipIfUnavailable();
        await using (await FreshAsync("END", new NoSeriesLine { SeriesCode = "END", StartingNo = "E1", EndingNo = "E2" })) { }
        await using var scope = await UnitOfWorkScope.BeginAsync(Contexts);
        var numbers = new NumberSeriesService(scope.Context);
        Assert.Equal("E1", await numbers.GetNextNoAsync("END"));
        Assert.Equal("E2", await numbers.GetNextNoAsync("END"));
        var closed = await Assert.ThrowsAsync<PlatformException>(() => numbers.GetNextNoAsync("END"));
        Assert.Contains("cannot assign new numbers", closed.Message);
        var manual = await Assert.ThrowsAsync<PlatformException>(() => numbers.TestManualAsync("END"));
        Assert.Contains("activate Manual Nos.", manual.Message);
        Assert.True(await numbers.AreRelatedAsync("END", "END"));
        Assert.False(await numbers.AreRelatedAsync("END", "OTHER"));
    }

    [Fact]
    public async Task Without_gaps_a_rollback_returns_the_number_and_a_second_user_waits()
    {
        pg.SkipIfUnavailable();
        await using (await FreshAsync("GAP", new NoSeriesLine { SeriesCode = "GAP", StartingNo = "G001" })) { }

        await using (var rolledBack = await UnitOfWorkScope.BeginAsync(Contexts))
            Assert.Equal("G001", await new NumberSeriesService(rolledBack.Context).GetNextNoAsync("GAP"));
        // Sin completar el ámbito se revierte: el número vuelve a estar libre.
        await using var first = await UnitOfWorkScope.BeginAsync(Contexts);
        Assert.Equal("G001", await new NumberSeriesService(first.Context).GetNextNoAsync("GAP"));
        await first.Context.SaveChangesAsync();

        // Otro usuario espera a que el primero confirme (la línea está bloqueada) y toma el siguiente.
        var second = Task.Run(async () =>
        {
            await using var scope = await UnitOfWorkScope.BeginAsync(Contexts);
            var no = await new NumberSeriesService(scope.Context).GetNextNoAsync("GAP");
            await scope.CompleteAsync();
            return no;
        });
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);
        await first.CompleteAsync();
        Assert.Equal("G002", await second.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task With_allow_gaps_the_number_is_taken_even_if_the_transaction_rolls_back()
    {
        pg.SkipIfUnavailable();
        await using (await FreshAsync("FAST", new NoSeriesLine { SeriesCode = "FAST", StartingNo = "F1", AllowGaps = true })) { }
        await using (var rolledBack = await UnitOfWorkScope.BeginAsync(Contexts))
            Assert.Equal("F1", await new NumberSeriesService(rolledBack.Context).GetNextNoAsync("FAST"));
        await using var scope = await UnitOfWorkScope.BeginAsync(Contexts);
        Assert.Equal("F2", await new NumberSeriesService(scope.Context).GetNextNoAsync("FAST"));
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}

/// <summary>Numeración y configuración de la muestra del CRM en un entorno completo.</summary>
public class NumberSeriesSampleTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Crm_accounts_and_opportunities_are_numbered_from_the_setup_series()
    {
        pg.SkipIfUnavailable();
        var provider = PlatformServices.Build(pg, TimeProvider.System, typeof(Account).Assembly);
        await using var _ = provider;
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using var session = PlatformServices.Session(provider, production, "Main");
        var model = production.Models.Current;
        var tables = session.ServiceProvider.GetRequiredService<TableService>();
        var accounts = model.Table(typeof(Account));

        // La instalación creó las series y la configuración; los datos de partida llevan número escrito (Manual Nos.).
        var setup = (CrmSetup)(await tables.ListAsync(model.Table(typeof(CrmSetup)), new ListQuery())).Items.Single();
        Assert.Equal(("NW-ACC", "NW-OPP", ""), (setup.AccountNos, setup.OpportunityNos, setup.PrimaryKey));

        // Una cuenta nueva sin número toma el siguiente de la serie, también por TableService (la ficha).
        var first = (Account)(await tables.SaveAsync(accounts, new Account { Name = "Adventure Works" }, null)).Entity;
        var second = (Account)(await tables.SaveAsync(accounts, new Account { Name = "Wide World" }, null)).Entity;
        Assert.Equal(("NW-5000", "NW-5001"), (first.No, second.No));

        // Escrita a mano, solo si la serie lo admite.
        await using (var context = await session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync())
        {
            await context.Set<NoSeries>().Where(s => s.Code == "NW-ACC").ExecuteUpdateAsync(s => s.SetProperty(x => x.ManualNos, false));
        }
        var manual = await Assert.ThrowsAsync<FieldValidationException>(() => tables.SaveAsync(accounts, new Account { No = "MY-1", Name = "Manual" }, null));
        Assert.Equal(nameof(Account.No), manual.FieldName);

        // Dos filas nuevas en la misma transacción (IDataContext.Add numera al añadir y no chocan).
        await using (var scope = await UnitOfWorkScope.BeginAsync(session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>()))
        {
            scope.Context.Data.Add(new Account { Name = "A" });
            scope.Context.Data.Add(new Account { Name = "B" });
            await scope.CompleteAsync();
        }
        var numbered = (await tables.ListAsync(accounts, new ListQuery { Filters = [new ListFilter(nameof(Account.Name), ListOperator.In, new object[] { "A", "B" })] })).Items.Cast<Account>().Select(a => a.No).Order();
        Assert.Equal(["NW-5002", "NW-5003"], numbered);

        // La acción «New opportunity» ya no compone el número: lo da la serie, y el cierre sale de la configuración.
        var runner = session.ServiceProvider.GetRequiredService<PageActionRunner>();
        var card = model.FindPage(typeof(AccountCard).FullName!)!;
        var outcome = await runner.RunAsync(card, card.FindAction("NewOpportunity")!, ActionTarget.Rows(accounts, [first.SystemId]));
        Assert.Single(outcome.Opens);
        var opportunity = (Opportunity)(await tables.ListAsync(model.Table(typeof(Opportunity)), new ListQuery { Filters = [new ListFilter(nameof(Opportunity.AccountNo), ListOperator.Equals, "NW-5000")] })).Items.Single();
        Assert.Equal("OPP-00001", opportunity.No);

        // Sin serie en la configuración, el error que lo explica.
        setup.AccountNos = null;
        await tables.SaveAsync(model.Table(typeof(CrmSetup)), setup, (await tables.FindAsync(model.Table(typeof(CrmSetup)), setup.SystemId))!.Version);
        var missing = await Assert.ThrowsAsync<FieldValidationException>(() => tables.SaveAsync(accounts, new Account { Name = "No series" }, null));
        Assert.Contains("Account Nos. must have a value in CRM Setup", missing.Message);
    }

    [Fact]
    public async Task A_setup_row_is_created_on_first_read_and_stays_single()
    {
        pg.SkipIfUnavailable();
        var provider = PlatformServices.Build(pg, TimeProvider.System, typeof(Account).Assembly);
        await using var _ = provider;
        var registry = await PlatformServices.StartAsync(provider);
        var production = registry.Environments.Single(e => e.Name == "production");
        await using (var admin = PlatformServices.Session(provider, production, company: null))
            await admin.ServiceProvider.GetRequiredService<CompanyService>().CreateAsync("Setup Co", "Setup Co");
        await using var session = PlatformServices.Session(provider, production, "Setup Co");
        var factory = session.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using (var scope = await UnitOfWorkScope.BeginAsync(factory))
        {
            var setup = await scope.Context.Data.SetupAsync<CrmSetup>();
            Assert.Same(setup, await scope.Context.Data.SetupAsync<CrmSetup>());
            setup.DefaultCloseMonths = 3;
            await scope.CompleteAsync();
        }
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(3, (await check.Set<CrmSetup>().SingleAsync()).DefaultCloseMonths);
    }
}
