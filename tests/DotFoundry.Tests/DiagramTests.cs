using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Diagrams;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Security;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Diagram pages: compilation, validation, node placement and the service for nodes, links and positions.
/// </summary>
public class DiagramTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly MetadataModel Model = MetadataCompiler.Compile(typeof(ExtensionCatalog).Assembly, typeof(Customer).Assembly);
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 10, 8, 0, 0, TimeSpan.Zero));
    private static PageMetadata Network => Model.FindPage(typeof(CustomerNetworkDiagram).FullName!)!;
    private TableMetadata Customers => Model.Table(typeof(Customer));
    private TableMetadata Links => Model.Table(typeof(CustomerLink));
    private Factory Db => new(pg, Model, Clock);

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model, time: Clock);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void Sample_diagram_compiles_with_its_nodes_links_and_options()
    {
        var page = Network;
        Assert.Equal(PageKind.Diagram, page.Kind);
        Assert.True(page.Searchable);
        Assert.Same(Customers, page.Table);
        var diagram = page.Layout.Diagram!;
        Assert.Equal(nameof(Customer.Name), diagram.Title.Name);
        Assert.Equal("building-2", diagram.Icon);
        Assert.Equal([nameof(Customer.Kind), nameof(Customer.Balance)], diagram.Fields.Select(f => f.Property.Name));
        Assert.All(diagram.Fields, f => Assert.True(f.ReadOnly));
        Assert.Equal(nameof(Customer.No), diagram.Node.Subtitle!.Name);
        Assert.Equal(nameof(Customer.Status), diagram.Node.Accent!.Name);
        Assert.Equal([nameof(Customer.Status)], diagram.Node.Badges.Select(b => b.Property.Name));
        Assert.Equal(FieldControl.Badge, diagram.Node.Badges[0].Control);
        Assert.Equal((DiagramNodeSize.Medium, DiagramNodeShape.Card), (diagram.Node.Size, diagram.Node.Shape));
        Assert.Equal((DiagramDirection.LeftToRight, 56d, 160d, 64d), (diagram.Canvas.Direction, diagram.Canvas.NodeGap, diagram.Canvas.LayerGap, diagram.Canvas.Margin));
        Assert.Equal((DiagramZoom.Fit, 0.2, 2d, true, true, true), (diagram.Canvas.Zoom, diagram.Canvas.MinZoom, diagram.Canvas.MaxZoom, diagram.Canvas.Zoomable, diagram.Canvas.Movable, diagram.Canvas.MultiSelect));
        Assert.Equal((DiagramLine.Orthogonal, DiagramArrows.Forward, 2, true, nameof(CustomerLink.Kind)), (diagram.Links!.Line, diagram.Links.Arrows, diagram.Links.Width, diagram.Links.ShowLabels, diagram.Links.Style?.Name));
        Assert.Equal(typeof(CustomerCard), page.Layout.CardPageType);
        Assert.Equal(typeof(CustomerLink), diagram.Links!.LinkTable);
        Assert.Equal((nameof(CustomerLink.FromNo), nameof(CustomerLink.ToNo), nameof(CustomerLink.Kind)), (diagram.Links.From.Name, diagram.Links.To.Name, diagram.Links.Label?.Name));
        Assert.Equal(typeof(CustomerLinkCard), diagram.Links.CardPageType);
        Assert.True(diagram.Links.Directed);
        Assert.True(diagram.Editable);
        Assert.True(diagram.DeletableLinks);
        Assert.Equal(100, diagram.MaxNodes);
        Assert.Equal(DiagramArrangement.Layered, diagram.Arrangement);
        Assert.Equal(nameof(Customer.No), MetadataCompiler.DiagramKey(page.Table, diagram)!.Property.Name);
        Assert.Equal([typeof(CustomerDetailsFactBox)], page.Layout.Parts.Select(p => p.PartPageType));
        Assert.Equal(["ContactedToday", "OpenLinks"], page.Actions.Select(a => a.Name));
        // The sample tables still compile with the new links table and its foreign keys.
        Assert.Equal(2, Links.Relations.Count());
        // The positions system table is per company, keyed by (diagram, node).
        var positions = Model.Table(typeof(DiagramNodePosition));
        Assert.Equal(["company_name", "diagram", "node"], positions.PrimaryKey.Select(f => f.Name));
    }

    [Fact]
    public void A_diagram_without_title_single_key_or_matching_link_fields_is_rejected()
    {
        var noTitle = DynamicAssembly.Compile("d.one", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; }
            public class ItemDiagram : DiagramPage<Item> { protected override void Build(DiagramBuilder<Item> d) { d.Field(i => i.Name); } }
            """);
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(noTitle)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.PageWithoutTable, error.Code);
        Assert.Contains("Title", error.Message);

        var compositeKey = DynamicAssembly.Compile("d.two", """
            [Table("line")] public class Line : TableEntity { [Key, Field("doc")] public string Doc { get; set; } = ""; [Key, Field("line_no")] public int LineNo { get; set; } [Field("name")] public string Name { get; set; } = ""; }
            public class LineDiagram : DiagramPage<Line> { protected override void Build(DiagramBuilder<Line> d) { d.Title(l => l.Name); } }
            """);
        error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(compositeKey)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidDiagram, error.Code);
        Assert.Contains("Key(...)", error.Message);

        var wrongLinkType = DynamicAssembly.Compile("d.three", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; }
            [Table("edge")] public class Edge : TableEntity { [Field("source")] public int Source { get; set; } [Field("target")] public string Target { get; set; } = ""; }
            public class ItemDiagram : DiagramPage<Item> { protected override void Build(DiagramBuilder<Item> d) { d.Title(i => i.Name); d.Links<Edge>(e => e.Source, e => e.Target); } }
            """);
        error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(wrongLinkType)).Errors.Single();
        Assert.Equal(MetadataErrorCodes.InvalidDiagramLink, error.Code);
        Assert.Contains("'Source' (Int32)", error.Message);

        var missingLinkTable = DynamicAssembly.Compile("d.four", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; }
            public abstract class Edge : TableEntity { public string Source { get; set; } = ""; public string Target { get; set; } = ""; }
            public class ItemDiagram : DiagramPage<Item> { protected override void Build(DiagramBuilder<Item> d) { d.Title(i => i.Name); d.Links<Edge>(e => e.Source, e => e.Target); } }
            """);
        // Edge is abstract, so it is not a table.
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(missingLinkTable)).Errors;
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidDiagramLink && e.Message.Contains("not an installed table"));

        // A parent field of the key's type compiles; so does a diagram with explicit Key(...) on a composite key.
        var parent = DynamicAssembly.Compile("d.five", """
            [Table("unit")] public class Unit : TableEntity { [Key, Field("code")] public string Code { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; [Field("parent")] public string? Parent { get; set; } }
            public class OrgChart : DiagramPage<Unit> { protected override void Build(DiagramBuilder<Unit> d) { d.Title(u => u.Name); d.Parent(u => u.Parent); d.Arrangement(DiagramArrangement.Grid); } }
            """);
        var model = MetadataCompiler.Compile(parent);
        var chart = model.Pages.Single();
        Assert.Equal("Parent", chart.Layout.Diagram!.Parent!.Name);
        Assert.Null(chart.Layout.Diagram.Links);
        Assert.False(chart.Layout.Diagram.Editable, "without a links table there is no editing");
    }

    [Fact]
    public void Node_and_link_appearance_options_are_validated_and_kept()
    {
        var badBadge = DynamicAssembly.Compile("Acme.BadBadge", """
            [Table("item")] public class Item : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; [System.ComponentModel.DataAnnotations.Schema.NotMapped] public string Loose { get; set; } = ""; }
            [Table("edge")] public class Edge : TableEntity { [Field("source")] public string Source { get; set; } = ""; [Field("target")] public string Target { get; set; } = ""; [System.ComponentModel.DataAnnotations.Schema.NotMapped] public int Loose { get; set; } }
            public class ItemDiagram : DiagramPage<Item> { protected override void Build(DiagramBuilder<Item> d) { d.Title(i => i.Name); d.Badge(i => i.Loose); d.Subtitle(i => i.Loose); d.Accent(i => i.Loose); d.Links<Edge>(e => e.Source, e => e.Target).Style<Edge, int>(e => e.Loose); } }
            """);
        var errors = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(badBadge)).Errors;
        Assert.Equal(3, errors.Count(e => e.Code == MetadataErrorCodes.InvalidDiagram));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidDiagram && e.Message.Contains("badge 'Loose'"));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidDiagram && e.Message.Contains("subtitles"));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidDiagram && e.Message.Contains("colours its nodes"));
        Assert.Contains(errors, e => e.Code == MetadataErrorCodes.InvalidDiagramLink && e.Message.Contains("colours each link"));

        var options = DynamicAssembly.Compile("Acme.DiagramOptions", """
            [Table("unit")] public class Unit : TableEntity { [Key, Field("code")] public string Code { get; set; } = ""; [Field("name")] public string Name { get; set; } = ""; [Field("parent")] public string? Parent { get; set; } [Field("active")] public bool Active { get; set; } }
            [Table("edge")] public class Edge : TableEntity { [Field("source")] public string Source { get; set; } = ""; [Field("target")] public string Target { get; set; } = ""; [Field("note")] public string Note { get; set; } = ""; }
            public class OrgChart : DiagramPage<Unit> { protected override void Build(DiagramBuilder<Unit> d) {
                d.Title(u => u.Name); d.Subtitle(u => u.Code); d.Accent(u => u.Active); d.NodeSize(DiagramNodeSize.Compact); d.NodeShape(DiagramNodeShape.Rounded);
                d.Links<Edge>(e => e.Source, e => e.Target).Label<Edge, string>(e => e.Note).Labels(false).Line(DiagramLine.Curved).Directed(false).Width(9);
                d.Direction(DiagramDirection.TopToBottom); d.Spacing(10, 5000); d.Margin(-5); d.Zoom(DiagramZoom.Natural, min: 0.5, max: 3); d.Zoomable(false); d.Movable(false); d.MultiSelect(false);
                d.Editable(create: false, delete: true); } }
            """);
        var chart = MetadataCompiler.Compile(options).FindPage("OrgChart")!.Layout.Diagram!;
        Assert.Equal((DiagramNodeSize.Compact, DiagramNodeShape.Rounded, "Code", "Active"), (chart.Node.Size, chart.Node.Shape, chart.Node.Subtitle!.Name, chart.Node.Accent!.Name));
        Assert.Equal((DiagramLine.Curved, DiagramArrows.None, 6, false, "Note"), (chart.Links!.Line, chart.Links.Arrows, chart.Links.Width, chart.Links.ShowLabels, chart.Links.Label!.Name));
        Assert.False(chart.Links.Directed);
        Assert.Equal((DiagramDirection.TopToBottom, 10d, 1000d, 0d), (chart.Canvas.Direction, chart.Canvas.NodeGap, chart.Canvas.LayerGap, chart.Canvas.Margin));
        Assert.Equal((DiagramZoom.Natural, 0.5, 3d, false, false, false), (chart.Canvas.Zoom, chart.Canvas.MinZoom, chart.Canvas.MaxZoom, chart.Canvas.Zoomable, chart.Canvas.Movable, chart.Canvas.MultiSelect));
        Assert.False(chart.Editable);
        Assert.True(chart.DeletableLinks);
        Assert.True(chart.EditableLinks);
        // Node spacing follows the declaration: a narrow node with two lines, layers from top to bottom.
        var spacing = DiagramSpacing.For(chart);
        Assert.Equal((192d, 78d, 10d, 1000d, DiagramDirection.TopToBottom), (spacing.NodeWidth, spacing.NodeHeight, spacing.NodeGap, spacing.LayerGap, spacing.Direction));
    }

    [Fact]
    public void Arranger_layers_nodes_along_the_links_and_falls_back_to_a_grid()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid(); var d = Guid.NewGuid(); var e = Guid.NewGuid();
        // a → b → d, a → c → d, e on its own; b and c in the same layer, d in the third.
        var layered = DiagramArranger.Arrange([a, b, c, d, e], [(a, b), (a, c), (b, d), (c, d)], DiagramArrangement.Layered);
        Assert.Equal(5, layered.Count);
        Assert.Equal(0, layered[a].X);
        Assert.Equal(layered[b].X, layered[c].X);
        Assert.True(layered[b].X > layered[a].X && layered[d].X > layered[b].X);
        Assert.NotEqual(layered[b].Y, layered[c].Y);
        Assert.Equal(0, layered[e].X);

        // A cycle does not hang and every node gets a position.
        var cycle = DiagramArranger.Arrange([a, b, c], [(a, b), (b, c), (c, a)], DiagramArrangement.Layered);
        Assert.Equal(3, cycle.Count);
        Assert.Equal(3, cycle.Values.Select(p => p.X).Distinct().Count());

        // Without links, or when a grid is requested, nodes go in rows and columns by their order.
        var grid = DiagramArranger.Arrange([a, b, c, d, e], [], DiagramArrangement.Layered);
        Assert.Equal(new DiagramPoint(0, 0), grid[a]);
        var spacing = DiagramSpacing.Default;
        Assert.Equal(new DiagramPoint(spacing.NodeWidth + spacing.NodeGap, 0), grid[b]);
        Assert.Equal(new DiagramPoint(0, spacing.NodeHeight + spacing.NodeGap), grid[d]);
        Assert.Empty(DiagramArranger.Arrange([], [], DiagramArrangement.Grid));

        // Top to bottom, with the page's spacing: layers are rows and the shortest layer is centered under the longest.
        var custom = new DiagramSpacing(200, 100, 20, 80, DiagramDirection.TopToBottom);
        var down = DiagramArranger.Arrange([a, b, c, d], [(a, b), (a, c), (b, d), (c, d)], DiagramArrangement.Layered, custom);
        Assert.Equal(0, down[a].Y);
        Assert.Equal(180, down[b].Y);
        Assert.Equal(360, down[d].Y);
        Assert.Equal(down[b].Y, down[c].Y);
        Assert.Equal(220, down[c].X - down[b].X);
        Assert.Equal(110, down[a].X);
        Assert.Equal(down[a].X, down[d].X);
    }

    [Fact]
    public async Task Service_loads_nodes_and_links_saves_positions_and_edits_links_with_permissions()
    {
        pg.SkipIfUnavailable();
        var tables = new TableService(Db, Clock);
        foreach (var no in new[] { "D001", "D002", "D003" })
            await tables.SaveAsync(Customers, new Customer { No = no, Name = $"Diagram {no}" }, null);
        await tables.SaveAsync(Links, new CustomerLink { FromNo = "D001", ToNo = "D002", Kind = CustomerLinkKind.Supplier }, null);
        var service = new DiagramService(Db, tables, new MetadataModelProvider(Model));

        var data = await service.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Equal(["D001", "D002", "D003"], data.Nodes.Select(n => n.Key));
        Assert.All(data.Nodes, n => Assert.Null(n.Saved));
        Assert.False(data.Truncated);
        Assert.True(data.CanEditLinks);
        var link = Assert.Single(data.Links);
        Assert.Equal((data.Nodes[0].Entity.SystemId, data.Nodes[1].Entity.SystemId, "Supplier"), (link.From, link.To, link.Label));
        // D001 → D002 in layers; D003 on its own in the first layer.
        Assert.True(data.Positions[link.To].X > data.Positions[link.From].X);
        Assert.Equal(0, data.Positions[data.Nodes[2].Entity.SystemId].X);

        // Positions are stored per node and come back on load; deleting them restores automatic placement.
        var first = data.Nodes[0].Entity.SystemId;
        await service.SavePositionsAsync(Network, new Dictionary<Guid, DiagramPoint> { [first] = new(120, 40) });
        await service.SavePositionsAsync(Network, new Dictionary<Guid, DiagramPoint> { [first] = new(130, 45) });
        data = await service.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Equal(new DiagramPoint(130, 45), data.Nodes[0].Saved);
        Assert.Null(data.Nodes[1].Saved);
        await service.ResetPositionsAsync(Network);
        data = await service.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Null(data.Nodes[0].Saved);

        // Creating a link writes the row with the key fields; deleting it removes it; OnInsert rejects a self-link.
        var created = await service.AddLinkAsync(Network, data.Nodes[1].Entity, data.Nodes[2].Entity);
        var row = Assert.IsType<CustomerLink>(created);
        Assert.Equal(("D002", "D003"), (row.FromNo, row.ToNo));
        data = await service.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Equal(2, data.Links.Count);
        await Assert.ThrowsAsync<PlatformException>(() => service.AddLinkAsync(Network, data.Nodes[1].Entity, data.Nodes[1].Entity));
        await service.RemoveLinkAsync(Network, created.SystemId);
        data = await service.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Single(data.Links);

        // Without read access to the links table there are no links or editing; without the nodes table, nothing.
        var noLinks = new DenyTables(typeof(CustomerLink));
        var restricted = new DiagramService(Db, new TableService(Db, Clock, noLinks), new MetadataModelProvider(Model), noLinks);
        data = await restricted.LoadAsync(Network, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Equal(3, data.Nodes.Count);
        Assert.Empty(data.Links);
        Assert.False(data.CanEditLinks);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => restricted.AddLinkAsync(Network, data.Nodes[0].Entity, data.Nodes[1].Entity));
        var noCustomers = new DenyTables(typeof(Customer));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => new DiagramService(Db, new TableService(Db, Clock, noCustomers), new MetadataModelProvider(Model), noCustomers).LoadAsync(Network));

        // MaxNodes truncates and says so.
        await tables.SaveAsync(Links, new CustomerLink { FromNo = "D003", ToNo = "D001" }, null);
        var small = Network with { Layout = Network.Layout with { Diagram = Network.Layout.Diagram! with { MaxNodes = 2 } } };
        data = await service.LoadAsync(small, [new ListFilter(nameof(Customer.No), ListOperator.StartsWith, "D00")]);
        Assert.Equal(2, data.Nodes.Count);
        Assert.True(data.Truncated);
        Assert.Equal(3, data.Total);
        Assert.Single(data.Links); // the link to D003, outside the diagram, is not drawn
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model, TimeProvider time) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model, time: time);
    }
}
