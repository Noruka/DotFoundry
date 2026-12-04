using Acme.Customers;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.UI.Services;

namespace DotFoundry.Tests;

/// <summary>Starting width of a list column without one: from its title and the kind of value, within bounds.</summary>
public class ColumnWidthsTests
{
    private static readonly TableMetadata Table = MetadataCompiler.Compile(typeof(Customer).Assembly).Table(typeof(Customer));

    private static int Width(string property, string? title = null)
    {
        var field = Table.Field(property);
        return ColumnWidths.Default(field, new(typeof(Customer).GetProperty(property)!, null, FieldControl.Default, null, null, false), title ?? field.Caption);
    }

    [Fact]
    public void Width_follows_the_kind_of_value()
    {
        Assert.True(Width(nameof(Customer.Blocked)) < Width(nameof(Customer.CreditLimit)));
        Assert.True(Width(nameof(Customer.CustomerSince)) < Width(nameof(Customer.Name)));
        Assert.True(Width(nameof(Customer.Name)) > Width(nameof(Customer.No)));
    }

    [Fact]
    public void A_long_title_widens_the_column_and_every_width_stays_within_bounds()
    {
        Assert.True(Width(nameof(Customer.Blocked), "Blocked for new orders and shipments") > Width(nameof(Customer.Blocked)));
        Assert.Equal(ColumnWidths.Max, Width(nameof(Customer.Blocked), new string('x', 200)));
        foreach (var field in Table.Fields.Where(f => f.Property.DeclaringType == typeof(Customer)))
            Assert.InRange(Width(field.Property.Name), ColumnWidths.Min, ColumnWidths.Max);
        Assert.Equal("120px", ColumnWidths.Css(120));
    }
}
