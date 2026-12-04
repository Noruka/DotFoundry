using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>La sintaxis de filtros: el analizador, las fórmulas de fecha y los comodines.</summary>
public class FilterExpressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 15);

    private enum State { Open, Pending, [Caption("In progress")] InProgress, Closed }

    [Fact]
    public void And_binds_tighter_than_or_and_parentheses_group()
    {
        var node = FilterExpression.Parse("a|b&c", typeof(string), Now);
        var any = Assert.IsType<FilterAny>(node);
        Assert.Equal(new FilterTerm(FilterComparison.Equal, "a"), any.Items[0]);
        var all = Assert.IsType<FilterAll>(any.Items[1]);
        Assert.Equal(2, all.Items.Count);

        var grouped = Assert.IsType<FilterAll>(FilterExpression.Parse("(10..20|50)&<>15", typeof(decimal), Now));
        Assert.IsType<FilterAny>(grouped.Items[0]);
        Assert.Equal(new FilterTerm(FilterComparison.NotEqual, 15m), grouped.Items[1]);
    }

    [Fact]
    public void Terms_cover_the_business_central_operators()
    {
        Assert.Equal(new FilterTerm(FilterComparison.Range, 1000m, 5000m), FilterExpression.Parse("1000..5000", typeof(int), Now));
        Assert.Equal(new FilterTerm(FilterComparison.GreaterOrEqual, 10m), FilterExpression.Parse("10..", typeof(int), Now));
        Assert.Equal(new FilterTerm(FilterComparison.LessOrEqual, 10m), FilterExpression.Parse("..10", typeof(int?), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Less, 10m), FilterExpression.Parse("<10", typeof(decimal), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Empty), FilterExpression.Parse("''", typeof(string), Now));
        Assert.Equal(new FilterTerm(FilterComparison.NotEmpty), FilterExpression.Parse("<>''", typeof(string), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Like, "A*"), FilterExpression.Parse("@A*", typeof(string), Now));
        Assert.IsType<FilterNot>(FilterExpression.Parse("<>*x?", typeof(string), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Equal, true), FilterExpression.Parse("Yes", typeof(bool), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Equal, "InProgress"), FilterExpression.Parse("in progress", typeof(State), Now));
        Assert.Equal(new FilterTerm(FilterComparison.NotEqual, "Closed"), FilterExpression.Parse("<>Closed", typeof(State?), Now));
    }

    [Fact]
    public void Quotes_keep_the_syntax_characters_as_text()
    {
        Assert.Equal(new FilterTerm(FilterComparison.Equal, "A|B"), FilterExpression.Parse("'A|B'", typeof(string), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Equal, "O'Neil"), FilterExpression.Parse("'O''Neil'", typeof(string), Now));
        Assert.Equal(new FilterTerm(FilterComparison.Like, @"50\*%*"), FilterExpression.Parse("'50*%'*", typeof(string), Now));
        Assert.Equal(@"50*\%%", Wildcards.ToLike(@"50\*%*"));
        Assert.True(Wildcards.IsMatch("50*% off", Wildcards.ToRegex(@"50\*%*")));
        Assert.False(Wildcards.IsMatch("500% off", Wildcards.ToRegex(@"50\*%*")));
        Assert.True(Wildcards.IsMatch("Printer jam", Wildcards.ToRegex("print?? *")));
    }

    [Theory]
    [InlineData("t", "2026-10-15")]
    [InlineData("TODAY", "2026-10-15")]
    [InlineData("w", "2026-10-15")]
    [InlineData("-7D", "2026-10-08")]
    [InlineData("t+1M", "2026-11-15")]
    [InlineData("CM", "2026-10-31")]
    [InlineData("-CM", "2026-10-01")]
    [InlineData("CW", "2026-10-18")]
    [InlineData("-CW", "2026-10-12")]
    [InlineData("CM+1D", "2026-11-01")]
    [InlineData("-CQ", "2026-10-01")]
    [InlineData("CQ", "2026-12-31")]
    [InlineData("-CY", "2026-01-01")]
    [InlineData("1Q", "2027-01-15")]
    [InlineData("-1Y", "2025-10-15")]
    public void Date_tokens_and_formulas_are_relative_to_today(string text, string expected)
    {
        var node = FilterExpression.Parse(text, typeof(DateOnly), Now, out var relative);
        Assert.True(relative);
        Assert.Equal(new FilterTerm(FilterComparison.Equal, DateOnly.Parse(expected)), node);
    }

    [Fact]
    public void A_written_date_is_not_relative()
    {
        var node = FilterExpression.Parse("2026-10-01..t", typeof(DateTimeOffset), Now, out var relative);
        Assert.True(relative);
        Assert.Equal(new FilterTerm(FilterComparison.Range, new DateOnly(2026, 10, 1), Today), node);
        FilterExpression.Parse("2026-10-01", typeof(DateOnly), Now, out relative);
        Assert.False(relative);
    }

    [Theory]
    [InlineData("(a", typeof(string), "not closed")]
    [InlineData("a)", typeof(string), "without its")]
    [InlineData("'a", typeof(string), "quote")]
    [InlineData("a|", typeof(string), "missing")]
    [InlineData("..", typeof(int), "at least one end")]
    [InlineData("1..x", typeof(decimal), "not a number")]
    [InlineData("<Open", typeof(State), "Comparisons")]
    [InlineData("Maybe", typeof(bool), "Yes or No")]
    [InlineData("Lost", typeof(State), "In progress")]
    [InlineData("1*", typeof(int), "wildcards")]
    [InlineData("yesterday", typeof(DateOnly), "not a date")]
    public void Explains_what_is_wrong(string text, Type type, string message)
    {
        var problem = FilterExpression.Validate(text, type);
        Assert.NotNull(problem);
        Assert.Contains(message, problem);
    }
}

/// <summary>Los filtros con la sintaxis de filtros en consultas reales y en los campos calculados (FlowFilter con filtros, fechas relativas y campos FlowFilter).</summary>
public class FilterQueryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);

    private const string Source = """
        public enum TicketState { Open, Pending, [Caption("In progress")] InProgress, Closed }

        [Table("account")] public class Account : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("date_filter"), FlowFilterField] public DateOnly? DateFilter { get; set; }

            [Field("open_tickets"), FlowField(FlowMethod.Count, typeof(Ticket))]
            [FlowFilter(nameof(Ticket.AccountNo), Field = nameof(No))]
            [FlowFilter(nameof(Ticket.State), Filter = "Open|Pending|In progress")]
            public int OpenTickets { get; set; }

            [Field("overdue"), FlowField(FlowMethod.Count, typeof(Ticket))]
            [FlowFilter(nameof(Ticket.AccountNo), Field = nameof(No))]
            [FlowFilter(nameof(Ticket.State), Filter = "<>Closed")]
            [FlowFilter(nameof(Ticket.DueDate), Filter = "..t-1D")]
            public int Overdue { get; set; }

            [Field("amount_in_period"), FlowField(FlowMethod.Sum, typeof(Ticket), nameof(Ticket.Amount))]
            [FlowFilter(nameof(Ticket.AccountNo), Field = nameof(No))]
            [FlowFilter(nameof(Ticket.DueDate), Field = nameof(DateFilter))]
            public decimal AmountInPeriod { get; set; }
        }

        [Table("ticket")] public class Ticket : TableEntity
        {
            [Key, Field("no")] public int No { get; set; }
            [MaxLength(20), Field("account_no")] public string AccountNo { get; set; } = "";
            [MaxLength(80), Field("title")] public string? Title { get; set; }
            [Field("state")] public TicketState State { get; set; }
            [Field("due_date")] public DateOnly? DueDate { get; set; }
            [Field("amount")] public decimal Amount { get; set; }
        }
        """;

    [Fact]
    public void Flow_filter_fields_have_no_column_and_bad_filters_are_rejected()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt", Source));
        var account = model.Tables.Single(t => t.Name == "account");
        var dateFilter = account.Field("DateFilter");
        Assert.True(dateFilter.IsFlowFilter);
        Assert.DoesNotContain(dateFilter, account.StoredFields);
        Assert.Equal([dateFilter], account.FlowFilterFields);
        Assert.Equal("Open|Pending|In progress", account.Field("OpenTickets").Flow!.Filters[1].Filter);

        var bad = Source.Replace("Filter = \"<>Closed\"", "Filter = \"<Closed\"");
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt.bad", bad)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidFilter && e.Message.Contains("<Closed"));

        var required = Source.Replace("public DateOnly? DateFilter", "public DateOnly DateFilter");
        error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt.req", required)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidFilter && e.Message.Contains("nullable"));

        var both = Source.Replace("Filter = \"<>Closed\"", "Filter = \"<>Closed\", Const = 1");
        error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt.both", both)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidFlowField);
    }

    [Theory]
    [InlineData("""public class Tickets : ListPage<Ticket> { protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.Title); list.View("Late", v => v.Where(t => t.DueDate, "yesterday")); } }""", "View 'Late'")]
    [InlineData("""public class Tickets : ListPage<Ticket> { protected override void Build(ListBuilder<Ticket> list) { list.Column(t => t.Title); list.View("Open", v => v.Where(t => t.State, "Open")); list.View("open", v => v.Where(t => t.State, "Pending")); } }""", "two views")]
    [InlineData("""public class Accounts : ListPage<Account> { protected override void Build(ListBuilder<Account> list) { list.Column(a => a.DateFilter); } }""", "FlowFilter field")]
    [InlineData("""[Caption("Late")] public class Late : CueWidget<Ticket> { protected override void Build(CueBuilder<Ticket> cue) => cue.Where(t => t.Amount, "<t"); }""", "Widget 'Late'")]
    public void Views_widgets_and_pages_check_their_filters(string declaration, string message)
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt.pages", Source + declaration)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidFilter && e.Message.Contains(message));
    }

    [Fact]
    public void Views_are_compiled_with_their_filters()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.flt.views", Source + """
            public class Tickets : ListPage<Ticket>
            {
                protected override void Build(ListBuilder<Ticket> list)
                {
                    list.Column(t => t.Title);
                    list.View("Overdue", v => v.Where(t => t.State, "<>Closed").Where(t => t.DueDate, "..t-1D"));
                }
            }
            """));
        var view = Assert.Single(model.Pages.Single(p => p.ClrType.Name == "Tickets").Layout.Views);
        Assert.Equal("Overdue", view.Caption);
        Assert.Equal(["<>Closed", "..t-1D"], view.Filters.Select(f => f.Value));
    }

    [Fact]
    public async Task Filters_with_the_business_central_syntax_query_postgres()
    {
        pg.SkipIfUnavailable();
        var (service, _, ticket) = await SeedAsync("t.fltq");

        async Task<int[]> Tickets(string field, string filter)
        {
            var page = await service.ListAsync(ticket, new ListQuery { Filters = [ListFilter.Of(field, filter)], Sort = [new ListSort("No")] });
            return [.. page.Items.Select(i => (int)ticket.Field("No").GetValue(i)!)];
        }

        Assert.Equal(new[] { 1, 5 }, await Tickets("Title", "*printer*"));
        Assert.Equal(new[] { 1, 5 }, await Tickets("Title", "print?? *"));
        Assert.Equal(new[] { 2, 3, 4 }, await Tickets("Title", "<>*printer*"));
        Assert.Equal(new[] { 4 }, await Tickets("Title", "''"));
        Assert.Equal(new[] { 2 }, await Tickets("Title", "A..M"));
        Assert.Equal(new[] { 1, 2 }, await Tickets("State", "Open|Pending"));
        Assert.Equal(new[] { 2, 4 }, await Tickets("State", "<>Closed&<>Open"));
        Assert.Equal(new[] { 4 }, await Tickets("State", "In progress"));
        Assert.Equal(new[] { 1, 3, 4 }, await Tickets("DueDate", "<t"));
        Assert.Equal(new[] { 1, 2, 4 }, await Tickets("DueDate", "-CM..CM"));
        Assert.Equal(new[] { 1, 4 }, await Tickets("DueDate", "t-1W..t"));
        Assert.Equal(new[] { 5 }, await Tickets("DueDate", "''"));
        Assert.Equal(new[] { 1, 3, 4 }, await Tickets("Amount", "10|30..40"));
        Assert.Equal(new[] { 1, 2 }, await Tickets("Amount", "(10..20|50)&<>50"));
        Assert.Equal(new[] { 1, 5 }, await Tickets("No", "1|5"));

        var wrong = await Assert.ThrowsAsync<ListQueryException>(() => Tickets("Amount", "1..x"));
        Assert.Contains("not a number", wrong.Message);
    }

    [Fact]
    public async Task Flow_fields_use_filters_relative_dates_and_flow_filter_fields()
    {
        pg.SkipIfUnavailable();
        var (service, account, _) = await SeedAsync("t.fltf");

        async Task<IReadOnlyList<TableEntity>> Accounts(params ListFilter[] filters)
            => (await service.ListAsync(account, new ListQuery { Filters = filters, Sort = [new ListSort("No")] })).Items;
        object? Get(TableEntity row, string field) => account.Field(field).GetValue(row);

        var all = await Accounts();
        Assert.Equal([2, 1], all.Select(a => Get(a, "OpenTickets")));
        Assert.Equal([1, 1], all.Select(a => Get(a, "Overdue")));
        Assert.Equal([60m, 90m], all.Select(a => Get(a, "AmountInPeriod")));

        // «Filter totals by»: el filtro del campo FlowFilter cambia los totales, no las filas.
        var october = await Accounts(ListFilter.Of("DateFilter", "-CM..CM"));
        Assert.Equal(2, october.Count);
        Assert.Equal([30m, 40m], october.Select(a => Get(a, "AmountInPeriod")));
        var single = await Accounts(new ListFilter("DateFilter", ListOperator.Equals, new DateOnly(2026, 10, 14)));
        Assert.Equal([0m, 40m], single.Select(a => Get(a, "AmountInPeriod")));

        // Y se puede filtrar por el campo calculado con la misma sintaxis.
        var busy = await Accounts(ListFilter.Of("OpenTickets", ">1"));
        Assert.Equal(["A1"], busy.Select(a => Get(a, "No")));
    }

    [Fact]
    public async Task Widgets_and_actions_filter_by_calculated_fields()
    {
        pg.SkipIfUnavailable();
        var (service, account, _) = await SeedAsync("t.fltw", """
            [Caption("Busy")] public class BusyAccounts : CueWidget<Account> { protected override void Build(CueBuilder<Account> cue) => cue.Where(a => a.OpenTickets, ">1"); }
            [Caption("By name")] public class BusyByName : ChartWidget<Account> { protected override void Build(ChartBuilder<Account> chart) => chart.GroupBy(a => a.Name).Where(a => a.Overdue, ">0"); }
            public class Accounts : ListPage<Account>
            {
                protected override void Build(ListBuilder<Account> list) => list.Column(a => a.No);
                [PageAction("Rename")] public void Rename(System.Linq.IQueryable<Account> selected) { foreach (var a in selected) a.Name += "!"; }
            }
            """);
        var model = _model!;
        var data = new WidgetDataService(new Factory(pg, model), service, new FakeTimeProvider(Now));
        Assert.Equal(1, await data.CueAsync(model.Widgets.Single(w => w.ClrType.Name == "BusyAccounts")));
        Assert.Equal(["Alpha", "Beta"], (await data.ChartAsync(model.Widgets.Single(w => w.ClrType.Name == "BusyByName"))).Select(g => g.Key).Order());

        // «Seleccionar todo» con la lista filtrada por un campo calculado: la acción recibe esas filas.
        var list = model.Pages.Single(p => p.Table == account);
        var runner = new PageActionRunner(new Factory(pg, model), new DevelopmentUser(), new AllowAllActions(), new FakeTimeProvider(Now));
        await runner.RunAsync(list, list.FindAction("Rename")!, new ActionTarget([ListFilter.Of("OpenTickets", ">1")], 1));
        Assert.Equal(["Alpha!", "Beta"], (await service.ListAsync(account, new ListQuery { Sort = [new ListSort("No")] })).Items.Select(a => account.Field("Name").GetValue(a)));
    }

    private MetadataModel? _model;

    private async Task<(TableService Service, TableMetadata Account, TableMetadata Ticket)> SeedAsync(string id, string extra = "")
    {
        var model = _model = MetadataCompiler.Compile(DynamicAssembly.Compile(id, Source + extra));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var service = new TableService(new Factory(pg, model), new FakeTimeProvider(Now));
        var account = model.Tables.Single(t => t.Name == "account");
        var ticket = model.Tables.Single(t => t.Name == "ticket");
        await service.SaveAsync(account, Row(account, ("No", "A1"), ("Name", "Alpha")), null);
        await service.SaveAsync(account, Row(account, ("No", "A2"), ("Name", "Beta")), null);
        var state = ticket.Field("State").ClrType;
        (int No, string Account, string? Title, string State, DateOnly? Due, decimal Amount)[] rows =
        [
            (1, "A1", "Printer jam", "Open", new DateOnly(2026, 10, 10), 10m),
            (2, "A1", "Login fails", "Pending", new DateOnly(2026, 10, 20), 20m),
            (3, "A1", "Old (fixed)", "Closed", new DateOnly(2026, 9, 1), 30m),
            (4, "A2", null, "InProgress", new DateOnly(2026, 10, 14), 40m),
            (5, "A2", "printer toner", "Closed", null, 50m),
        ];
        foreach (var r in rows)
            await service.SaveAsync(ticket, Row(ticket, ("No", r.No), ("AccountNo", r.Account), ("Title", r.Title), ("State", Enum.Parse(state, r.State)), ("DueDate", r.Due), ("Amount", r.Amount)), null);
        return (service, account, ticket);
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).Property.SetValue(entity, value);
        return entity;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
