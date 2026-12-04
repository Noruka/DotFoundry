using Acme.Customers;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.UI;

namespace DotFoundry.Tests;

/// <summary>Direcciones legibles de las páginas (Shiruka, 10/10/2026): slugs, clave en la ruta, filtros en la query y resolución.</summary>
public class PageRoutesTests
{
    private static readonly MetadataModel Sample = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly System.Reflection.Assembly Expressions = typeof(System.Linq.Expressions.Expression).Assembly;

    private static PageMetadata Page<T>() => Sample.FindPage(typeof(T).FullName!)!;

    [Fact]
    public void Slugs_come_from_the_caption_in_lower_case_with_dashes_and_without_accents()
    {
        Assert.Equal("customers", PageRoutes.Slugify("Customers"));
        Assert.Equal("customers-scroll", PageRoutes.Slugify("Customers (scroll)"));
        Assert.Equal("facturas-de-venta", PageRoutes.Slugify("Facturas de venta"));
        Assert.Equal("relacion-dos", PageRoutes.Slugify("Relación Dos"));
    }

    [Fact]
    public void A_list_is_its_slug_and_its_declared_card_shares_it_with_the_key_in_the_path()
    {
        Assert.Equal("customers", PageRoutes.For(Sample, Page<CustomerList>()));
        Assert.Equal("customers/new", PageRoutes.For(Sample, Page<CustomerCard>()));
        var row = new Customer { No = "C 01/A", Name = "Ana" };
        Assert.Equal("customers/C%2001%2FA", PageRoutes.For(Sample, Page<CustomerCard>(), row));
        // Una ficha que no es la declarada de ninguna lista usa su propio caption.
        Assert.Equal("customer-tabs/C0001", PageRoutes.For(Sample, Page<CustomerTabsCard>(), new Customer { No = "C0001" }));
        // Una tabla sin clave propia va por su SystemId.
        var contact = new CustomerContact { SystemId = Guid.Parse("11111111-2222-3333-4444-555555555555") };
        Assert.Equal("customer-contact-card/11111111-2222-3333-4444-555555555555", PageRoutes.For(Sample, Page<CustomerContactCard>(), contact));
    }

    [Fact]
    public void A_path_resolves_to_the_list_or_to_the_card_with_its_key()
    {
        var list = PageRoutes.Resolve(Sample, "/customers");
        Assert.NotNull(list);
        Assert.Same(Page<CustomerList>(), list.Page);
        Assert.Empty(list.Key);

        var card = PageRoutes.Resolve(Sample, "/customers/C%2001%2FA");
        Assert.NotNull(card);
        Assert.Same(Page<CustomerCard>(), card.Page);
        Assert.Equal(["C 01/A"], card.Key);
        Assert.True(card.IsRecord);

        var fresh = PageRoutes.Resolve(Sample, "/customers/new")!;
        Assert.True(fresh.IsNew);
        Assert.Same(Page<CustomerCard>(), fresh.Page);

        Assert.Same(Page<CustomerTabsCard>(), PageRoutes.Resolve(Sample, "/customer-tabs/C0001")!.Page);
        Assert.Same(Page<CustomerScrollList>(), PageRoutes.Resolve(Sample, "/customers-scroll")!.Page);
        Assert.Null(PageRoutes.Resolve(Sample, "/nowhere"));
        Assert.Null(PageRoutes.Resolve(Sample, "/customer-tabs"));   // una ficha sola, sin clave, no es una dirección
    }

    [Fact]
    public void The_key_in_the_path_becomes_equality_filters_in_the_type_of_each_key_field()
    {
        var filters = PageRoutes.KeyFilters(Page<CustomerCard>().Table, ["C0001"]);
        Assert.NotNull(filters);
        var filter = Assert.Single(filters);
        Assert.Equal(("No", ListOperator.Equals, (object)"C0001"), (filter.Property, filter.Operator, filter.Value));
        // Una clave con otro número de tramos no encaja.
        Assert.Null(PageRoutes.KeyFilters(Page<CustomerCard>().Table, ["a", "b"]));
    }

    [Fact]
    public void Filters_travel_in_the_query_with_the_bc_syntax_and_come_back_equal()
    {
        var table = Page<CustomerList>().Table;
        IReadOnlyList<ListFilter> filters =
        [
            new("Blocked", ListOperator.IsTrue),
            new("CreditLimit", ListOperator.Between, 100m, 5000m),
            new("Name", ListOperator.StartsWith, "Rel"),
            new("Status", ListOperator.Equals, CustomerStatus.OnHold),
        ];
        var url = PageRoutes.For(Sample, Page<CustomerList>(), filters);
        Assert.StartsWith("customers?", url);
        Assert.Contains("Blocked=Yes", url);
        Assert.Contains("CreditLimit=100..5000", url);
        Assert.Contains("Name=Rel*", url);

        var back = PageRoutes.FiltersFrom(table, "https://host" + url);
        Assert.Equal(filters.Select(f => (f.Property, f.Operator)), back.Select(f => (f.Property, f.Operator)));
        Assert.Equal("Rel", back[2].Value);
        Assert.Same(CustomerStatus.OnHold, back[3].Value);   // un enumerado extensible vuelve como su valor
        // Lo que la sintaxis no expresa va en bruto y vuelve igual.
        var relative = PageRoutes.FiltersFrom(table, "https://host/default/production/" + PageRoutes.For(Sample, Page<CustomerList>(), [new("CustomerSince", ListOperator.InLast, 7, "Days")]));
        var only = Assert.Single(relative);
        Assert.Equal(ListOperator.InLast, only.Operator);
        // Una clave de la query que no es un campo se ignora.
        Assert.Empty(PageRoutes.FiltersFrom(table, "https://host/customers?utm=1"));
    }
}
