using DotFoundry.Sdk.Analyzers;
using DotFoundry.Metadata;

namespace DotFoundry.Tests;

public class IdentifiersTests
{
    [Theory]
    [InlineData("Customer", "customer")]
    [InlineData("CreditLimit", "credit_limit")]
    [InlineData("VATNo", "vat_no")]
    [InlineData("Address2", "address2")]
    [InlineData("Acme.Sales", "acme_sales")]
    [InlineData("no", "no")]
    [InlineData("ShipToCode", "ship_to_code")]
    public void ToSnakeCase_follows_postgres_naming(string name, string expected)
    {
        Assert.Equal(expected, Identifiers.ToSnakeCase(name));
        // El analizador lleva su propia copia; las dos tienen que coincidir siempre.
        Assert.Equal(expected, SnakeCase.From(name));
    }

    [Theory]
    [InlineData("customer", true)]
    [InlineData("credit_limit", true)]
    [InlineData("Customer", false)]
    [InlineData("1st", false)]
    [InlineData("credit-limit", false)]
    [InlineData("", false)]
    public void IsValid_accepts_only_snake_case(string name, bool valid)
    {
        Assert.Equal(valid, Identifiers.IsValid(name));
        Assert.Equal(valid, SnakeCase.IsValid(name));
    }
}
