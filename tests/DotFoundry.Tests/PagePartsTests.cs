using Acme.Customers;
using BlazorBlueprint.Primitives.Filtering;
using FilterOperator = BlazorBlueprint.Primitives.Filtering.FilterOperator;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Runtime.Pages;
using DotFoundry.Tests.Support;
using DotFoundry.UI.Services;

namespace DotFoundry.Tests;

/// <summary>Subpáginas (FactBox y ListPart), sus enlaces y la sintaxis del panel de filtros.</summary>
public class PagePartsTests
{
    private static readonly MetadataModel Sample = MetadataCompiler.Compile(typeof(Customer).Assembly);

    // Las páginas dinámicas usan expresiones; el ensamblado debe estar cargado antes de compilarlas con Roslyn.
    private static readonly System.Reflection.Assembly Expressions = typeof(System.Linq.Expressions.Expression).Assembly;

    [Fact]
    public void Parts_are_only_offered_when_the_user_can_run_the_page_and_read_its_table()
    {
        var card = Sample.FindPage(typeof(CustomerCard).FullName!)!;
        var all = new AllowAllPermissionsForTest();
        Assert.Equal([typeof(CustomerContactsPart), typeof(CustomerCommentsPart)], PageParts.Allowed(card, PartArea.Content, Sample, all).Select(p => p.Page.ClrType));
        Assert.True(PageParts.Any(card, PartArea.FactBox, Sample, all));

        // Sin leer los contactos, ni el ListPart de contactos de la ficha (los comentarios sí) ni el FactBox de contactos de la lista.
        var noContacts = new DenyTables(typeof(CustomerContact));
        Assert.Equal([typeof(CustomerCommentsPart)], PageParts.Allowed(card, PartArea.Content, Sample, noContacts).Select(p => p.Page.ClrType));
        var list = Sample.FindPage(typeof(CustomerList).FullName!)!;
        Assert.Equal([typeof(CustomerDetailsFactBox)], PageParts.Allowed(list, PartArea.FactBox, Sample, noContacts).Select(p => p.Page.ClrType));

        // Sin ejecutar la página del FactBox, tampoco.
        var noFactBox = new DenyPages(typeof(CustomerDetailsFactBox));
        Assert.Equal([typeof(CustomerContactsPart)], PageParts.Allowed(list, PartArea.FactBox, Sample, noFactBox).Select(p => p.Page.ClrType));
        Assert.False(PageParts.Any(card, PartArea.FactBox, Sample, noFactBox));
    }

    private sealed class AllowAllPermissionsForTest : IPermissions
    {
        public bool IsSuper => true;
        public bool Can(Type entityType, TablePermission permission) => true;
        public bool CanRun(Type pageType) => true;
        public void Require(Type entityType, TablePermission permission) { }
        public void RequireRun(Type pageType) { }
    }

    private sealed class DenyPages(params Type[] denied) : IPermissions
    {
        public bool IsSuper => false;
        public bool Can(Type entityType, TablePermission permission) => true;
        public bool CanRun(Type pageType) => !denied.Contains(pageType);
        public void Require(Type entityType, TablePermission permission) { }
        public void RequireRun(Type pageType) { if (!CanRun(pageType)) throw new PermissionDeniedException(pageType.Name); }
    }

    [Fact]
    public void Sample_declares_parts_and_factboxes()
    {
        var list = Sample.FindPage(typeof(CustomerList).FullName!)!;
        Assert.Equal([nameof(Customer.Tags)], list.Layout.FilterFields.Select(f => f.Property.Name));
        Assert.Equal([PartArea.FactBox, PartArea.FactBox], list.Layout.Parts.Select(p => p.Area));
        Assert.Equal(typeof(CustomerDetailsFactBox), list.Layout.Parts[0].PartPageType);
        Assert.Empty(list.Layout.Parts[0].Links);
        var contacts = list.Layout.Parts[1];
        Assert.Equal(typeof(CustomerContactsPart), contacts.PartPageType);
        var link = Assert.Single(contacts.Links);
        Assert.Equal((nameof(CustomerContact.CustomerNo), nameof(Customer.No)), (link.PartProperty.Name, link.HostProperty.Name));

        var card = Sample.FindPage(typeof(CustomerCard).FullName!)!;
        Assert.Equal([PartArea.Content, PartArea.Content, PartArea.FactBox], card.Layout.Parts.Select(p => p.Area));
        Assert.Equal("Contact persons", card.Layout.Parts[0].Caption);
        Assert.Equal("Comments", card.Layout.Parts[1].Caption);

        var part = Sample.FindPage(typeof(CustomerContactsPart).FullName!)!;
        Assert.Equal(PageKind.ListPart, part.Kind);
        Assert.False(part.Searchable, "una subpágina no sale en Ctrl+K");
        Assert.Equal(typeof(CustomerContactCard), part.Layout.CardPageType);

        var factBox = Sample.FindPage(typeof(CustomerDetailsFactBox).FullName!)!;
        Assert.Equal(PageKind.FactBox, factBox.Kind);
        var group = Assert.Single(factBox.Layout.Groups);
        Assert.Equal(9, group.Fields.Count);
        Assert.All(group.Fields, f => Assert.True(f.ReadOnly));
        Assert.Equal("N2", group.Fields[2].Format);
        Assert.Equal(FieldControl.Barcode, group.Fields[7].Control);
    }

    [Fact]
    public void Links_become_filters_and_defaults()
    {
        var card = Sample.FindPage(typeof(CustomerCard).FullName!)!;
        var customer = new Customer { No = "C100" };
        var filters = PartLinks.Filters(card.Layout.Parts[0].Links, customer);
        var filter = Assert.Single(filters);
        Assert.Equal(new ListFilter(nameof(CustomerContact.CustomerNo), ListOperator.Equals, "C100"), filter);
        Assert.Empty(PartLinks.Filters(card.Layout.Parts[0].Links, null));

        var contact = new CustomerContact();
        PartLinks.ApplyDefaults(contact, filters);
        Assert.Equal("C100", contact.CustomerNo);
    }

    [Fact]
    public void Part_that_is_not_a_page_is_WK0020()
    {
        _ = Expressions;
        var assembly = DynamicAssembly.Compile("t.parts1", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            public class Other : TableEntity { }
            public class ThingCard : CardPage<Thing> { protected override void Build(CardBuilder<Thing> card) { card.Part<ThingList>(); } }
            public class ThingList : ListPage<Thing> { protected override void Build(ListBuilder<Thing> list) { list.Column(t => t.No); } }
            """.Replace("public class Other : TableEntity { }", ""));
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        var error = Assert.Single(errors);
        Assert.Equal(MetadataErrorCodes.InvalidPagePart, error.Code);
        Assert.Contains("only FactBoxPage and ListPartPage go there", error.Message);
    }

    [Fact]
    public void Link_with_different_types_is_WK0021()
    {
        _ = Expressions;
        var assembly = DynamicAssembly.Compile("t.parts2", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("count")] public int Count { get; set; } }
            [Table("line")] public class Line : TableEntity { [Field("thing_no")] public string ThingNo { get; set; } = ""; [Field("qty")] public decimal Qty { get; set; } }
            public class ThingCard : CardPage<Thing> { protected override void Build(CardBuilder<Thing> card) { card.Part<Lines>().Link<Line>(l => l.Qty, t => t.Count); card.FactBox<Lines>().Name("LinesBox").Link<Line>(l => l.ThingNo, t => t.No); } }
            public class Lines : ListPartPage<Line> { protected override void Build(ListBuilder<Line> list) { list.Column(l => l.ThingNo); } }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        var error = Assert.Single(errors);
        Assert.Equal(MetadataErrorCodes.InvalidPartLink, error.Code);
        Assert.Contains("the fields must have the same type", error.Message);
    }

    public static TheoryData<string, string, ListOperator, object?, object?> Syntax => new()
    {
        { nameof(Customer.No), "C100", ListOperator.Equals, "C100", null },
        { nameof(Customer.No), "<>C100", ListOperator.NotEquals, "C100", null },
        { nameof(Customer.Name), "Ac*", ListOperator.StartsWith, "Ac", null },
        { nameof(Customer.Name), "*me", ListOperator.EndsWith, "me", null },
        { nameof(Customer.Name), "*cm*", ListOperator.Contains, "cm", null },
        { nameof(Customer.Email), "''", ListOperator.IsEmpty, null, null },
        { nameof(Customer.Email), "<>''", ListOperator.IsNotEmpty, null, null },
        { nameof(Customer.CreditLimit), "1000..5000", ListOperator.Between, 1000m, 5000m },
        { nameof(Customer.CreditLimit), "1000..", ListOperator.GreaterOrEqual, 1000m, null },
        { nameof(Customer.CreditLimit), "..5000", ListOperator.LessOrEqual, 5000m, null },
        { nameof(Customer.CreditLimit), ">1000", ListOperator.GreaterThan, 1000m, null },
        { nameof(Customer.CreditLimit), "<=1000", ListOperator.LessOrEqual, 1000m, null },
        { nameof(Customer.Blocked), "Yes", ListOperator.IsTrue, null, null },
        { nameof(Customer.Blocked), "<>yes", ListOperator.IsFalse, null, null },
        { nameof(Customer.Kind), "person", ListOperator.Equals, "Person", null },
        { nameof(Customer.CustomerSince), "2024-01-01..", ListOperator.GreaterOrEqual, new DateOnly(2024, 1, 1), null },
    };

    [Theory, MemberData(nameof(Syntax))]
    public void Filter_syntax_parses_like_business_central(string property, string text, ListOperator op, object? value, object? end)
    {
        var field = Sample.Table(typeof(Customer)).Field(property);
        var filter = ListFilterSyntax.Parse(field, text, out var error);
        Assert.Null(error);
        Assert.NotNull(filter);
        Assert.Equal(op, filter.Operator);
        Assert.Equal(value, filter.Value);
        Assert.Equal(end, filter.ValueEnd);
    }

    [Fact]
    public void Filter_syntax_alternatives_and_errors()
    {
        var table = Sample.Table(typeof(Customer));
        var filter = ListFilterSyntax.Parse(table.Field(nameof(Customer.Kind)), "Company|Person", out var error)!;
        Assert.Null(error);
        Assert.Equal(ListOperator.In, filter.Operator);
        Assert.Equal(["Company", "Person"], Assert.IsType<object[]>(filter.Value).Cast<string>());

        Assert.Null(ListFilterSyntax.Parse(table.Field(nameof(Customer.Name)), "  ", out error));
        Assert.Null(error);
        Assert.Null(ListFilterSyntax.Parse(table.Field(nameof(Customer.CreditLimit)), "abc", out error));
        Assert.Equal("'abc' is not a number.", error);
        Assert.Null(ListFilterSyntax.Parse(table.Field(nameof(Customer.Kind)), "Alien", out error));
        Assert.StartsWith("Use one of:", error);
        Assert.Null(ListFilterSyntax.Parse(table.Field(nameof(Customer.CreditLimit)), "(1|2", out error));
        Assert.Contains("not closed", error);

        // Lo que no cabe en un filtro de columna viaja con la sintaxis de filtros entera: comodines en medio, Y, fechas relativas.
        Assert.Equal(ListFilter.Of("Name", "a*b"), ListFilterSyntax.Parse(table.Field(nameof(Customer.Name)), "a*b", out error));
        Assert.Equal(ListFilter.Of("CreditLimit", "1000..5000&<>2500"), ListFilterSyntax.Parse(table.Field(nameof(Customer.CreditLimit)), "1000..5000&<>2500", out error));
        Assert.Equal(ListFilter.Of("CustomerSince", "-CM..t"), ListFilterSyntax.Parse(table.Field(nameof(Customer.CustomerSince)), "-CM..t", out error));
        // Y el texto también se compara y va por rangos.
        Assert.Equal(new ListFilter("Name", ListOperator.GreaterThan, "a"), ListFilterSyntax.Parse(table.Field(nameof(Customer.Name)), ">a", out error));
        Assert.Null(error);
    }

    [Fact]
    public void Filter_syntax_round_trips_through_the_grid_condition()
    {
        var table = Sample.Table(typeof(Customer));
        foreach (var (property, text) in new[] { (nameof(Customer.No), "<>C100"), (nameof(Customer.Name), "Ac*"), (nameof(Customer.CreditLimit), "1000..5000"), (nameof(Customer.Blocked), "No"), (nameof(Customer.Kind), "Person") })
        {
            var field = table.Field(property);
            var condition = GridRequests.ToCondition(ListFilterSyntax.Parse(field, text, out _)!);
            Assert.Equal(text, ListFilterSyntax.Format(field, condition));
        }
        Assert.Equal(string.Empty, ListFilterSyntax.Format(table.Field(nameof(Customer.No)), null));
        Assert.Equal("In Last 3 Days", ListFilterSyntax.Format(table.Field(nameof(Customer.CustomerSince)), new FilterCondition { Field = nameof(Customer.CustomerSince), Operator = FilterOperator.InLast, Value = 3d, ValueEnd = InLastPeriod.Days }));
    }
}
