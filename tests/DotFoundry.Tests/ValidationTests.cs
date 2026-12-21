using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Field rules and change reactions declared with <see cref="IValidations{TEntity}"/> and
/// <see cref="DotFoundry.Pages.IPageValidations{TEntity}"/>: the built-in checks, conditions, dependent fields, table
/// extensions, page rules, warnings, the order on a field change, and every error reported together on save.
/// </summary>
public class ValidationTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly byte[] PackageImage = DynamicAssembly.CompileBytes("t.valid", """
        namespace Valid;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Microsoft.EntityFrameworkCore;
        using DotFoundry.Events;

        public static class Trace { public static readonly List<string> Steps = new(); }

        [Table("plan")]
        public class Plan : TableEntity
        {
            [Key, MaxLength(10)] public string Code { get; set; } = "";
        }

        [Table("customer")]
        public class Customer : TableEntity, IValidations<Customer>
        {
            [Key, MaxLength(10)] public string Code { get; set; } = "";
            [MaxLength(50)] public string Name { get; set; } = "";
            [MaxLength(80)] public string? Email { get; set; }
            [MaxLength(10)] public string Country { get; set; } = "";
            [MaxLength(10)] public string? PostCode { get; set; }
            [MaxLength(10)] public string? PlanCode { get; set; }
            public decimal CreditLimit { get; set; }
            public decimal Discount { get; set; }
            public DateOnly? StartDate { get; set; }
            public DateOnly? EndDate { get; set; }

            public static void Validations(ValidationBuilder<Customer> v)
            {
                v.RuleFor(x => x.Name).NotEmpty().MaximumLength(30);
                v.RuleFor(x => x.Email).EmailAddress();
                v.RuleFor(x => x.CreditLimit).InclusiveBetween(0m, 10000m);
                v.RuleFor(x => x.Discount).LessThanOrEqualTo(50m).WithSeverity(Severity.Warning);
                v.RuleFor(x => x.PostCode).Matches("^[0-9]{5}$").When(x => x.Country == "ES").WithMessage("Spanish post codes have five digits.");
                v.RuleFor(x => x.EndDate).Must((x, end) => end is null || x.StartDate is null || end >= x.StartDate)
                    .WithMessage(x => $"The end date cannot be before {x.StartDate}.").DependsOn(x => x.StartDate);
                v.RuleFor(x => x.PlanCode).MustAsync(async (x, code, data, ct) => code is null || await data.Query<Plan>().AnyAsync(p => p.Code == code, ct))
                    .WithMessage("The plan does not exist.");
                v.OnChange(x => x.Country, x => { x.Country = x.Country.ToUpperInvariant(); Trace.Steps.Add("OnChange"); });
            }
        }

        [Page]
        public class CustomerCard : CardPage<Customer>, IPageValidations<Customer>
        {
            protected override void Build(CardBuilder<Customer> card) => card.Group("General", g => { g.Field(c => c.Code); g.Field(c => c.Name); g.Field(c => c.Country); g.Field(c => c.CreditLimit); });

            public static void Validations(ValidationBuilder<Customer> v)
            {
                v.RuleFor(x => x.CreditLimit).MustAsync((x, limit, page) => Task.FromResult(limit != 666m)).WithMessage("The page refuses that limit.");
                v.OnChange(x => x.Country, (x, page) => Trace.Steps.Add("PageOnChange:" + x.Country));
            }
        }

        public class CustomerSubscribers
        {
            [EventSubscriber<Customer>(TableEvent.OnBeforeValidate, Field = nameof(Customer.Country))]
            public void Before(Customer customer) => Trace.Steps.Add("Before:" + customer.Country);

            [EventSubscriber<Customer>(TableEvent.OnAfterValidate, Field = nameof(Customer.Country))]
            public void After(Customer customer) => Trace.Steps.Add("After:" + customer.Country);
        }
        """, "Valid");

    private static readonly Assembly Package = DynamicAssembly.Load(PackageImage, "Valid");

    // A table extension is another extension: it adds a field and a rule to a field of the base table.
    private static readonly Assembly Loyalty = new ResolvingLoadContext(Package).LoadFromStream(new MemoryStream(DynamicAssembly.CompileBytes("t.validloyalty", """
        namespace Loyalty;
        using Valid;

        [ExtendsTable<Customer>]
        public class CustomerLoyalty : TableExtension<Customer>, IValidations<CustomerLoyalty>
        {
            public int Points { get; set; }

            public static void Validations(ValidationBuilder<CustomerLoyalty> v)
            {
                v.RuleFor(x => x.Points).GreaterThanOrEqualTo(0);
                v.Base<Customer>().RuleFor(c => c.Name).NotEqual("Forbidden").WithMessage("Not that name.");
            }
        }
        """, "ValidLoyalty", references: [PackageImage])));

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package, Loyalty);
    private static TableMetadata Customers => Model.Tables.Single(t => t.ClrType.Name == "Customer");
    private static TableMetadata Plans => Model.Tables.Single(t => t.ClrType.Name == "Plan");
    private static List<string> Trace => (List<string>)Package.GetType("Valid.Trace")!.GetField("Steps")!.GetValue(null)!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TableEntity NewCustomer(string code, params (string Field, object? Value)[] values)
    {
        var entity = EntityTools.New(Customers);
        Customers.Field("Code").SetValue(entity, code);
        Customers.Field("Name").SetValue(entity, "Name " + code);
        foreach (var (field, value) in values) Customers.Field(field).SetValue(entity, value);
        return entity;
    }

    private static object? Value(TableEntity entity, string field) => Customers.Field(field).GetValue(entity);

    private static string Compile(string source)
    {
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.validbad", source))).Errors;
        return string.Join(",", errors.Select(e => e.Code));
    }

    [Fact]
    public void Rules_are_compiled_onto_the_table_with_those_of_its_extensions()
    {
        var rules = Customers.Validations;
        Assert.Contains(rules, r => r.Field.Key == "Name" && r.DeclaredBy.Name == "CustomerLoyalty" && r.Checks.SequenceEqual(["NotEqual"]));
        Assert.Contains(rules, r => r.Field.Key == "CustomerLoyalty.Points");
        Assert.Contains(rules, r => r.Field.Key == "Country" && r.IsReaction);
        Assert.True(rules.Single(r => r.Field.Key == "PlanCode").NeedsData);
        Assert.True(rules.Single(r => r.Field.Key == "Discount").HasWarnings);
        Assert.Equal(["StartDate"], rules.Single(r => r.Field.Key == "EndDate").DependsOn.Select(f => f.Key));
        Assert.Empty(Plans.Validations);

        var page = Model.FindPage("Valid.CustomerCard")!;
        Assert.Equal(2, page.Validations.Count);
    }

    [Theory]
    [InlineData("v.RuleFor(x => x.Code.Length).NotEmpty();", "DF0540")]
    [InlineData("v.RuleFor(x => x.SystemId).NotEmpty();", "DF0540")]
    [InlineData("v.RuleFor(x => x.Name);", "DF0542")]
    [InlineData("v.RuleFor(x => x.Name).MustAsync((x, n, page) => System.Threading.Tasks.Task.FromResult(true));", "DF0541")]
    [InlineData("v.OnChange(x => x.Name, (x, page) => { });", "DF0541")]
    [InlineData("v.Base<T>().RuleFor(x => x.Name).NotEmpty();", "DF0540")]
    public void Wrong_table_rules_are_reported(string definitions, string code)
    {
        var source = $$"""
            [Table("t")] public class T : TableEntity, IValidations<T>
            {
                [Key, MaxLength(10)] public string Code { get; set; } = "";
                [MaxLength(10)] public string Name { get; set; } = "";
                public static void Validations(ValidationBuilder<T> v) { {{definitions}} }
            }
            """;
        Assert.Contains(code, Compile(source));
    }

    [Fact]
    public void Page_rules_are_refused_on_pages_without_editable_fields()
    {
        var source = """
            [Table("t")] public class T : TableEntity { [Key, MaxLength(10)] public string Code { get; set; } = ""; }
            [Page] public class TApi : ApiPage<T>, IPageValidations<T>
            {
                protected override void Build(ApiBuilder<T> api) => api.Field(x => x.Code);
                public static void Validations(ValidationBuilder<T> v) => v.RuleFor(x => x.Code).NotEmpty();
            }
            """;
        Assert.Contains("DF0543", Compile(source));
    }

    [Fact]
    public void Built_in_checks_report_with_the_field_caption_and_stop_at_the_first_failure()
    {
        var row = NewCustomer("C1");
        var error = Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("Name"), ""));
        Assert.Equal("Name must have a value.", error.Message);
        Assert.Equal("Name C1", Value(row, "Name"));   // reverted

        Assert.Equal("Email is not a valid email address.",
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("Email"), "nobody")).Message);
        Assert.Equal("Credit Limit must be between 0 and 10000.",
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("CreditLimit"), 20000m)).Message);
        Assert.Equal("Name can have at most 30 characters.",
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("Name"), new string('x', 31))).Message);
        // The table extension adds a rule to a field of the base table, and checks its own fields.
        Assert.Equal("Not that name.", Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("Name"), "Forbidden")).Message);
        Assert.Contains("Points must be 0 or more.",
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("CustomerLoyalty.Points"), -1)).Message);

        EntityTools.Validate(row, Customers.Field("Email"), null);   // empty values pass the format checks
        EntityTools.Validate(row, Customers.Field("CreditLimit"), 500m);
        Assert.Equal(500m, Value(row, "CreditLimit"));
    }

    [Fact]
    public void Conditions_dependent_fields_warnings_and_reactions_apply_on_a_field_change()
    {
        var row = NewCustomer("C2");
        // When: the post code format applies only to Spain.
        EntityTools.Validate(row, Customers.Field("PostCode"), "AB1");
        Trace.Clear();
        EntityTools.Validate(row, Customers.Field("Country"), "es");
        Assert.Equal("ES", Value(row, "Country"));   // the reaction ran
        Assert.Equal(["OnChange"], Trace);
        Assert.Equal("Spanish post codes have five digits.",
            Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("PostCode"), "AB2")).Message);

        // DependsOn: changing the start date checks the end date again, with the message built from the row.
        EntityTools.Validate(row, Customers.Field("EndDate"), new DateOnly(2026, 1, 31));
        var error = Assert.Throws<FieldValidationException>(() => EntityTools.Validate(row, Customers.Field("StartDate"), new DateOnly(2026, 2, 1)));
        Assert.Equal("StartDate", error.FieldName);
        Assert.Contains("The end date cannot be before", error.Message);
        Assert.Null(Value(row, "StartDate"));

        // A warning does not stop the change.
        EntityTools.Validate(row, Customers.Field("Discount"), 80m);
        Assert.Equal(80m, Value(row, "Discount"));
    }

    [Fact]
    public async Task On_a_field_change_rules_run_after_before_subscribers_and_page_rules_and_reactions_run_last()
    {
        pg.SkipIfUnavailable();
        await using var provider = PlatformServices.Build(pg, new FakeTimeProvider(DateTimeOffset.UtcNow), Package, Loyalty);
        var registry = await PlatformServices.StartAsync(provider);
        var environment = registry.Default;
        var model = environment.Models.Current;
        var table = model.FindTable(Customers.ClrType)!;
        var page = model.FindPage("Valid.CustomerCard")!;
        await using var session = PlatformServices.Session(provider, environment, PostgresFixture.Company);
        var events = session.ServiceProvider.GetRequiredService<EventDispatcher>();
        var row = NewCustomer("C3");

        Trace.Clear();
        await events.ValidateAsync(row, table.Field("Country"), "fr", page);
        Assert.Equal(["Before:fr", "OnChange", "After:FR", "PageOnChange:FR"], Trace);
        // Without the page (the API, code), page reactions and rules do not run.
        Trace.Clear();
        await events.ValidateAsync(row, table.Field("Country"), "it");
        Assert.Equal(["Before:it", "OnChange", "After:IT"], Trace);
        await events.ValidateAsync(row, table.Field("CreditLimit"), 666m);

        var refused = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(row, table.Field("CreditLimit"), 666m, page));
        Assert.Equal("The page refuses that limit.", refused.Message);
        // Table and page failures are reported together.
        var both = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(row, table.Field("CreditLimit"), -1m, page));
        Assert.Contains("Credit Limit must be between", both.Message);
        Assert.Equal(666m, table.Field("CreditLimit").GetValue(row));

        // A rule that reads data runs in the transaction.
        var unknown = await Assert.ThrowsAsync<FieldValidationException>(() => events.ValidateAsync(row, table.Field("PlanCode"), "GOLD", page));
        Assert.Equal("The plan does not exist.", unknown.Message);
    }

    [Fact]
    public async Task Saving_reports_every_broken_rule_together_and_modifications_check_only_changed_fields()
    {
        pg.SkipIfUnavailable();
        await using (var context = pg.CreateContext(Model))
        {
#pragma warning disable EF1002 // the schema comes from the test metadata
            await context.Database.ExecuteSqlRawAsync($"""delete from "{Customers.Schema}".customer; delete from "{Plans.Schema}".plan;""");
#pragma warning restore EF1002
            var plan = EntityTools.New(Plans);
            Plans.Field("Code").SetValue(plan, "BASIC");
            context.Add(plan);
            await context.SaveChangesAsync();
        }
        var tables = new TableService(new Factory(pg), TimeProvider.System);

        // An insert checks every rule and reports them all.
        var bad = NewCustomer("BAD", ("Name", ""), ("Email", "nobody"), ("CreditLimit", -5m), ("PlanCode", "GOLD"), ("Discount", 90m));
        var collected = await Assert.ThrowsAsync<CollectedErrorsException>(() => tables.SaveAsync(Customers, bad, null));
        Assert.Equal(["CreditLimit", "Email", "Name", "PlanCode"], collected.Errors.Select(e => e.Field).Order());

        var good = (await tables.SaveAsync(Customers, NewCustomer("OK", ("PlanCode", "BASIC"), ("Discount", 90m)), null));
        Assert.Equal(90m, Value(good.Entity, "Discount"));   // a warning does not block saving

        // A modification checks only the changed fields: a rule broken by data that changed elsewhere does not block it.
        await using (var context = pg.CreateContext(Model))
        {
#pragma warning disable EF1002
            await context.Database.ExecuteSqlRawAsync($"""delete from "{Plans.Schema}".plan;""");
#pragma warning restore EF1002
        }
        var stored = (await tables.FindAsync(Customers, good.Entity.SystemId))!;
        Customers.Field("CreditLimit").SetValue(stored.Entity, 100m);
        stored = await tables.SaveAsync(Customers, stored.Entity, stored.Version);
        Customers.Field("PlanCode").SetValue(stored.Entity, "BASIC2");
        var single = await Assert.ThrowsAsync<FieldValidationException>(() => tables.SaveAsync(Customers, stored.Entity, stored.Version));
        Assert.Equal("PlanCode", single.FieldName);

        // CheckAsync returns the same result without throwing.
        var factory = new Factory(pg);
        await using var unit = await UnitOfWorkScope.BeginAsync(factory);
        var check = typeof(IDataContext).GetMethod(nameof(IDataContext.CheckAsync))!.MakeGenericMethod(Customers.ClrType);
        var result = await (Task<ValidationResult>)check.Invoke(unit.Context.Data, [bad, CancellationToken.None])!;
        Assert.False(result.IsValid);
        Assert.Equal(4, result.Errors.Count);
        Assert.Single(result.Warnings);
    }

    private sealed class ResolvingLoadContext(Assembly dependency) : System.Runtime.Loader.AssemblyLoadContext("validations", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == dependency.GetName().Name ? dependency : null;
    }

    private sealed class Factory(PostgresFixture pg) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(Model);
    }
}
