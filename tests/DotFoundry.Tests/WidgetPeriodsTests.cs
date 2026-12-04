using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Gráficos e indicadores por periodo (13/11/2026): agrupar por día, semana, mes, trimestre o año con los cortes en la
/// zona del usuario, series, indicador acotado al periodo con comparación y tasa, y el widget de valor calculado en C#.
/// </summary>
public class WidgetPeriodsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    private const string Source = """
        public enum Outcome { Approved, Rejected, Pending }

        [Table("decision")] public class Decision : TableEntity
        {
            [Key, AutoIncrement, Field("entry_no")] public int EntryNo { get; set; }
            [Field("decided_at")] public DateTime? DecidedAt { get; set; }
            [Field("posting_date")] public DateOnly PostingDate { get; set; }
            [Field("result")] public Outcome Result { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
            [MaxLength(20), Field("name")] public string Name { get; set; } = "";
        }

        [Caption("Monthly")] public class Monthly : ChartWidget<Decision>
        {
            protected override void Build(ChartBuilder<Decision> chart) => chart.GroupBy(d => d.DecidedAt, DatePeriod.Month).Periods(3).Series(d => d.Result).Kind(ChartKind.StackedBar);
        }
        [Caption("Weekly amount")] public class Weekly : ChartWidget<Decision>
        {
            protected override void Build(ChartBuilder<Decision> chart) => chart.GroupBy(d => d.PostingDate, DatePeriod.Week).Periods(2).Sum(d => d.Amount).Kind(ChartKind.Line);
        }
        [Caption("By result")] public class ByResult : ChartWidget<Decision>
        {
            protected override void Build(ChartBuilder<Decision> chart) => chart.GroupBy(d => d.Result).Series(d => d.Name);
        }
        [Caption("This month")] public class ThisMonth : CueWidget<Decision>
        {
            protected override void Build(CueBuilder<Decision> cue) => cue.Count().Period(d => d.DecidedAt, DatePeriod.Month).Compare(Comparison.PreviousPeriod, Better.Higher);
        }
        [Caption("Approval rate")] public class Rate : CueWidget<Decision>
        {
            protected override void Build(CueBuilder<Decision> cue) => cue.Rate(r => r.Where(d => d.Result, "Approved")).Period(d => d.DecidedAt, DatePeriod.Month);
        }
        [Caption("Amount this month")] public class AmountThisMonth : ValueWidget<decimal>
        {
            protected override System.Threading.Tasks.Task<decimal> ComputeAsync(IDataContext data, WidgetPeriod period, System.Threading.CancellationToken ct)
                => System.Threading.Tasks.Task.FromResult(System.Linq.Enumerable.Sum(System.Linq.Queryable.Select(System.Linq.Queryable.Where(data.Query<Decision>(), d => d.PostingDate >= period.StartDate && d.PostingDate < period.EndDate), d => d.Amount)));
            protected override void Build(ValueWidgetBuilder v) => v.Period(DatePeriod.Month).Compare().Reads<Decision>();
        }
        """;

    [Fact]
    public void Periods_start_on_monday_and_cut_at_midnight_in_the_users_zone()
    {
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var month = DatePeriods.Current(Now, madrid, DatePeriod.Month);
        Assert.Equal(new DateOnly(2026, 11, 1), month.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 1), month.EndDate);
        Assert.Equal(new DateTimeOffset(2026, 10, 31, 23, 0, 0, TimeSpan.Zero), month.Start);
        Assert.Equal(new DateOnly(2026, 11, 9), DatePeriods.Current(Now, madrid, DatePeriod.Week).StartDate);
        Assert.Equal(new DateOnly(2026, 10, 1), DatePeriods.Current(Now, madrid, DatePeriod.Quarter).StartDate);

        // A las 23:30 UTC del día 30 ya es 1 de diciembre en Madrid.
        Assert.Equal(new DateOnly(2026, 12, 1), DatePeriods.Current(new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero), madrid, DatePeriod.Month).StartDate);

        Assert.Equal(new DateOnly(2026, 10, 1), DatePeriods.Compared(month, Comparison.PreviousPeriod, madrid).StartDate);
        Assert.Equal(new DateOnly(2025, 11, 1), DatePeriods.Compared(month, Comparison.SamePeriodLastYear, madrid).StartDate);
        Assert.Equal([new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1)], DatePeriods.Last(Now, madrid, DatePeriod.Month, 3).Select(p => p.StartDate));
        Assert.Equal("2026-11-01..2026-11-30", DatePeriods.Filter(month));
    }

    [Theory]
    [InlineData("chart.GroupBy(d => d.Name, DatePeriod.Month)", "DF0323")]
    [InlineData("chart.GroupBy(d => d.Result).Series(d => d.Name).Kind(ChartKind.Pie)", "DF0324")]
    public void A_wrong_chart_is_rejected(string build, string code)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.periods.bad", Source + $$"""
            [Caption("Bad")] public class Bad : ChartWidget<Decision> { protected override void Build(ChartBuilder<Decision> chart) => {{build}}; }
            """))).Errors.Single();
        Assert.Equal(code, error.Code);
    }

    [Theory]
    [InlineData("""public class Bad : CueWidget<Decision> { protected override void Build(CueBuilder<Decision> cue) => cue.Period(d => d.Amount, DatePeriod.Month); }""", "DF0323")]
    [InlineData("""public class Bad : CueWidget<Decision> { protected override void Build(CueBuilder<Decision> cue) => cue.Compare(); }""", "DF0324")]
    [InlineData("""public class Bad : ValueWidget<bool> { protected override System.Threading.Tasks.Task<bool> ComputeAsync(IDataContext d, WidgetPeriod p, System.Threading.CancellationToken c) => System.Threading.Tasks.Task.FromResult(true); }""", "DF0325")]
    public void A_wrong_cue_or_value_widget_is_rejected(string declaration, string code)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.periods.badcue", Source + declaration))).Errors.Single();
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task Charts_and_cues_are_calculated_by_period_in_sql()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.periodsdb", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var clock = new FakeTimeProvider(Now);
        var factory = new Factory(pg, model);
        var service = new TableService(factory, clock);
        var decision = model.Tables.Single(t => t.Name == "decision");
        var rows = new (string At, string Day, int Result, decimal Amount, string Name)[]
        {
            ("2026-09-15T10:00:00Z", "2026-09-15", 0, 10m, "A"),
            ("2026-11-02T10:00:00Z", "2026-11-02", 0, 20m, "A"),
            ("2026-11-03T10:00:00Z", "2026-11-10", 1, 5m, "B"),
            ("2026-11-12T10:00:00Z", "2026-11-12", 0, 7m, "B"),
            ("2026-10-20T10:00:00Z", "2026-10-20", 2, 1m, "A"),
            ("2026-01-05T10:00:00Z", "2026-01-05", 0, 100m, "A"),
        };
        foreach (var (at, day, result, amount, name) in rows)
        {
            var entity = EntityTools.New(decision);
            decision.Field("DecidedAt").SetValue(entity, DateTime.Parse(at, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
            decision.Field("PostingDate").SetValue(entity, DateOnly.Parse(day));
            decision.Field("Result").SetValue(entity, Enum.ToObject(decision.Field("Result").ClrType, result));
            decision.Field("Amount").SetValue(entity, amount);
            decision.Field("Name").SetValue(entity, name);
            await service.SaveAsync(decision, entity, null);
        }
        var data = new WidgetDataService(factory, service, clock);
        WidgetMetadata Widget(string name) => model.Widgets.Single(w => w.ClrType.Name == name);

        // Por mes, los tres últimos, con una serie por resultado: septiembre, octubre (solo pendiente) y noviembre.
        var monthly = await data.ChartDataAsync(Widget("Monthly"));
        Assert.Equal([new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1)], monthly.Categories.Select(c => c.Period!.StartDate));
        var approved = monthly.Series.ToList().FindIndex(s => s.Key?.ToString() == "Approved");
        Assert.Equal([1m, 0m, 2m], monthly.Values[approved]);
        Assert.Equal(3, monthly.Series.Count);

        // Por semana de una fecha, sumando: la semana pasada (2–8 nov) y esta (9–15 nov), con 0 si no hay filas.
        var weekly = await data.ChartDataAsync(Widget("Weekly"));
        Assert.Equal([20m, 12m], weekly.Values.Single());

        // Sin periodo, con series: grupos por resultado y una serie por nombre.
        var byResult = await data.ChartDataAsync(Widget("ByResult"));
        Assert.Equal("Approved", byResult.Categories[0].Key?.ToString());
        Assert.Equal(2, byResult.Series.Count);

        // Indicador de este mes frente al anterior, y tasa de aprobación del mes.
        var cue = await data.CueValueAsync(Widget("ThisMonth"));
        Assert.Equal(3m, cue.Value);
        Assert.Equal(1m, cue.Previous);
        Assert.Equal(2m, cue.Change);
        Assert.Equal(new DateOnly(2026, 11, 1), cue.Period!.StartDate);
        var rate = await data.CueValueAsync(Widget("Rate"));
        Assert.Equal(2m / 3m, rate.Value);

        // Widget de valor: lo calcula la extensión con el periodo que le pasa el framework.
        var value = await data.ValueAsync(Widget("AmountThisMonth"));
        Assert.Equal(32m, value.Value);
        Assert.Equal(1m, value.Previous);
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
