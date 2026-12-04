using Acme.Customers;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>La consulta genérica de listas (filtros, orden y tramo) traducida a SQL por EF Core sobre PostgreSQL.</summary>
public class TableQueryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 8, 0, 0, TimeSpan.Zero);
    private TableMetadata Table => Model.Table(typeof(Customer));

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model, time: new FakeTimeProvider(Now));
        await pg.Synchronizer(context).SynchronizeAsync();
        if (context.Set<Customer>().Any()) return;
        context.AddRange(
            new Customer { No = "C001", Name = "Ana García", CreditLimit = 500m, Kind = CustomerKind.Person, Email = "ana@example.com", CustomerSince = new DateOnly(2026, 10, 10), LastContactAt = Now.AddHours(-2) },
            new Customer { No = "C002", Name = "Bruno Díaz", CreditLimit = 1500m, Kind = CustomerKind.Person, Blocked = true, CustomerSince = new DateOnly(2026, 9, 1), LastContactAt = Now.AddDays(-10) },
            new Customer { No = "C003", Name = "Contoso", CreditLimit = 10000m, Kind = CustomerKind.Company, Email = "sales@contoso.com", CustomerSince = new DateOnly(2025, 1, 15) },
            new Customer { No = "C004", Name = "Ayuntamiento", CreditLimit = 0m, Kind = CustomerKind.Government, Blocked = true },
            new Customer { No = "C005", Name = "Fabrikam", CreditLimit = 2500m, Kind = CustomerKind.Company, Email = "", CustomerSince = new DateOnly(2026, 10, 3) });
        await context.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<IReadOnlyList<string>> NumbersAsync(ListQuery query)
    {
        await using var context = pg.CreateContext(Model);
        var rows = await TableQuery.ToListAsync(TableQuery.Apply(context.Query(Table), Table, query, Now));
        return [.. rows.Cast<Customer>().Select(c => c.No)];
    }

    private static ListQuery Filter(string property, ListOperator op, object? value = null, object? end = null)
        => new() { Filters = [new ListFilter(property, op, value, end)] };

    [Fact]
    public async Task Text_filters_ignore_case_and_escape_wildcards()
    {
        pg.SkipIfUnavailable();
        Assert.Equal(["C001"], await NumbersAsync(Filter(nameof(Customer.Name), ListOperator.Contains, "GARCÍA")));
        Assert.Equal(["C004"], await NumbersAsync(Filter(nameof(Customer.Name), ListOperator.StartsWith, "ayu")));
        Assert.Equal(["C003"], await NumbersAsync(Filter(nameof(Customer.Email), ListOperator.EndsWith, "contoso.com")));
        Assert.Equal(["C002", "C004", "C005"], await NumbersAsync(Filter(nameof(Customer.Email), ListOperator.IsEmpty)));
        Assert.Equal(["C001", "C003"], await NumbersAsync(Filter(nameof(Customer.Email), ListOperator.IsNotEmpty)));
        Assert.Equal(["C002", "C003", "C004", "C005"], await NumbersAsync(Filter(nameof(Customer.Name), ListOperator.NotContains, "ana")));
        Assert.Empty(await NumbersAsync(Filter(nameof(Customer.Name), ListOperator.Contains, "100%")));
        Assert.Equal(["C001", "C002"], await NumbersAsync(Filter(nameof(Customer.Name), ListOperator.In, new[] { "Ana García", "Bruno Díaz" })));
    }

    [Fact]
    public async Task Number_boolean_and_enum_filters()
    {
        pg.SkipIfUnavailable();
        Assert.Equal(["C001", "C002", "C005"], await NumbersAsync(Filter(nameof(Customer.CreditLimit), ListOperator.Between, "500", 2500d)));
        Assert.Equal(["C003"], await NumbersAsync(Filter(nameof(Customer.CreditLimit), ListOperator.GreaterThan, 2500)));
        Assert.Equal(["C002", "C004"], await NumbersAsync(Filter(nameof(Customer.Blocked), ListOperator.IsTrue)));
        Assert.Equal(["C001", "C003", "C005"], await NumbersAsync(Filter(nameof(Customer.Blocked), ListOperator.IsFalse)));
        Assert.Equal(["C001", "C002"], await NumbersAsync(Filter(nameof(Customer.Kind), ListOperator.Equals, "Person")));
        Assert.Equal(["C003", "C004", "C005"], await NumbersAsync(Filter(nameof(Customer.Kind), ListOperator.In, new[] { "Company", "government" })));
        Assert.Equal(["C004"], await NumbersAsync(Filter(nameof(Customer.Kind), ListOperator.NotIn, new[] { CustomerKind.Company, CustomerKind.Person })));
    }

    [Fact]
    public async Task Date_filters_work_on_dates_and_instants()
    {
        pg.SkipIfUnavailable();
        Assert.Equal(["C001"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.DateIs, "Today")));
        Assert.Equal(["C001", "C005"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.InLast, 7d, "Days")));
        Assert.Equal(["C001", "C002", "C005"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.DateIs, "ThisYear")));
        Assert.Equal(["C003"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.Equals, new DateTime(2025, 1, 15))));
        Assert.Equal(["C002", "C005"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.Between, "2026-09-01", "2026-10-09")));
        Assert.Equal(["C004"], await NumbersAsync(Filter(nameof(Customer.CustomerSince), ListOperator.IsEmpty)));
        Assert.Equal(["C001"], await NumbersAsync(Filter(nameof(Customer.LastContactAt), ListOperator.DateIs, "Today")));
        Assert.Equal(["C001", "C002"], await NumbersAsync(Filter(nameof(Customer.LastContactAt), ListOperator.InLast, 2, "Weeks")));
        Assert.Equal(["C001"], await NumbersAsync(Filter(nameof(Customer.LastContactAt), ListOperator.Equals, new DateTime(2026, 10, 10, 6, 0, 0))));
    }

    [Fact]
    public async Task Sorting_and_paging_are_stable_thanks_to_the_primary_key()
    {
        pg.SkipIfUnavailable();
        var byKind = new ListQuery { Sort = [new ListSort(nameof(Customer.Kind)), new ListSort(nameof(Customer.CreditLimit), Descending: true)] };
        Assert.Equal(["C003", "C005", "C002", "C001", "C004"], await NumbersAsync(byKind));

        // Dos filas con el mismo valor (Blocked) salen siempre en el mismo orden, así que las páginas no se solapan.
        var byBlocked = new ListQuery { Sort = [new ListSort(nameof(Customer.Blocked))], Skip = 0, Take = 2 };
        Assert.Equal(["C001", "C003"], await NumbersAsync(byBlocked));
        Assert.Equal(["C005", "C002"], await NumbersAsync(byBlocked with { Skip = 2 }));
        Assert.Equal(["C004"], await NumbersAsync(byBlocked with { Skip = 4 }));

        await using var context = pg.CreateContext(Model);
        var filtered = TableQuery.Where(context.Query(Table), Table, [new ListFilter(nameof(Customer.Blocked), ListOperator.IsFalse)], Now);
        Assert.Equal(3, await TableQuery.CountAsync(filtered));
    }

    [Fact]
    public async Task Bad_filters_are_reported_not_translated()
    {
        pg.SkipIfUnavailable();
        await Assert.ThrowsAsync<ListQueryException>(() => NumbersAsync(Filter(nameof(Customer.CreditLimit), ListOperator.Contains, "x")));
        await Assert.ThrowsAsync<ListQueryException>(() => NumbersAsync(Filter(nameof(Customer.CreditLimit), ListOperator.Equals, "abc")));
        await Assert.ThrowsAsync<ListQueryException>(() => NumbersAsync(Filter(nameof(Customer.Kind), ListOperator.Equals, "Alien")));
    }

    [Fact]
    public void Accessor_reads_a_field_from_an_untyped_entity()
    {
        var read = TableQuery.Accessor(Table, Table.Field(nameof(Customer.CreditLimit))).Compile();
        TableEntity customer = new Customer { CreditLimit = 42m };
        Assert.Equal(42m, read(customer));
    }
}
