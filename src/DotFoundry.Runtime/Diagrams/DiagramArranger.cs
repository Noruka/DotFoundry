using DotFoundry.Pages;

namespace DotFoundry.Runtime.Diagrams;

/// <summary>Un punto del lienzo del diagrama, en píxeles sin zoom.</summary>
public readonly record struct DiagramPoint(double X, double Y);

/// <summary>
/// Coloca los nodos de un diagrama que no tienen posición guardada: en capas de izquierda a derecha siguiendo los enlaces
/// (<see cref="DiagramArrangement.Layered"/>) o en una rejilla por el orden de lectura (<see cref="DiagramArrangement.Grid"/>).
/// Es C# puro, sin UI, para poder probarlo.
/// </summary>
/// <summary>
/// Con qué tamaño se cuenta cada nodo y cuánto se separan, y en qué sentido avanzan las capas. Sale de la declaración de la
/// página (<see cref="DiagramCanvasLayout"/>, <see cref="DiagramNodeLayout"/>); el nodo real puede ser algo mayor o menor.
/// </summary>
public sealed record DiagramSpacing(double NodeWidth, double NodeHeight, double NodeGap, double LayerGap, DiagramDirection Direction)
{
    /// <summary>La separación por defecto de una página que no dice nada: nodo normal con tres líneas, de izquierda a derecha.</summary>
    public static DiagramSpacing Default { get; } = new(256, 112, DiagramDefaults.NodeGap, DiagramDefaults.LayerGap, DiagramDirection.LeftToRight);

    /// <summary>La separación que pide una página: anchura por el tamaño del nodo y altura por las líneas que muestra.</summary>
    public static DiagramSpacing For(DiagramLayout diagram)
    {
        var width = diagram.Node.Size switch { DiagramNodeSize.Compact => 192, DiagramNodeSize.Wide => 320, _ => 256 };
        var lines = diagram.Fields.Count + (diagram.Node.Subtitle is null ? 0 : 1);
        var height = 56 + 22 * lines;
        return new DiagramSpacing(width, height, diagram.Canvas.NodeGap, diagram.Canvas.LayerGap, diagram.Canvas.Direction);
    }
}

public static class DiagramArranger
{
    /// <summary>
    /// Una posición para cada nodo, en el orden dado. Con <see cref="DiagramArrangement.Layered"/>, la capa de un nodo es la
    /// longitud del camino más largo que llega a él desde un nodo sin enlaces de entrada; los ciclos se cortan por el orden de
    /// lectura, y sin enlaces se cae en la rejilla.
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

        // Orden topológico (Kahn) por el orden de lectura; lo que queda en un ciclo entra después, también por ese orden.
        var layer = nodes.ToDictionary(n => n, _ => 0);
        var remaining = new Dictionary<Guid, int>(incoming);
        var ready = new SortedSet<int>(nodes.Where(n => remaining[n] == 0).Select(n => index[n]));
        var visited = new HashSet<Guid>();
        while (visited.Count < nodes.Count)
        {
            if (ready.Count == 0)
            {
                // Ciclo: se corta por el primer nodo pendiente en orden de lectura.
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

        // Cada capa es una columna (de izquierda a derecha) o una fila (de arriba abajo); las capas se centran entre sí.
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

    /// <summary>La posición de un nodo en la capa <paramref name="depth"/> y el puesto <paramref name="slot"/> dentro de ella.</summary>
    private static DiagramPoint Place(DiagramSpacing spacing, double depth, double slot) => spacing.Direction == DiagramDirection.TopToBottom
        ? new DiagramPoint(slot * (spacing.NodeWidth + spacing.NodeGap), depth * (spacing.NodeHeight + spacing.LayerGap))
        : new DiagramPoint(depth * (spacing.NodeWidth + spacing.LayerGap), slot * (spacing.NodeHeight + spacing.NodeGap));

    private static Dictionary<Guid, DiagramPoint> Grid(IReadOnlyList<Guid> nodes, DiagramSpacing spacing)
    {
        // En rejilla las dos separaciones son las de los nodos; se llena por filas en el sentido de lectura.
        var columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(nodes.Count)));
        var result = new Dictionary<Guid, DiagramPoint>();
        for (var i = 0; i < nodes.Count; i++)
            result[nodes[i]] = new DiagramPoint(i % columns * (spacing.NodeWidth + spacing.NodeGap), i / columns * (spacing.NodeHeight + spacing.NodeGap));
        return result;
    }
}
