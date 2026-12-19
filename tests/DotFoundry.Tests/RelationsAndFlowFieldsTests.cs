using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Table relations (foreign keys, also across extensions) and FlowFields (a subquery in the same query that loads the
/// rows, sorting and filtering by them).
/// </summary>
public class RelationsAndFlowFieldsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Customers = """
        [Table("customer")] public class Customer : TableEntity, IComputedFields<Customer>
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
            [Field("blocked")] public bool Blocked { get; set; }

            [Field("balance"), Computed] public decimal Balance { get; private set; }
            [Field("open_balance"), Computed] public decimal OpenBalance { get; private set; }
            [Field("invoice_count"), Computed] public int InvoiceCount { get; private set; }
            [Field("has_open"), Computed] public bool HasOpen { get; private set; }
            [Field("last_invoice"), Computed] public DateOnly? LastInvoice { get; private set; }
            [Field("average_amount"), Computed] public decimal? AverageAmount { get; private set; }
            [Field("first_invoice_no"), Computed] public string? FirstInvoiceNo { get; private set; }

            public static void Computed(ComputedBuilder<Customer> c)
            {
                c.Field(x => x.Balance).Sum<Invoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No);
                c.Field(x => x.OpenBalance).Sum<Invoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No && i.Open);
                c.Field(x => x.InvoiceCount).Count<Invoice>((x, i) => i.CustomerNo == x.No);
                c.Field(x => x.HasOpen).Exist<Invoice>((x, i) => i.CustomerNo == x.No && i.Open);
                c.Field(x => x.LastInvoice).Max<Invoice>(i => i.PostingDate, (x, i) => i.CustomerNo == x.No);
                c.Field(x => x.AverageAmount).Average<Invoice>(i => i.Amount, (x, i) => i.CustomerNo == x.No);
                c.Field(x => x.FirstInvoiceNo).Lookup<Invoice>(i => i.No, (x, i) => i.CustomerNo == x.No);
            }
        }

        [Table("invoice")] public class Invoice : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(20), Field("customer_no"), TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name))] public string CustomerNo { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
            [Field("open")] public bool Open { get; set; } = true;
            [Field("posting_date")] public DateOnly PostingDate { get; set; }
        }
        """;

    [Fact]
    public void Compiles_relations_and_flow_fields()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.rel", Customers));
        var customer = model.Tables.Single(t => t.Name == "customer");
        var invoice = model.Tables.Single(t => t.Name == "invoice");

        var relation = invoice.Field("CustomerNo").Relation;
        Assert.NotNull(relation);
        Assert.Same(customer, relation.Table);
        Assert.Equal("No", relation.Field.Property.Name);
        Assert.Equal("Name", relation.DisplayField?.Property.Name);
        Assert.Equal("fk_invoice_customer_no", relation.ConstraintName);

        Assert.Equal(7, customer.FlowFields.Count());
        var balance = customer.Field("Balance").Flow!;
        Assert.Equal(FlowMethod.Sum, balance.Method);
        Assert.Same(invoice, balance.Source);
        Assert.Equal("Amount", balance.SourceField?.Property.Name);
        Assert.Equal(true, customer.Field("OpenBalance").Flow!.Filters[1].Constant);
        Assert.DoesNotContain(customer.StoredFields, f => f.IsCalculated);
    }

    [Theory]
    [InlineData("""[Field("x"), TableRelation(typeof(Other))] public int X { get; set; }""", "", "DF0013")]
    [InlineData("""[Field("x"), TableRelation(typeof(Other), "Missing")] public string X { get; set; } = "";""", "", "DF0013")]
    [InlineData("""[Field("x"), TableRelation(typeof(Other), OnDelete = RelationDelete.SetNull)] public string X { get; set; } = "";""", "", "DF0013")]
    [InlineData("""[Field("x"), Computed] public int X { get; private set; }""", "c.Field(x => x.X).Sum<Other>(o => o.No.Length);", "DF0014")]
    [InlineData("""[Field("x"), Computed] public long X { get; private set; }""", "c.Field(x => x.X).Count<Other>();", "DF0014")]
    [InlineData("""[Field("x"), Computed] public decimal X { get; private set; }""", "c.Field(x => x.X).Max<Other>(o => o.Amount);", "DF0014")]
    [InlineData("""[Field("x"), Computed] public int X { get; private set; }""", "c.Field(x => x.X).Count<Other>((x, o) => o.Name.ToUpper() == \"A\");", "DF0014")]
    [InlineData("""[Field("x"), Computed] public int X { get; private set; }""", "c.Field(x => x.X).Count<Other>((x, o) => o.No != x.No);", "DF0014")]
    [InlineData("""[Field("x"), Computed] public int X { get; private set; }""", "c.Field(x => x.X).Count<Other>((x, o) => o.Amount > 0 || o.Name == \"A\");", "DF0014")]
    public void Rejects_wrong_declarations(string field, string computed, string code)
    {
        var source = $$"""
            [Table("other")] public class Other : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(50), Field("name")] public string Name { get; set; } = "";
                [Field("amount")] public decimal Amount { get; set; }
            }
            [Table("main")] public class Main : TableEntity, IComputedFields<Main>
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                {{field}}
                public static void Computed(ComputedBuilder<Main> c) { {{computed}} }
            }
            """;
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("acme.bad", source)));
        Assert.Contains(error.Errors, e => e.Code == code);
    }

    [Fact]
    public void A_shared_table_cannot_relate_to_the_key_of_a_per_company_table()
    {
        // A per-company table's key includes the company; a shared table can only point to it by SystemId (DF0030).
        var source = """
            [Table("other")] public class Other : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            }
            [Table("shared", DataPerCompany = false)] public class Shared : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(20), Field("other_no"), TableRelation(typeof(Other))] public string OtherNo { get; set; } = "";
                [Field("other_id"), TableRelation(typeof(Other), "SystemId")] public Guid OtherId { get; set; }
            }
            """;
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("acme.shared", source)));
        var single = Assert.Single(error.Errors);
        Assert.Equal("DF0030", single.Code);
        Assert.Contains("OtherNo", single.Message);
    }

    [Fact]
    public async Task Synchronizer_creates_the_foreign_key_and_the_database_enforces_it()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.fk", Customers));
        await using var context = pg.CreateContext(model);
        var report = await pg.Synchronizer(context).SynchronizeAsync();
        // Between two per-company tables the foreign key leads with the company, like the target's primary key.
        // With ON UPDATE CASCADE: renaming a customer carries its invoices along.
        Assert.Contains(report.Statements, s => s.Contains("ADD CONSTRAINT fk_invoice_customer_no FOREIGN KEY (company_name, customer_no) REFERENCES acme_fk.customer (company_name, no)")
            && s.Contains("ON UPDATE CASCADE") && s.Contains("ON DELETE RESTRICT"));
        Assert.Empty((await pg.Synchronizer(context).SynchronizeAsync()).Statements);

        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var customer = model.Tables.Single(t => t.Name == "customer");
        var invoice = model.Tables.Single(t => t.Name == "invoice");
        await service.SaveAsync(customer, Row(customer, ("No", "C1"), ("Name", "One")), null);

        var missing = await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(invoice, Row(invoice, ("No", "F1"), ("CustomerNo", "NOPE"), ("Amount", 10m)), null));
        Assert.Equal("CustomerNo", missing.FieldName);

        var saved = await service.SaveAsync(invoice, Row(invoice, ("No", "F1"), ("CustomerNo", "C1"), ("Amount", 10m)), null);
        var customers = await service.ListAsync(customer, ListQuery.All);
        var blocked = await Assert.ThrowsAsync<PlatformException>(() => service.DeleteAsync(customer, [customers.Items[0].SystemId]));
        Assert.Contains("still refer", blocked.Message);

        Assert.Equal(1, await service.DeleteAsync(invoice, [saved.Entity.SystemId]));
        Assert.Equal(1, await service.DeleteAsync(customer, [customers.Items[0].SystemId]));

        var related = await service.FindRelatedAsync(invoice.Field("CustomerNo"), "C1");
        Assert.Null(related);
    }

    [Fact]
    public async Task Flow_fields_are_computed_in_one_query_and_can_sort_and_filter()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.flow", Customers));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();

        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var customer = model.Tables.Single(t => t.Name == "customer");
        var invoice = model.Tables.Single(t => t.Name == "invoice");
        await service.SaveAsync(customer, Row(customer, ("No", "C1"), ("Name", "One")), null);
        await service.SaveAsync(customer, Row(customer, ("No", "C2"), ("Name", "Two")), null);
        await service.SaveAsync(customer, Row(customer, ("No", "C3"), ("Name", "Three")), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F1"), ("CustomerNo", "C1"), ("Amount", 10m), ("Open", true), ("PostingDate", new DateOnly(2026, 1, 5))), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F2"), ("CustomerNo", "C1"), ("Amount", 30m), ("Open", false), ("PostingDate", new DateOnly(2026, 3, 1))), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F3"), ("CustomerNo", "C2"), ("Amount", 5m), ("Open", true), ("PostingDate", new DateOnly(2026, 2, 1))), null);

        var page = await service.ListAsync(customer, new ListQuery { Sort = [new ListSort("No")] });
        Assert.Equal(3, page.Total);
        var c1 = page.Items[0];
        Assert.Equal(40m, Get(c1, "Balance"));
        Assert.Equal(10m, Get(c1, "OpenBalance"));
        Assert.Equal(2, Get(c1, "InvoiceCount"));
        Assert.Equal(true, Get(c1, "HasOpen"));
        Assert.Equal(new DateOnly(2026, 3, 1), Get(c1, "LastInvoice"));
        Assert.Equal(20m, Get(c1, "AverageAmount"));
        Assert.Equal("F1", Get(c1, "FirstInvoiceNo"));
        var c3 = page.Items[2];
        Assert.Equal(0m, Get(c3, "Balance"));
        Assert.Equal(0, Get(c3, "InvoiceCount"));
        Assert.Equal(false, Get(c3, "HasOpen"));
        Assert.Null(Get(c3, "LastInvoice"));
        Assert.Null(Get(c3, "AverageAmount"));
        Assert.Null(Get(c3, "FirstInvoiceNo"));

        // Sorting and filtering by a FlowField translates to SQL (the subquery in ORDER BY and WHERE).
        var byBalance = await service.ListAsync(customer, new ListQuery { Sort = [new ListSort("Balance", Descending: true)] });
        Assert.Equal(["C1", "C2", "C3"], byBalance.Items.Select(c => (string)Get(c, "No")!));
        var withOpen = await service.ListAsync(customer, new ListQuery { Filters = [new ListFilter("HasOpen", ListOperator.IsTrue)] });
        Assert.Equal(2, withOpen.Total);
        var bigger = await service.ListAsync(customer, new ListQuery { Filters = [new ListFilter("Balance", ListOperator.GreaterThan, 6)] });
        Assert.Equal(["C1"], bigger.Items.Select(c => (string)Get(c, "No")!));

        // The card also loads FlowFields, and saving does not try to write them.
        var found = await service.FindAsync(customer, c1.SystemId);
        Assert.Equal(40m, Get(found!.Entity, "Balance"));
        customer.Field("Name").Property.SetValue(found.Entity, "One bis");
        await service.SaveAsync(customer, found.Entity, found.Version);

        // The lookup search: "contains" on the key or on the displayed field.
        var search = await service.ListAsync(customer, new ListQuery { Search = "bis", SearchIn = ["No", "Name"] });
        Assert.Equal(["C1"], search.Items.Select(c => (string)Get(c, "No")!));
        var searchKey = await service.ListAsync(customer, new ListQuery { Search = "c2", SearchIn = ["No", "Name"] });
        Assert.Equal(["C2"], searchKey.Items.Select(c => (string)Get(c, "No")!));
    }

    [Fact]
    public async Task Flow_fields_and_lookups_need_read_permission_on_their_source_table()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("acme.flowperm", Customers));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var customer = model.Tables.Single(t => t.Name == "customer");
        var invoice = model.Tables.Single(t => t.Name == "invoice");
        var full = new TableService(new Factory(pg, model), TimeProvider.System);
        await full.SaveAsync(customer, Row(customer, ("No", "P1"), ("Name", "One")), null);
        await full.SaveAsync(invoice, Row(invoice, ("No", "PF1"), ("CustomerNo", "P1"), ("Amount", 25m), ("Open", true), ("PostingDate", new DateOnly(2026, 1, 5))), null);

        // A user who cannot read invoices sees the customer, but its FlowFields arrive uncalculated...
        var limited = new TableService(new Factory(pg, model), TimeProvider.System, new DenyTables(invoice.ClrType));
        Assert.False(limited.CanCalculate(customer.Field("Balance")));
        Assert.True(limited.CanLookup(invoice.Field("CustomerNo")));
        var page = await limited.ListAsync(customer, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "P1")] });
        var row = Assert.Single(page.Items);
        Assert.Equal(0m, Get(row, "Balance"));
        Assert.Equal(0, Get(row, "InvoiceCount"));
        Assert.Null(Get(row, "FirstInvoiceNo"));
        Assert.Equal(25m, Get(Assert.Single((await full.ListAsync(customer, new ListQuery { Filters = [new ListFilter("No", ListOperator.Equals, "P1")] })).Items), "Balance"));

        // ...and cannot sort or filter by them, which would reveal the data.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => limited.ListAsync(customer, new ListQuery { Sort = [new ListSort("Balance")] }));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => limited.CountAsync(customer, [new ListFilter("Balance", ListOperator.GreaterThan, 0)]));

        // Without reading customers, the invoice does not offer its customer drop-down.
        var noCustomers = new TableService(new Factory(pg, model), TimeProvider.System, new DenyTables(customer.ClrType));
        Assert.False(noCustomers.CanLookup(invoice.Field("CustomerNo")));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => noCustomers.FindRelatedAsync(invoice.Field("CustomerNo"), "P1"));
    }

    [Fact]
    public async Task Relations_work_across_extensions_and_a_relation_to_system_id_gets_a_unique_constraint()
    {
        pg.SkipIfUnavailable();
        var customersImage = DynamicAssembly.CompileBytes("acme.base", """
            [Table("customer")] public class Customer : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            }
            """, assemblyName: "Acme.Base.Dyn");
        var customers = DynamicAssembly.Load(customersImage, "Acme.Base.Dyn");
        // Loads the dependent assembly in a context that resolves the other, as ExtensionLoadContext does when
        // installed.
        var context = new ResolvingLoadContext(customers);
        var vehicles = context.LoadFromStream(new MemoryStream(DynamicAssembly.CompileBytes("fabrikam.cars", """
            [Table("vehicle")] public class Vehicle : TableEntity
            {
                [Key, MaxLength(10), Field("plate")] public string Plate { get; set; } = "";
                [Field("owner_id"), TableRelation(typeof(Customer), nameof(TableEntity.SystemId), OnDelete = RelationDelete.SetNull)] public Guid? OwnerId { get; set; }
            }
            """, assemblyName: "Fabrikam.Cars.Dyn", references: [customersImage])));
        var model = MetadataCompiler.Compile(customers, vehicles);
        var vehicle = model.Tables.Single(t => t.Name == "vehicle");
        Assert.Equal("acme_base", vehicle.Field("OwnerId").Relation!.Table.Schema);

        await using var db = pg.CreateContext(model);
        var report = await pg.Synchronizer(db).SynchronizeAsync();
        Assert.Contains(report.Statements, s => s.Contains("REFERENCES acme_base.customer (system_id)") && s.Contains("ON DELETE SET NULL"));
        Assert.Contains(report.Statements, s => s.Contains("UNIQUE (system_id)") || s.Contains("ADD CONSTRAINT \"AK_customer_system_id\""));
        Assert.Empty((await pg.Synchronizer(db).SynchronizeAsync()).Statements);

        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var customer = model.Tables.Single(t => t.Name == "customer");
        var owner = await service.SaveAsync(customer, Row(customer, ("No", "C1")), null);
        var car = await service.SaveAsync(vehicle, Row(vehicle, ("Plate", "1234ABC"), ("OwnerId", owner.Entity.SystemId)), null);
        Assert.Equal(1, await service.DeleteAsync(customer, [owner.Entity.SystemId]));
        var orphan = await service.FindAsync(vehicle, car.Entity.SystemId);
        Assert.Null(Get(orphan!.Entity, "OwnerId"));
    }

    private sealed class ResolvingLoadContext(Assembly dependency) : System.Runtime.Loader.AssemblyLoadContext("cars", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => assemblyName.Name == dependency.GetName().Name ? dependency : null;
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).Property.SetValue(entity, value);
        return entity;
    }

    private static object? Get(TableEntity entity, string property) => entity.GetType().GetProperty(property)!.GetValue(entity);

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
