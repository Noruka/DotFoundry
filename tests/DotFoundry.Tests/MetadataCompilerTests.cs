using Acme.Customers;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

public class MetadataCompilerTests
{
    [Fact]
    public void Sample_extension_compiles_to_tables_and_pages()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);

        var extension = Assert.Single(model.Extensions);
        Assert.Equal("acme.customers", extension.Id);
        Assert.Equal("acme_customers", extension.Schema);

        // Customers and sales invoices (the sample's relation and FlowFields).
        Assert.Equal(["customer", "customer_comment", "customer_contact", "customer_link", "sales_invoice"], model.Tables.Where(t => !t.IsQuery).Select(t => t.Name).Order());
        var table = model.Table(typeof(Customer));
        Assert.Equal("customer", table.Name);
        Assert.Equal("Customer", table.Caption);
        // Per-company table: the company leads the key.
        Assert.Equal(["company_name", "no"], table.PrimaryKey.Select(f => f.Name));
        Assert.Equal(["no", "name", "credit_limit", "blocked", "email", "kind", "customer_since", "last_contact_at", "status", "priority", "channels", "newsletter", "phone", "website", "opening_time", "rating", "discount_pct", "monthly_orders", "satisfaction", "tags", "color", "notes", "logo"],
            table.Fields.Where(f => !f.IsSystem && !f.IsCalculated).Select(f => f.Name));
        Assert.Equal(["balance", "open_amount", "invoice_count", "last_invoice_date", "available_credit"], table.FlowFields.Select(f => f.Name));
        Assert.False(table.Field(nameof(Customer.Email)).IsRequired, "string anulable → NULL");
        Assert.Equal(6, table.Fields.Count(f => f.IsSystem)); // the five system fields plus company_name
        Assert.Equal(20, table.Field(nameof(Customer.No)).MaxLength);
        Assert.True(table.Field(nameof(Customer.Name)).IsRequired, "string no anulable → NOT NULL");
        Assert.Equal("No.", table.Field(nameof(Customer.No)).Caption);

        // 4 customer pages, 2 invoice pages, 3 contact pages (list, ListPart and FactBox), 2 link pages, the diagram,
        // 2 comment pages and 2 for the sales query.
        Assert.Equal(16, model.Pages.Count);
        var list = model.FindPage(typeof(CustomerList).FullName!)!;
        Assert.Equal(PageKind.List, list.Kind);
        Assert.Equal(UsageCategory.Lists, list.Category);
        Assert.True(list.Searchable);
        Assert.False(model.FindPage(typeof(CustomerCard).FullName!)!.Searchable, "a card without a category is not in the search");
        Assert.Same(table, list.Table);
        Assert.Equal(13, list.Layout.Columns.Count); // nine own columns, two FlowFields (balance and invoices) and two computed
        Assert.Equal(typeof(CustomerCard), list.Layout.CardPageType);
        Assert.Equal(nameof(Customer.No), list.Layout.OrderBy?.Name);
        Assert.Equal("N2", list.Layout.Columns[3].Format);
        Assert.Equal(PagingMode.Pages, list.Layout.Paging);
        Assert.Equal(10, list.Layout.PageSize);
        var scroll = model.FindPage(typeof(CustomerScrollList).FullName!)!;
        Assert.Equal(PagingMode.InfiniteScroll, scroll.Layout.Paging);
        Assert.Equal(50, scroll.Layout.PageSize);

        var card = model.FindPage(typeof(CustomerCard).FullName!)!;
        Assert.Equal(["General", "Commercial", "Credit", "Notes", "Statistics"], card.Layout.Groups.Select(g => g.Caption));
        Assert.Equal(CardLayout.FastTabs, card.Layout.Layout);
        Assert.Equal(FieldControl.Currency, card.Layout.Groups[2].Fields[0].Control);
        Assert.Equal(Importance.Promoted, card.Layout.Groups[2].Fields[0].Importance);
        Assert.True(card.Layout.Groups[3].Collapsed);
        Assert.Equal(1, card.Layout.Groups[3].Columns);
        Assert.Equal(new FieldRange(0, 50, 0.5), card.Layout.Groups[1].Fields.Single(f => f.Property.Name == nameof(Customer.DiscountPct)).Range);
        Assert.Equal("999 999 999", card.Layout.Groups[0].Fields.Single(f => f.Property.Name == nameof(Customer.Phone)).Mask);
    }

    [Fact]
    public void Names_and_captions_default_to_the_CSharp_names()
    {
        var assembly = DynamicAssembly.Compile("t.one", """
            public class SalesLine : TableEntity
            {
                [System.ComponentModel.DataAnnotations.Key] public string DocumentNo { get; set; } = "";
                public decimal UnitPrice { get; set; }
                [Field] public int Quantity { get; set; }
                [Field("amount_lcy"), Caption("Amount")] public decimal AmountLCY { get; set; }
                [System.ComponentModel.DataAnnotations.Schema.NotMapped] public string Scratch { get; set; } = "";
            }

            [Table(DataPerCompany = false)]
            public class ShippingAgent : TableEntity
            {
                [System.ComponentModel.DataAnnotations.Key] public string Code { get; set; } = "";
            }
            """);
        var model = MetadataCompiler.Compile(assembly);

        var table = model.Tables.Single(t => t.ClrType.Name == "SalesLine");
        Assert.Equal("sales_line", table.Name);
        Assert.Equal("Sales Line", table.Caption);
        Assert.Equal(["document_no", "unit_price", "quantity", "amount_lcy"], table.Fields.Where(f => !f.IsSystem).Select(f => f.Name));
        Assert.Equal(["Document No", "Unit Price", "Quantity", "Amount"], table.Fields.Where(f => !f.IsSystem).Select(f => f.Caption));

        var shared = model.Tables.Single(t => t.ClrType.Name == "ShippingAgent");
        Assert.Equal("shipping_agent", shared.Name);
        Assert.False(shared.DataPerCompany);
    }

    [Fact]
    public void Object_names_are_unique_whatever_the_namespace()
    {
        var assembly = DynamicAssembly.Compile("t.two", """
            namespace First { public class Customer : TableEntity { [System.ComponentModel.DataAnnotations.Key] public string No { get; set; } = ""; } }
            namespace Second { [Table("customer_two")] public class Customer : TableEntity { [System.ComponentModel.DataAnnotations.Key] public string No { get; set; } = ""; } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.DuplicateTypeName, error.Code);
        Assert.Contains("'Customer'", error.Message);
    }

    [Fact]
    public void Table_extension_fields_cannot_repeat_a_field_name_of_the_table()
    {
        var assembly = DynamicAssembly.Compile("t.ext", """
            public class Customer : TableEntity
            {
                [System.ComponentModel.DataAnnotations.Key] public string No { get; set; } = "";
                public decimal CreditLimit { get; set; }
            }

            [ExtendsTable(typeof(Customer))]
            public class FleetCustomer : TableExtension<Customer>
            {
                [Field("fleet_credit_limit")] public decimal CreditLimit { get; set; }
            }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        var error = Assert.Single(errors, e => e.Code == MetadataErrorCodes.InvalidTableExtension);
        Assert.Contains("FleetCustomer.CreditLimit", error.Message);
    }

    [Fact]
    public void Names_must_be_snake_case()
    {
        var assembly = DynamicAssembly.Compile("t.three", "[Table(\"Customer\")] public class Customer : TableEntity { [Field(\"creditLimit\")] public decimal CreditLimit { get; set; } }");
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidId, e.Code));
    }

    [Fact]
    public void Duplicate_field_name_and_assembly_without_extension_are_rejected()
    {
        var duplicate = DynamicAssembly.Compile("t.four", "[Table(\"c\")] public class C : TableEntity { [Field(\"x\")] public int A { get; set; } [Field(\"x\")] public int B { get; set; } }");
        Assert.Equal(MetadataErrorCodes.DuplicateFieldId, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(duplicate)).Errors.Single().Code);

        var plain = typeof(MetadataCompilerTests).Assembly; // has a TableEntity (below) but no [assembly: Extension]
        Assert.Equal(MetadataErrorCodes.AssemblyWithoutExtension, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(plain)).Errors.Single().Code);
    }

    [Fact]
    public void Table_without_key_uses_SystemId_and_fingerprint_changes_with_extensions()
    {
        var a = DynamicAssembly.Compile("t.five", "[Table(\"note\")] public class Note : TableEntity { [Field(\"text\")] public string? Text { get; set; } }");
        var model = MetadataCompiler.Compile(a);
        Assert.Equal(["system_id"], model.Tables[0].PrimaryKey.Select(f => f.Name));
        Assert.False(model.Tables[0].Field("Text").IsRequired, "string? → NULL");
        Assert.NotEqual(model.Fingerprint, MetadataCompiler.Compile(a, typeof(Customer).Assembly).Fingerprint);
    }

    [Fact]
    public void Page_for_unknown_table_is_DF0007()
    {
        var assembly = DynamicAssembly.Compile("t.six", "[Page] public class L : ListPage<Acme.Customers.Customer> { protected override void Build(ListBuilder<Acme.Customers.Customer> l) { l.Column(c => c.No); } }");
        Assert.Equal(MetadataErrorCodes.PageWithoutTable, Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors.Single().Code);
    }
}

/// <summary>A table without [Table] in an assembly without [assembly: Extension]; used by the DF0008 test.</summary>
public class OrphanTable : DotFoundry.Tables.TableEntity
{
    public string X { get; set; } = string.Empty;
}
