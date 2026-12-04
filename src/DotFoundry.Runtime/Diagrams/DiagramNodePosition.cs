using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Diagrams;

/// <summary>
/// Dónde dejó el usuario cada nodo de un diagrama (Shiruka, 10/10/2026). Una fila por diagrama (nombre de la página) y nodo
/// (<c>SystemId</c> de la fila que pinta), por empresa: la disposición es de la empresa, como los datos que muestra, y la
/// comparten todos los usuarios. Sin fila, el nodo se coloca con el algoritmo de la página (<see cref="DiagramArranger"/>).
/// </summary>
[Table("diagram_layout"), Caption("Diagram Layout"), NoChangeLog]
public class DiagramNodePosition : TableEntity
{
    /// <summary>Nombre completo del tipo de la página de diagrama.</summary>
    [Key, MaxLength(300)]
    [Field("diagram"), Caption("Diagram")]
    public string Diagram { get; set; } = string.Empty;

    /// <summary><c>SystemId</c> de la fila que el nodo representa.</summary>
    [Key]
    [Field("node"), Caption("Node")]
    public Guid Node { get; set; }

    [Field("x"), Caption("X")]
    public double X { get; set; }

    [Field("y"), Caption("Y")]
    public double Y { get; set; }
}
