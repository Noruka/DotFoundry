using Acme.Customers;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Los controles de Blueprint por campo: el que toca por tipo, los que admite cada tipo y los errores DF0040/DF0041.</summary>
public class FieldControlsTests
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(Customer).Assembly);
    private static readonly TableMetadata Table = Model.Table(typeof(Customer));

    private static PageFieldLayout Layout(string property, FieldControl control = FieldControl.Default)
        => new(typeof(Customer).GetProperty(property)!, null, control, null, null, false);

    [Theory]
    [InlineData(nameof(Customer.Name), FieldControl.Text)]
    [InlineData(nameof(Customer.Blocked), FieldControl.Switch)]
    [InlineData(nameof(Customer.Kind), FieldControl.Select)]
    [InlineData(nameof(Customer.Channels), FieldControl.MultiSelect)]   // [Flags]
    [InlineData(nameof(Customer.OpeningTime), FieldControl.Time)]
    [InlineData(nameof(Customer.CustomerSince), FieldControl.Date)]
    [InlineData(nameof(Customer.LastContactAt), FieldControl.Date)]
    [InlineData(nameof(Customer.CreditLimit), FieldControl.Number)]
    [InlineData(nameof(Customer.Logo), FieldControl.File)]
    public void Default_control_follows_the_field_type(string property, FieldControl expected)
        => Assert.Equal(expected, FieldControls.Resolve(Table.Field(property), Layout(property)));

    [Fact]
    public void Relation_defaults_to_lookup_and_style_defaults_to_badge()
    {
        var invoices = Model.Table(typeof(SalesInvoice));
        Assert.Equal(FieldControl.Lookup, FieldControls.Resolve(invoices.Field(nameof(SalesInvoice.CustomerNo)), new(typeof(SalesInvoice).GetProperty(nameof(SalesInvoice.CustomerNo))!, null, FieldControl.Default, null, null, false)));
        var styled = Layout(nameof(Customer.Balance)) with { Style = FieldStyle.Favorable };
        Assert.Equal(FieldControl.Badge, FieldControls.Resolve(Table.Field(nameof(Customer.Balance)), styled));
        Assert.True(FieldControls.IsReadOnlyControl(FieldControl.Badge));
        Assert.False(FieldControls.IsReadOnlyControl(FieldControl.Rating));
    }

    [Theory]
    [InlineData(FieldControl.Rating, typeof(int), true)]
    [InlineData(FieldControl.Rating, typeof(string), false)]
    [InlineData(FieldControl.Tags, typeof(string), true)]
    [InlineData(FieldControl.Tags, typeof(int), false)]
    [InlineData(FieldControl.Time, typeof(TimeOnly), true)]
    [InlineData(FieldControl.Time, typeof(DateOnly), false)]
    [InlineData(FieldControl.MultiSelect, typeof(ContactChannel), true)]
    [InlineData(FieldControl.MultiSelect, typeof(CustomerKind), false)]
    [InlineData(FieldControl.Radio, typeof(CustomerKind), true)]
    [InlineData(FieldControl.Radio, typeof(ContactChannel), false)]
    [InlineData(FieldControl.Image, typeof(byte[]), true)]
    [InlineData(FieldControl.Image, typeof(string), true)]
    [InlineData(FieldControl.Image, typeof(int), false)]
    [InlineData(FieldControl.Checkbox, typeof(bool), true)]
    [InlineData(FieldControl.Progress, typeof(decimal), true)]
    [InlineData(FieldControl.Badge, typeof(DateOnly), true)]
    public void Each_control_accepts_only_its_types(FieldControl control, Type type, bool accepted)
        => Assert.Equal(accepted, FieldControls.Accepts(control, type));

    [Fact]
    public void Control_that_does_not_fit_the_type_is_WK0040()
    {
        var assembly = DynamicAssembly.Compile("t.ctl1", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("stars")] public int Stars { get; set; } }
            public class ThingCard : CardPage<Thing> { protected override void Build(CardBuilder<Thing> card) { card.Group("G", g => { g.Field(t => t.No).Control(FieldControl.Slider); g.Field(t => t.Stars).Control(FieldControl.Rating); }); } }
            """);
        var error = Assert.Single(Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors);
        Assert.Equal(MetadataErrorCodes.InvalidControl, error.Code);
        Assert.Contains("cannot use the Slider control", error.Message);
        Assert.Equal("ThingCard.No", error.Object);
    }

    [Fact]
    public void Bad_range_mask_or_style_is_WK0041()
    {
        var assembly = DynamicAssembly.Compile("t.ctl2", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("qty")] public int Qty { get; set; } [Field("code")] public string? Code { get; set; } }
            public class ThingList : ListPage<Thing> { protected override void Build(ListBuilder<Thing> list) {
                list.Column(t => t.Qty).Control(FieldControl.Stepper).Range(10, 1);          // Min > Max
                list.Column(t => t.No).Range(0, 10);                                           // Range en un texto
                list.Column(t => t.Code).Control(FieldControl.Masked);                         // Masked sin Mask
                list.Column(t => t.Qty).Control(FieldControl.Rating).Style(FieldStyle.Strong); // Style en un control que no es Badge
            } }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly)).Errors;
        Assert.Equal(4, errors.Count);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.InvalidControlOptions, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("invalid Range"));
        Assert.Contains(errors, e => e.Message.Contains("Range but is not numeric"));
        Assert.Contains(errors, e => e.Message.Contains("needs Mask"));
        Assert.Contains(errors, e => e.Message.Contains("only Badge shows styles"));
    }

    [Fact]
    public void Valid_controls_and_layouts_compile()
    {
        var assembly = DynamicAssembly.Compile("t.ctl3", """
            [Flags] public enum Days { None = 0, Mon = 1, Tue = 2 }
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("days")] public Days Days { get; set; } [Field("at")] public TimeOnly? At { get; set; } [Field("pct")] public double Pct { get; set; } [Field("tags")] public string? Tags { get; set; } }
            public class ThingCard : CardPage<Thing> { protected override void Build(CardBuilder<Thing> card) {
                card.Layout(CardLayout.Tabs);
                card.Group("A", g => { g.Description("d").Columns(1).Collapsed(); g.Field(t => t.No).Control(FieldControl.Barcode).Format("Code39").Help("h").Importance(Importance.Promoted); g.Field(t => t.Days); g.Field(t => t.At); });
                card.Group("B", g => { g.Field(t => t.Pct).Control(FieldControl.Slider).Range(0, 1, 0.1).FullWidth(); g.Field(t => t.Tags).Control(FieldControl.Tags).Placeholder("p"); });
            } }
            """);
        var model = MetadataCompiler.Compile(assembly);
        var card = Assert.Single(model.Pages);
        Assert.Equal(CardLayout.Tabs, card.Layout.Layout);
        var a = card.Layout.Groups[0];
        Assert.Equal(("d", 1, true), (a.Description, a.Columns, a.Collapsed));
        Assert.Equal(FieldControl.MultiSelect, FieldControls.Resolve(card.Table.Field("Days"), a.Fields[1]));
        Assert.Equal(FieldControl.Time, FieldControls.Resolve(card.Table.Field("At"), a.Fields[2]));
        Assert.True(card.Layout.Groups[1].Fields[0].FullWidth);
        Assert.Equal("p", card.Layout.Groups[1].Fields[1].Placeholder);
        Assert.Equal("h", a.Fields[0].Help);
    }

    [Fact]
    public void Group_columns_must_be_one_or_two()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ThreeColumns().BuildLayout());

    private sealed class ThreeColumns : CardPage<Customer>
    {
        protected override void Build(CardBuilder<Customer> card) => card.Group("G", g => g.Columns(3));
    }
}
