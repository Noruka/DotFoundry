using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Excel;

/// <summary>Una columna de una exportación: el campo y su cabecera (el caption de la página en el idioma de quien exporta).</summary>
public sealed record ExcelColumn(FieldMetadata Field, string Caption);

/// <summary>Lo que se escribe en un libro: una hoja con la cabecera y las filas, y de qué tabla y página salen.</summary>
public sealed record ExcelSheet(string Title, TableMetadata Table, string? Page, IReadOnlyList<ExcelColumn> Columns, IReadOnlyList<TableEntity> Rows);

/// <summary>
/// Lo leído de un libro: la primera hoja visible (la de los datos), su cabecera y sus filas con el valor de cada celda
/// (<c>double</c>, <c>bool</c>, <c>DateTime</c>, <c>TimeSpan</c>, texto o null). Si el libro viene de una exportación, la hoja
/// oculta <c>_dotfoundry</c> da la tabla, la página y el campo de cada columna (<see cref="Keys"/>).
/// </summary>
public sealed record ExcelReadSheet(string? Table, string? Page, IReadOnlyList<string> Headers, IReadOnlyList<string?> Keys, IReadOnlyList<ExcelReadRow> Rows);

/// <summary>Una fila leída: su número en la hoja (la cabecera es la 1) y el valor de cada columna.</summary>
public sealed record ExcelReadRow(int Number, IReadOnlyList<object?> Values);

/// <summary>
/// El motor de libros de Excel de las listas (20/11/2026). El runtime no conoce la librería: lo implementa
/// <c>DotFoundry.Reporting</c> con ClosedXML y lo registra <c>AddDotFoundryReporting</c>; sin él, las listas no ofrecen Excel.
/// </summary>
public interface IExcelWorkbook
{
    string ContentType { get; }

    /// <summary>El libro con la hoja de datos (celdas con su tipo, cabecera, autofiltro, primera fila fija) y la hoja oculta <c>_dotfoundry</c>.</summary>
    byte[] Write(ExcelSheet sheet);

    /// <summary>Lee un <c>.xlsx</c>; lanza <see cref="PlatformException"/> si no lo es o no tiene ninguna hoja con cabecera.</summary>
    ExcelReadSheet Read(byte[] content);

    /// <summary>El mismo libro con una columna «Error» en la hoja de datos con el mensaje de cada fila que falló (número de fila → texto).</summary>
    byte[] WithErrors(byte[] content, IReadOnlyDictionary<int, string> errors);
}
