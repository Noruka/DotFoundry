using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Relaciones y campos calculados declarados en una extensión de tabla (punto 12 del plan SaaS): el calculado filtra por
/// campos de la tabla extendida o de la propia extensión, se calcula aunque la fila no tenga compañera, se ordena y se
/// filtra por él, y la relación de un campo de extensión es una clave foránea de la tabla compañera.
/// </summary>
public class TableExtensionFlowFieldsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const string Source = """
        [Table("customer")] public class Customer : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
        }

        [Table("agent")] public class Agent : TableEntity
        {
            [Key, MaxLength(10), Field("code")] public string Code { get; set; } = "";
            [MaxLength(50), Field("name")] public string Name { get; set; } = "";
        }

        [Table("invoice")] public class Invoice : TableEntity
        {
            [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
            [MaxLength(20), Field("customer_no"), TableRelation(typeof(Customer))] public string CustomerNo { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
            [Field("open")] public bool Open { get; set; } = true;
            [Field("posting_date")] public DateOnly PostingDate { get; set; }
        }

        [ExtendsTable(typeof(Customer), Name = "customer_support")]
        public class CustomerSupport : TableExtension<Customer>
        {
            [MaxLength(10), Field("agent_code"), TableRelation(typeof(Agent), DisplayField = nameof(Agent.Name))]
            public string? AgentCode { get; set; }

            // Filtra por un campo de la tabla extendida...
            [Field("open_invoices"), FlowField(FlowMethod.Count, typeof(Invoice))]
            [FlowFilter(nameof(Invoice.CustomerNo), Field = nameof(Customer.No))]
            [FlowFilter(nameof(Invoice.Open), Const = true)]
            public int OpenInvoices { get; set; }

            // ...o por uno de la propia extensión.
            [Field("agent_name"), FlowField(FlowMethod.Lookup, typeof(Agent), nameof(Agent.Name))]
            [FlowFilter(nameof(Agent.Code), Field = nameof(AgentCode))]
            public string? AgentName { get; set; }

            [Field("invoice_date_filter"), FlowFilterField] public DateOnly? InvoiceDateFilter { get; set; }

            [Field("invoiced"), FlowField(FlowMethod.Sum, typeof(Invoice), nameof(Invoice.Amount))]
            [FlowFilter(nameof(Invoice.CustomerNo), Field = nameof(Customer.No))]
            [FlowFilter(nameof(Invoice.PostingDate), Field = nameof(InvoiceDateFilter))]
            public decimal Invoiced { get; set; }
        }
        """;

    [Fact]
    public void Compiles_relations_and_flow_fields_of_a_table_extension()
    {
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.extflow", Source));
        var customer = model.Tables.Single(t => t.Name == "customer" && !t.IsExtension);
        var open = customer.Field("CustomerSupport.OpenInvoices");
        Assert.True(open.IsCalculated);
        Assert.Same(customer, open.Flow!.Filters[0].Field!.Owner);
        var agentName = customer.Field("CustomerSupport.AgentName");
        Assert.True(agentName.Flow!.Filters[0].Field!.IsExtensionField);
        var relation = customer.Field("CustomerSupport.AgentCode").Relation;
        Assert.Equal("agent", relation!.Table.Name);
        Assert.Contains(customer.Field("CustomerSupport.InvoiceDateFilter"), customer.FlowFilterFields);
    }

    [Fact]
    public void A_filter_on_a_field_that_is_neither_of_the_extension_nor_of_its_table_is_rejected()
    {
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile("t.extbad", """
            [Table("customer")] public class Customer : TableEntity { [Key, MaxLength(20), Field("no")] public string No { get; set; } = ""; }
            [Table("invoice")] public class Invoice : TableEntity
            {
                [Key, MaxLength(20), Field("no")] public string No { get; set; } = "";
                [MaxLength(20), Field("customer_no")] public string CustomerNo { get; set; } = "";
            }
            [ExtendsTable(typeof(Customer), Name = "customer_support")]
            public class CustomerSupport : TableExtension<Customer>
            {
                [Field("open_invoices"), FlowField(FlowMethod.Count, typeof(Invoice))]
                [FlowFilter(nameof(Invoice.CustomerNo), Field = "Missing")]
                public int OpenInvoices { get; set; }
            }
            """)));
        Assert.Contains(error.Errors, e => e.Code == MetadataErrorCodes.InvalidFlowField && e.Message.Contains("Missing"));
    }

    [Fact]
    public async Task Flow_fields_of_a_table_extension_are_computed_sorted_and_filtered_and_its_relations_are_enforced()
    {
        pg.SkipIfUnavailable();
        var model = MetadataCompiler.Compile(DynamicAssembly.Compile("t.extflowdb", Source));
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var service = new TableService(new Factory(pg, model), TimeProvider.System);
        var customer = model.Tables.Single(t => t.Name == "customer" && !t.IsExtension);
        var agent = model.Tables.Single(t => t.Name == "agent");
        var invoice = model.Tables.Single(t => t.Name == "invoice");

        await service.SaveAsync(agent, Row(agent, ("Code", "ANA"), ("Name", "Ana")), null);
        var c1 = Row(customer, ("No", "C1"), ("Name", "Uno"));
        customer.Field("CustomerSupport.AgentCode").SetValue(c1, "ANA");
        await service.SaveAsync(customer, c1, null);
        // C2 no tiene fila compañera: sus calculados se calculan igual.
        await service.SaveAsync(customer, Row(customer, ("No", "C2"), ("Name", "Dos")), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F1"), ("CustomerNo", "C2"), ("Amount", 10m), ("Open", true), ("PostingDate", new DateOnly(2026, 1, 5))), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F2"), ("CustomerNo", "C2"), ("Amount", 30m), ("Open", true), ("PostingDate", new DateOnly(2026, 3, 1))), null);
        await service.SaveAsync(invoice, Row(invoice, ("No", "F3"), ("CustomerNo", "C1"), ("Amount", 5m), ("Open", false), ("PostingDate", new DateOnly(2026, 2, 1))), null);

        var page = await service.ListAsync(customer, new ListQuery { Sort = [new ListSort("No")] });
        Assert.Equal([0, 2], page.Items.Select(c => customer.Field("CustomerSupport.OpenInvoices").GetValue(c)));
        Assert.Equal(["Ana", null], page.Items.Select(c => customer.Field("CustomerSupport.AgentName").GetValue(c)));
        Assert.Equal([5m, 40m], page.Items.Select(c => customer.Field("CustomerSupport.Invoiced").GetValue(c)));

        // Orden y filtro por el calculado de la extensión, en SQL.
        var sorted = await service.ListAsync(customer, new ListQuery { Sort = [new ListSort("CustomerSupport.OpenInvoices", Descending: true)] });
        Assert.Equal(["C2", "C1"], sorted.Items.Select(c => ((dynamic)c).No).Cast<string>());
        var withOpen = await service.ListAsync(customer, new ListQuery { Filters = [ListFilter.Of("CustomerSupport.OpenInvoices", ">0")] });
        Assert.Equal("C2", (string)((dynamic)Assert.Single(withOpen.Items)).No);
        var byAgent = await service.ListAsync(customer, new ListQuery { Filters = [ListFilter.Of("CustomerSupport.AgentName", "A*")] });
        Assert.Equal("C1", (string)((dynamic)Assert.Single(byAgent.Items)).No);

        // El campo FlowFilter de la extensión filtra los totales sin quitar filas.
        var february = await service.ListAsync(customer, new ListQuery { Sort = [new ListSort("No")], Filters = [ListFilter.Of("CustomerSupport.InvoiceDateFilter", "2026-02-01..2026-03-31")] });
        Assert.Equal([5m, 30m], february.Items.Select(c => customer.Field("CustomerSupport.Invoiced").GetValue(c)));

        // La ficha también los trae, y guardar no intenta escribirlos.
        var found = await service.FindAsync(customer, page.Items[1].SystemId);
        Assert.Equal(2, customer.Field("CustomerSupport.OpenInvoices").GetValue(found!.Entity));
        customer.Field("Name").SetValue(found.Entity, "Dos bis");
        await service.SaveAsync(customer, found.Entity, found.Version);

        // La relación del campo de extensión es una clave foránea de la tabla compañera.
        var orphan = await service.FindAsync(customer, page.Items[1].SystemId);
        customer.Field("CustomerSupport.AgentCode").SetValue(orphan!.Entity, "NOBODY");
        var invalid = await Assert.ThrowsAsync<FieldValidationException>(() => service.SaveAsync(customer, orphan.Entity, orphan.Version));
        Assert.Equal("CustomerSupport.AgentCode", invalid.FieldName);
        var ana = Assert.Single((await service.ListAsync(agent, new ListQuery())).Items);
        await Assert.ThrowsAsync<PlatformException>(() => service.DeleteAsync(agent, [ana.SystemId]));
        Assert.True(service.CanLookup(customer.Field("CustomerSupport.AgentCode")));
        Assert.NotNull(await service.FindRelatedAsync(customer.Field("CustomerSupport.AgentCode"), "ANA"));
    }

    private static TableEntity Row(TableMetadata table, params (string Property, object? Value)[] values)
    {
        var entity = EntityTools.New(table);
        foreach (var (property, value) in values)
            table.Field(property).SetValue(entity, value);
        return entity;
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
