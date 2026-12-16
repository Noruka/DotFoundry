using System.Text;
using Acme.Customers;
using BlazorBlueprint.Icons.Lucide.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>The built-in icons (<see cref="Icon"/>) against the Lucide set the UI ships.</summary>
public sealed class IconTests
{
    private static string SourcePath => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "DotFoundry.Sdk", "Pages", "Icon.g.cs");

    /// <summary>
    /// <c>Icon.g.cs</c> lists exactly the icons of the Blazor Blueprint version in use. After a Blueprint update this test
    /// fails and writes the new file next to the test assembly: copy it over <c>src/DotFoundry.Sdk/Pages/Icon.g.cs</c>.
    /// </summary>
    [Fact]
    public void Icon_class_matches_the_Lucide_icons_of_Blueprint()
    {
        var expected = Generate(LucideIconData.GetAvailableIcons());
        var actual = File.Exists(SourcePath) ? File.ReadAllText(SourcePath).ReplaceLineEndings("\n") : "";
        if (actual == expected) return;
        var regenerated = Path.Combine(AppContext.BaseDirectory, "Icon.g.cs");
        File.WriteAllText(regenerated, expected);
        Assert.Fail($"src/DotFoundry.Sdk/Pages/Icon.g.cs does not match the Lucide icons of Blazor Blueprint; copy {regenerated} over it.");
    }

    [Fact]
    public void Every_built_in_icon_is_drawn_by_the_UI()
    {
        Assert.Equal(LucideIconData.IconCount, Icon.All.Count);
        Assert.All(Icon.All, name => Assert.True(LucideIconData.IconExists(name), name));
        Assert.Equal("shopping-cart", Icon.ShoppingCart);
        Assert.True(Icon.IsBuiltIn("trending-up"));
        Assert.False(Icon.IsBuiltIn("no-such-icon"));
        Assert.True(Icon.IsExtensionIcon("acme.customers:truck-trailer"));
    }

    private const string Truck = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" onload="alert(1)">
          <script>alert(1)</script>
          <style>path { fill: red }</style>
          <foreignObject><div xmlns="http://www.w3.org/1999/xhtml">hi</div></foreignObject>
          <a href="https://example.com"><path d="M1 1h2" /></a>
          <use href="#x" />
          <g transform="translate(1 1)" onclick="alert(1)"><path d="M14 18V6a2 2 0 0 0-2-2H4" style="fill:url(https://example.com/x)" /></g>
          <circle cx="7" cy="18" r="2" fill="javascript:alert(1)" />
        </svg>
        """;

    [Fact]
    public void Sanitizing_keeps_only_drawing_elements_and_presentation_attributes()
    {
        var icon = ExtensionIconReader.Sanitize("truck", new MemoryStream(Encoding.UTF8.GetBytes(Truck)), out var error);
        Assert.Null(error);
        Assert.NotNull(icon);
        Assert.Equal("0 0 24 24", icon.ViewBox);
        Assert.Equal("none", icon.Attributes["fill"]);
        Assert.Equal("currentColor", icon.Attributes["stroke"]);
        Assert.False(icon.Attributes.ContainsKey("onload"));
        Assert.Equal("""<g transform="translate(1 1)"><path d="M14 18V6a2 2 0 0 0-2-2H4"/></g><circle cx="7" cy="18" r="2"/>""", icon.Body);
        var svg = ExtensionIconReader.ToSvg(icon, 16, "text-muted-foreground");
        Assert.StartsWith("""<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" """, svg);
        Assert.DoesNotContain("alert", svg);
        Assert.DoesNotContain("example.com", svg);
    }

    [Theory]
    [InlineData("<svg", "is not valid XML")]
    [InlineData("""<!DOCTYPE svg [<!ENTITY x "y">]><svg xmlns="http://www.w3.org/2000/svg"><path d="M1 1"/></svg>""", "is not valid XML")]
    [InlineData("""<html><path d="M1 1"/></html>""", "is not an SVG")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="javascript:1"><path d="M1 1"/></svg>""", "invalid viewBox")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""", "nothing to draw")]
    public void Unusable_files_are_rejected(string svg, string reason)
    {
        Assert.Null(ExtensionIconReader.Sanitize("bad", new MemoryStream(Encoding.UTF8.GetBytes(svg)), out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void An_icon_without_colors_is_drawn_in_the_text_color()
    {
        var icon = ExtensionIconReader.Sanitize("dot", new MemoryStream("""<svg xmlns="http://www.w3.org/2000/svg"><circle cx="12" cy="12" r="4"/></svg>"""u8.ToArray()), out _);
        Assert.Equal("currentColor", icon!.Attributes["fill"]);
    }

    [Fact]
    public void Sample_extension_icon_is_compiled_into_the_model()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        Assert.Equal("acme.customers:credit-limit", Acme.Customers.ExtensionIcons.CreditLimit);
        var icon = model.FindIcon(Acme.Customers.ExtensionIcons.CreditLimit);
        Assert.NotNull(icon);
        Assert.Contains("<rect", icon.Body);
        Assert.Null(model.FindIcon("acme.customers:no-such-icon"));
        Assert.Null(model.FindIcon(Icon.Check));
        var action = model.FindPage(typeof(CustomerList).FullName!)!.FindAction("RaiseCreditLimit");
        Assert.Equal(Acme.Customers.ExtensionIcons.CreditLimit, action?.Icon);
    }

    [Fact]
    public void Extension_icons_from_resources_and_unknown_icons()
    {
        const string Code = """
            [Table("thing")] public class Thing : TableEntity { [Field("no")] public string No { get; set; } = ""; }
            [Page] public class ThingList : ListPage<Thing>
            {
                protected override void Build(ListBuilder<Thing> list) => list.Column(t => t.No);
                [PageAction("Own", Icon = "t.icons:truck")] public void Own() { }
                [PageAction("Built in", Icon = Icon.Truck)] public void BuiltIn() { }
            }
            """;
        var ok = DynamicAssembly.Compile("t.icons", Code, resources: new Dictionary<string, string> { ["Icons/truck.svg"] = Truck });
        Assert.NotNull(MetadataCompiler.Compile(ok).FindIcon("t.icons:truck"));

        var missing = DynamicAssembly.Compile("t.icons", Code.Replace("t.icons:truck", "t.icons:lorry").Replace("Icon.Truck", "\"lorry\""),
            resources: new Dictionary<string, string> { ["Icons/truck.svg"] = Truck, ["Icons/Bad_Name.svg"] = Truck, ["Icons/broken.svg"] = "<svg" });
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(missing)).Errors;
        Assert.Equal(2, errors.Count(e => e.Code == MetadataErrorCodes.UnknownIcon));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.UnknownIcon && e.Message.Contains("no installed extension"));
        Assert.Equal(2, errors.Count(e => e.Code == MetadataErrorCodes.InvalidIconFile));
    }

    internal static string Generate(IEnumerable<string> names)
    {
        var sb = new StringBuilder();
        sb.Append("""
            // <auto-generated>
            // The Lucide icons of Blazor Blueprint, one constant per icon. Do not edit: IconTests regenerates it.
            // </auto-generated>
            namespace DotFoundry.Pages;

            public static partial class Icon
            {

            """);
        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            sb.Append("    /// <summary>Lucide icon <c>").Append(name).Append("</c>.</summary>\n");
            sb.Append("    public const string ").Append(MemberName(name)).Append(" = \"").Append(name).Append("\";\n");
        }
        sb.Append("}\n");
        return sb.ToString().ReplaceLineEndings("\n");
    }

    /// <summary><c>arrow-up-right</c> → <c>ArrowUpRight</c>, <c>rows-3</c> → <c>Rows3</c>.</summary>
    internal static string MemberName(string name)
        => string.Concat(name.Split('-').Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
}
