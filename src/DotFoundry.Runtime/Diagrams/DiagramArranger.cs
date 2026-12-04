using DotFoundry.Pages;

namespace DotFoundry.Runtime.Diagrams;

/// <summary>A point on the diagram canvas, in unzoomed pixels.</summary>
public readonly record struct DiagramPoint(double X, double Y);

/// <summary>
/// How large each node is assumed to be, how far apart nodes are, and which way layers advance. Derived from the page
/// declaration (<see cref="DiagramCanvasLayout"/>, <see cref="DiagramNodeLayout"/>); the actual node may be slightly larger
/// or smaller.
/// </summary>
public sealed record DiagramSpacing(double NodeWidth, double NodeHeight, double NodeGap, double LayerGap, DiagramDirection Direction)
{
    /// <summary>The default spacing for a page that declares nothing: a normal node with three lines, left to right.</summary>
    public static DiagramSpacing Default { get; } = new(256, 112, DiagramDefaults.NodeGap, DiagramDefaults.LayerGap, DiagramDirection.LeftToRight);

    /// <summary>The spacing a page asks for: width from the node size and height from the lines it shows.</summary>
    public static DiagramSpacing For(DiagramLayout diagram)
    {
        var width = diagram.Node.Size switch { DiagramNodeSize.Compact => 192, DiagramNodeSize.Wide => 320, _ => 256 };
        var lines = diagram.Fields.Count + (diagram.Node.Subtitle is null ? 0 : 1);
        var height = 56 + 22 * lines;
        return new DiagramSpacing(width, height, diagram.Canvas.NodeGap, diagram.Canvas.LayerGap, diagram.Canvas.Direction);
    }
}

/// <summary>
/// Places diagram nodes that have no saved position: in layers left to right following the links
/// (<see cref="DiagramArrangement.Layered"/>) or in a grid in reading order (<see cref="DiagramArrangement.Grid"/>).
/// Pure C#, without UI, so it can be tested.
/// </summary>
public static class DiagramArranger
{
    /// <summary>
    /// One position per node, in the given order. With <see cref="DiagramArrangement.Layered"/>, a node's layer is the length
    /// of the longest path reaching it from a node without incoming links; cycles are broken in reading order, and without
    /// links it falls back to the grid.
    /// </summary>
    public static IReadOnlyDictionary<Guid, DiagramPoint> Arrange(IReadOnlyList<Guid> nodes, IReadOnlyList<(Guid From, Guid To)> links, DiagramArrangement arrangement, DiagramSpacing? spacing = null)
    {
        spacing ??= DiagramSpacing.Default;
        if (nodes.Count == 0) return new Dictionary<Guid, DiagramPoint>();
        if (arrangement == DiagramArrangement.Grid || links.Count == 0)
            return Grid(nodes, spacing);

        var index = nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
        var outgoing = nodes.ToDictionary(n => n, _ => new List<Guid>());
        var incoming = nodes.ToDictionary(n => n, _ => 0);
        foreach (var (from, to) in links)
        {
            if (from == to || !index.ContainsKey(from) || !index.ContainsKey(to)) continue;
            if (outgoing[from].Contains(to)) continue;
            outgoing[from].Add(to);
            incoming[to]++;
        }

        // Topological order (Kahn) in reading order; whatever remains in a cycle goes after, also in that order.
        var layer = nodes.ToDictionary(n => n, _ => 0);
        var remaining = new Dictionary<Guid, int>(incoming);
        var ready = new SortedSet<int>(nodes.Where(n => remaining[n] == 0).Select(n => index[n]));
        var visited = new HashSet<Guid>();
        while (visited.Count < nodes.Count)
        {
            if (ready.Count == 0)
            {
                // Cycle: break it at the first pending node in reading order.
                var next = nodes.First(n => !visited.Contains(n));
                ready.Add(index[next]);
            }
            var current = nodes[ready.Min];
            ready.Remove(ready.Min);
            if (!visited.Add(current)) continue;
            foreach (var target in outgoing[current])
            {
                if (visited.Contains(target)) continue;
                layer[target] = Math.Max(layer[target], layer[current] + 1);
                if (--remaining[target] <= 0) ready.Add(index[target]);
            }
        }

        // Each layer is a column (left to right) or a row (top to bottom); layers are centered relative to each other.
        var result = new Dictionary<Guid, DiagramPoint>();
        var groups = nodes.GroupBy(n => layer[n]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var largest = groups.Max(g => g.Count);
        foreach (var (group, depth) in groups.Select((g, i) => (g, i)))
        {
            var offset = (largest - group.Count) / 2.0;
            foreach (var (node, position) in group.Select((n, i) => (n, i)))
                result[node] = Place(spacing, depth, offset + position);
        }
        return result;
    }

    /// <summary>The position of a node in layer <paramref name="depth"/> at slot <paramref name="slot"/> within it.</summary>
    private static DiagramPoint Place(DiagramSpacing spacing, double depth, double slot) => spacing.Direction == DiagramDirection.TopToBottom
        ? new DiagramPoint(slot * (spacing.NodeWidth + spacing.NodeGap), depth * (spacing.NodeHeight + spacing.LayerGap))
        : new DiagramPoint(depth * (spacing.NodeWidth + spacing.LayerGap), slot * (spacing.NodeHeight + spacing.NodeGap));

    private static Dictionary<Guid, DiagramPoint> Grid(IReadOnlyList<Guid> nodes, DiagramSpacing spacing)
    {
        // In a grid both gaps are the node gaps; it fills by rows in reading direction.
        var columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(nodes.Count)));
        var result = new Dictionary<Guid, DiagramPoint>();
        for (var i = 0; i < nodes.Count; i++)
            result[nodes[i]] = new DiagramPoint(i % columns * (spacing.NodeWidth + spacing.NodeGap), i / columns * (spacing.NodeHeight + spacing.NodeGap));
        return result;
    }
}
