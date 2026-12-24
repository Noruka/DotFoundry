using DotFoundry.Data;

namespace DotFoundry.Tests;

public class SqlIdentifiersTests
{
    [Theory]
    [InlineData("customer", "\"customer\"")]
    [InlineData("a\"; drop table x; --", "\"a\"\"; drop table x; --\"")]
    public void An_identifier_cannot_close_its_quotes(string name, string quoted) => Assert.Equal(quoted, SqlIdentifiers.Quote(name));

    [Fact]
    public void A_name_with_its_schema_quotes_both() => Assert.Equal("\"ac\"\"me\".\"customer\"", SqlIdentifiers.Quote("ac\"me", "customer"));

    [Fact]
    public void A_literal_doubles_its_quotes() => Assert.Equal("'O''Brien'", SqlIdentifiers.Literal("O'Brien"));
}
