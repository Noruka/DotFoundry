using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Diagrams;

/// <summary>
/// Where the user left each diagram node. One row per diagram (page name) and node (<c>SystemId</c> of the row it shows),
/// per company: the layout belongs to the company, like the data it shows, and all users share it. Without a row, the node
/// is placed by the page's algorithm (<see cref="DiagramArranger"/>).
/// </summary>
[Table("diagram_layout"), Caption("Diagram Layout"), NoChangeLog]
public class DiagramNodePosition : TableEntity
{
    /// <summary>Full type name of the diagram page.</summary>
    [Key, MaxLength(300)]
    [Field("diagram"), Caption("Diagram")]
    public string Diagram { get; set; } = string.Empty;

    /// <summary><c>SystemId</c> of the row the node represents.</summary>
    [Key]
    [Field("node"), Caption("Node")]
    public Guid Node { get; set; }

    [Field("x"), Caption("X")]
    public double X { get; set; }

    [Field("y"), Caption("Y")]
    public double Y { get; set; }
}
