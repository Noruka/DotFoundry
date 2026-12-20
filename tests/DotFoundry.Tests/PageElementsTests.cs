using System.Reflection;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// A page layout as a tree of named elements: zones, rows, tabs, subpages anywhere, page extension anchors and errors
/// DF0022–DF0028.
/// </summary>
public class PageElementsTests
{
    // Pages use expressions; the assembly must be loaded before compiling them with Roslyn.
    private static readonly Assembly Expressions = typeof(System.Linq.Expressions.Expression).Assembly;

    private const string Tables = """
        [Table("order_header")] public class Order : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("customer_no")] public string CustomerNo { get; set; } = "";
            [Field("note")] public string Note { get; set; } = "";
            [Field("amount")] public decimal Amount { get; set; }
        }
        [Table("order_line")] public class OrderLine : TableEntity
        {
            [Key, Field("order_no")] public string OrderNo { get; set; } = "";
            [Key, Field("line_no")] public int LineNo { get; set; }
            [Field("item_no")] public string ItemNo { get; set; } = "";
        }
        [Table("item")] public class Item : TableEntity
        {
            [Key, Field("no")] public string No { get; set; } = "";
            [Field("description")] public string Description { get; set; } = "";
        }
        public class OrderLines : ListPartPage<OrderLine> { protected override void Build(ListBuilder<OrderLine> list) { list.Column(l => l.LineNo); list.Column(l => l.ItemNo); } }
        public class ItemDetails : FactBoxPage<Item> { protected override void Build(FactBoxBuilder<Item> f) { f.Field(i => i.Description); } }
        public class OrderTotals : FactBoxPage<Order> { protected override void Build(FactBoxBuilder<Order> f) { f.Field(o => o.Amount); } }
        """;

    private static MetadataModel Compile(string id, string code)
    {
        _ = Expressions;
        return MetadataCompiler.Compile(DynamicAssembly.Compile(id, Tables + code));
    }

    private static IReadOnlyList<MetadataError> Errors(string id, string code)
    {
        _ = Expressions;
        return Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(DynamicAssembly.Compile(id, Tables + code))).Errors;
    }

    private static PageMetadata Page(MetadataModel model, string name) => model.Pages.Single(p => p.ClrType.Name == name);

    [Fact]
    public void A_card_paints_groups_parts_rows_and_tabs_in_the_declared_order()
    {
        var model = Compile("t.el1", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => { g.Field(o => o.No); g.Field(o => o.CustomerNo); });
                    card.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                    card.Content(c =>
                    {
                        c.Row("Below", r => { r.Part<OrderTotals>().Span(4); r.Group("Notes", g => g.Field(o => o.Note)).Span(8); });
                        c.Tabs("More", t => t.Tab("Amounts", a => a.Group("Money", g => g.Field(o => o.Amount))));
                    });
                    card.Start(s => s.Part<ItemDetails>().FromPart<OrderLines>().Link<Item, OrderLine>(i => i.No, l => l.ItemNo));
                    card.FactBox<OrderTotals>().Name("TotalsBox");
                }
            }
            """);
        var layout = Page(model, "OrderCard").Layout;
        Assert.Equal(["General", "OrderLines", "Below", "More"], layout.Content.Select(e => e.Name));
        var row = Assert.IsType<RowElement>(layout.Content[2]);
        Assert.Equal([("OrderTotals", 4), ("Notes", 8)], row.Children.Select(c => (c.Name, c.Span)));
        var tab = Assert.Single(Assert.IsType<TabsElement>(layout.Content[3]).Tabs);
        Assert.Equal("Amounts", tab.Name);

        // Groups and subpages are still derived from the tree, each subpage with its zone's area.
        Assert.Equal(["General", "Notes", "Money"], layout.Groups.Select(g => g.Caption));
        Assert.Equal([("OrderLines", PartArea.Content), ("OrderTotals", PartArea.Content), ("ItemDetails", PartArea.Start), ("TotalsBox", PartArea.FactBox)],
            layout.Parts.Select(p => (p.ElementName, p.Area)));
        Assert.Equal("OrderLines", layout.Parts.Single(p => p.ElementName == "ItemDetails").FromPart);
    }

    [Fact]
    public void A_list_puts_its_table_first_and_what_follows_below_it()
    {
        var model = Compile("t.el2", """
            public class OrderList : ListPage<Order>
            {
                protected override void Build(ListBuilder<Order> list)
                {
                    list.Column(o => o.No);
                    list.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                    list.Content(c => c.Group("Summary", g => g.Field(o => o.Note)));
                    list.FactBox<OrderTotals>();
                }
            }
            public class OrderListTop : ListPage<Order>
            {
                protected override void Build(ListBuilder<Order> list)
                {
                    list.Column(o => o.No);
                    list.Content(c => { c.Group("Header", g => g.Field(o => o.Note)); c.Repeater(); });
                }
            }
            """);
        Assert.Equal(["Repeater", "OrderLines", "Summary"], Page(model, "OrderList").Layout.Content.Select(e => e.Name));
        Assert.Equal(["Header", "Repeater"], Page(model, "OrderListTop").Layout.Content.Select(e => e.Name));
        Assert.Equal([PartArea.Content, PartArea.FactBox], Page(model, "OrderList").Layout.Parts.Select(p => p.Area));
    }

    [Fact]
    public void A_page_extension_places_elements_next_to_named_anchors_and_modifies_them()
    {
        var model = Compile("t.el3", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => { g.Field(o => o.No); g.Field(o => o.CustomerNo); });
                    card.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                    card.Group("Notes", g => g.Field(o => o.Note));
                }
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardMore : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.AddAfter("General", c => c.Group("Money", g => g.Field(o => o.Amount)));
                    page.AddBefore("OrderLines", c => c.Part<OrderTotals>());
                    page.AddAfter("No", c => c.Field(o => o.Note).Name("NoteCopy"));
                    page.AddLast(PageZones.End, c => c.Part<OrderTotals>().Name("TotalsBox"));
                    page.Modify("Notes", m => m.Visible(false));
                    page.Modify("Money", m => m.Caption("Importes").Collapsed());
                }
            }
            """);
        var layout = Page(model, "OrderCard").Layout;
        Assert.Equal(["General", "Money", "OrderTotals", "OrderLines", "Notes"], layout.Content.Select(e => e.Name));
        Assert.True(layout.Content[^1].Hidden);
        // Hidden, the group is no longer rendered nor listed among the page's groups.
        Assert.Equal(["General", "Importes"], layout.Groups.Select(g => g.Caption));
        Assert.True(layout.Groups[1].Collapsed);
        Assert.Equal(["No", "Note", "CustomerNo"], layout.Groups[0].Fields.Select(f => f.Property.Name));
        Assert.Equal(["OrderTotals", "OrderLines", "TotalsBox"], layout.Parts.Select(p => p.ElementName));
    }

    [Fact]
    public void The_old_shortcuts_add_groups_after_the_last_group_and_parts_at_the_end()
    {
        var model = Compile("t.el4", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => g.Field(o => o.No));
                    card.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                }
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardMore : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.AddGroup("Extra", g => g.Field<Order>(o => o.Note));
                    page.AddField<Order>(o => o.CustomerNo).After<Order>(o => o.No);
                    page.AddPart<OrderTotals>();
                }
            }
            """);
        var layout = Page(model, "OrderCard").Layout;
        Assert.Equal(["General", "Extra", "OrderLines", "OrderTotals"], layout.Content.Select(e => e.Name));
        Assert.Equal(["No", "CustomerNo"], layout.Groups[0].Fields.Select(f => f.Property.Name));
    }

    [Fact]
    public void An_extension_can_modify_what_another_extension_added()
    {
        _ = Expressions;
        var baseImage = DynamicAssembly.CompileBytes("t.el5", Tables + """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card) => card.Group("General", g => g.Field(o => o.No));
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardStats : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page) => page.AddLast(PageZones.End, c => c.Part<OrderTotals>());
            }
            """, assemblyName: "T.El5.Base");
        var baseAssembly = DynamicAssembly.Load(baseImage, "T.El5.Base");
        var other = new ResolvingLoadContext(baseAssembly).LoadFromStream(new MemoryStream(DynamicAssembly.CompileBytes("t.el5.hide", """
            [ExtendsPage<OrderCard>]
            public class HideStats : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page) => page.Modify("OrderTotals", m => m.Visible(false));
            }
            """, assemblyName: "T.El5.Hide", references: [baseImage])));
        var layout = Page(MetadataCompiler.Compile(baseAssembly, other), "OrderCard").Layout;
        Assert.True(Assert.Single(layout.End).Hidden);
        Assert.Empty(layout.Parts);
    }

    [Fact]
    public void Two_elements_with_the_same_name_are_DF0022()
    {
        var errors = Errors("t.el6", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => g.Field(o => o.No));
                    card.Content(c => c.Row("General", r => r.Group("Other", g => g.Field(o => o.Note)).Span(6)));
                    card.Content(c => c.Row("End", r => { }));
                }
            }
            """);
        Assert.Equal([MetadataErrorCodes.DuplicateElementName, MetadataErrorCodes.DuplicateElementName], errors.Select(e => e.Code));
        Assert.Contains(errors, e => e.Message.Contains("two elements named 'General'"));
        Assert.Contains(errors, e => e.Message.Contains("the name of a zone"));
    }

    [Fact]
    public void An_anchor_the_page_does_not_have_is_DF0023()
    {
        var errors = Errors("t.el7", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card) => card.Group("General", g => g.Field(o => o.No));
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardMore : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.AddAfter("Shipping", c => c.Group("Money", g => g.Field(o => o.Amount)));
                    page.Modify("Statistics", m => m.Visible(false));
                }
            }
            """);
        Assert.Equal([MetadataErrorCodes.UnknownElementAnchor, MetadataErrorCodes.UnknownElementAnchor], errors.Select(e => e.Code));
    }

    [Fact]
    public void An_element_where_it_does_not_fit_is_DF0024()
    {
        var errors = Errors("t.el8", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => g.Field(o => o.No));
                    card.Start(s => s.Group("Side", g => g.Field(o => o.Note)));
                    card.Content(c => c.Repeater());
                }
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardMore : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.AddLast(PageZones.Content, c => c.Field(o => o.Amount));
                    page.AddFirst("General", c => c.Part<OrderTotals>());
                }
            }
            """);
        Assert.All(errors, e => Assert.Equal(MetadataErrorCodes.ElementNotAllowed, e.Code));
        Assert.Contains(errors, e => e.Message.Contains("the side panels only hold parts"));
        Assert.Contains(errors, e => e.Message.Contains("it only goes in the content of a list"));
        Assert.Contains(errors, e => e.Message.Contains("a field goes inside a group"));
        Assert.Contains(errors, e => e.Message.Contains("only fields go there"));
    }

    [Fact]
    public void A_span_outside_a_row_or_out_of_range_is_DF0025()
    {
        var errors = Errors("t.el9", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Content(c => c.Group("General", g => g.Field(o => o.No)).Span(6));
                    card.Content(c => c.Row("Below", r => r.Part<OrderTotals>().Span(13)));
                }
            }
            """);
        Assert.Equal([MetadataErrorCodes.InvalidElementSpan, MetadataErrorCodes.InvalidElementSpan], errors.Select(e => e.Code));
    }

    [Fact]
    public void FromPart_towards_something_that_is_not_another_ListPart_is_DF0026()
    {
        var errors = Errors("t.el10", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => g.Field(o => o.No));
                    card.Part<OrderTotals>();
                    card.FactBox<ItemDetails>().FromPart("OrderTotals").Link<Item, OrderLine>(i => i.No, l => l.ItemNo);
                    card.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                    card.FactBox<ItemDetails>().Name("ItemBox").FromPart<OrderLines>().Link<Item, Order>(i => i.No, o => o.CustomerNo);
                }
            }
            """);
        Assert.Equal([MetadataErrorCodes.InvalidFromPart, MetadataErrorCodes.InvalidFromPart], errors.Select(e => e.Code));
        Assert.Contains(errors, e => e.Message.Contains("which is not another ListPart"));
        Assert.Contains(errors, e => e.Message.Contains("which is not a field of OrderLine"));
    }

    [Fact]
    public void A_page_extension_moves_elements_and_fields()
    {
        var model = Compile("t.el11", """
            public class OrderCard : CardPage<Order>
            {
                protected override void Build(CardBuilder<Order> card)
                {
                    card.Group("General", g => { g.Field(o => o.No); g.Field(o => o.CustomerNo); });
                    card.Part<OrderLines>().Link<OrderLine>(l => l.OrderNo, o => o.No);
                    card.Group("Notes", g => g.Field(o => o.Note));
                    card.Content(c => c.Tabs("More", t => { t.Tab("Amounts", a => a.Group("Money", g => g.Field(o => o.Amount))); t.Tab("Other", _ => { }); }));
                    card.FactBox<OrderTotals>();
                }
            }
            [ExtendsPage<OrderCard>]
            public class OrderCardMoves : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.Move("Notes").Before("General");
                    page.MoveFirst("More", "Other");
                    page.Move<Order>(o => o.CustomerNo).After<Order>(o => o.Note);
                    page.MoveLast("Notes", "No");
                    page.Move("OrderTotals").First(PageZones.Start);
                }
            }
            """);
        var layout = Page(model, "OrderCard").Layout;
        Assert.Equal(["Notes", "General", "OrderLines", "More"], layout.Content.Select(e => e.Name));
        Assert.Equal(["Other", "Amounts"], Assert.IsType<TabsElement>(layout.Content[3]).Tabs.Select(t => t.Name));
        Assert.Equal(["Note", "CustomerNo", "No"], layout.Groups[0].Fields.Select(f => f.Property.Name));
        Assert.Empty(layout.Groups[1].Fields);
        Assert.Equal(("OrderTotals", PartArea.Start), (layout.Start.Single().Name, layout.Parts.Single(p => p.ElementName == "OrderTotals").Area));
    }

    [Fact]
    public void A_page_extension_places_moves_and_modifies_list_columns()
    {
        var model = Compile("t.el12", """
            public class OrderList : ListPage<Order>
            {
                protected override void Build(ListBuilder<Order> list)
                {
                    list.Column(o => o.No);
                    list.Column(o => o.CustomerNo);
                    list.Column(o => o.Amount);
                }
            }
            [ExtendsPage<OrderList>]
            public class OrderListMore : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.AddColumn<Order>(o => o.Note).First();
                    page.MoveFirst(PageZones.Repeater, "Amount");
                    page.Move<Order>(o => o.No).After<Order>(o => o.CustomerNo);
                    page.Modify<Order>(o => o.Amount, m => m.ReadOnly().Width(140).Importance(Importance.Promoted).Help("Total"));
                    page.Modify("Note", m => m.Caption("Remark"));
                }
            }
            """);
        var columns = Page(model, "OrderList").Layout.Columns;
        Assert.Equal(["Amount", "Note", "CustomerNo", "No"], columns.Select(c => c.Property.Name));
        Assert.Equal((true, 140, Importance.Promoted, "Total"), (columns[0].ReadOnly, columns[0].Width, columns[0].Importance, columns[0].Help));
        Assert.Equal("Remark", columns[1].Caption);
    }

    [Fact]
    public void A_column_hidden_by_an_extension_leaves_the_page_but_is_still_an_anchor_for_the_next_one()
    {
        _ = Expressions;
        var baseImage = DynamicAssembly.CompileBytes("t.el13", Tables + """
            public class OrderList : ListPage<Order>
            {
                protected override void Build(ListBuilder<Order> list) { list.Column(o => o.No); list.Column(o => o.CustomerNo); }
            }
            [ExtendsPage<OrderList>]
            public class HideCustomer : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page) => page.Modify("CustomerNo", m => m.Visible(false));
            }
            """, assemblyName: "T.El13.Base");
        var baseAssembly = DynamicAssembly.Load(baseImage, "T.El13.Base");
        var other = new ResolvingLoadContext(baseAssembly).LoadFromStream(new MemoryStream(DynamicAssembly.CompileBytes("t.el13.add", """
            [ExtendsPage<OrderList>]
            public class AddAfterCustomer : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page) => page.AddAfter("CustomerNo", c => c.Field(o => o.Amount));
            }
            """, assemblyName: "T.El13.Add", references: [baseImage])));
        var columns = Page(MetadataCompiler.Compile(baseAssembly, other), "OrderList").Layout.Columns;
        Assert.Equal(["No", "Amount"], columns.Select(c => c.Property.Name));
    }

    [Fact]
    public void An_invalid_move_is_DF0027_and_a_field_option_on_another_element_is_DF0028()
    {
        var errors = Errors("t.el14", """
            public class OrderList : ListPage<Order>
            {
                protected override void Build(ListBuilder<Order> list)
                {
                    list.Column(o => o.No);
                    list.Content(c => c.Row("Below", r => r.Group("Summary", g => g.Field(o => o.Note))));
                }
            }
            [ExtendsPage<OrderList>]
            public class OrderListMoves : PageExtension<Order>
            {
                protected override void Build(PageExtensionBuilder<Order> page)
                {
                    page.Move("Summary");
                    page.Move("Below").First("Below");
                    page.Move("Summary").Last("Below");
                    page.Move("Summary").First("Below");
                    page.Move<Order>(o => o.No).After<Order>(o => o.Note);
                    page.Modify("Summary", m => m.ReadOnly());
                }
            }
            """);
        Assert.Equal([MetadataErrorCodes.InvalidElementMove, MetadataErrorCodes.InvalidElementMove, MetadataErrorCodes.InvalidElementMove,
            MetadataErrorCodes.InvalidElementMove, MetadataErrorCodes.InvalidElementModification], errors.Select(e => e.Code));
        Assert.Contains(errors, e => e.Message.Contains("without saying where"));
        Assert.Contains(errors, e => e.Message.Contains("which is itself"));
        Assert.Contains(errors, e => e.Message.Contains("twice"));
        Assert.Contains(errors, e => e.Message.Contains("a column only moves among the list's columns"));
    }

    private sealed class ResolvingLoadContext(Assembly dependency) : System.Runtime.Loader.AssemblyLoadContext("elements", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == dependency.GetName().Name ? dependency : null;
    }
}
