using DotFoundry.Tables;

namespace DotFoundry.Files;

/// <summary>
/// Exporta filas de una tabla a Excel desde código (20/11/2026), lo mismo que «Export to Excel» de una lista: una acción
/// lo pide por inyección y entrega el archivo con <c>ActionContext.Download</c> o lo guarda con <see cref="IFileStorage"/>.
/// Lee con los permisos de quien actúa; cada celda va con su tipo (número, fecha, booleano), los enumerados por su caption
/// y una hoja oculta <c>_dotfoundry</c> dice de qué tabla y campo es cada columna, para que el archivo sirva de plantilla de
/// «Import from Excel».
/// </summary>
public interface IExcelExport
{
    /// <summary>
    /// Las filas de <typeparamref name="T"/> que cumplen <paramref name="filters"/> (propiedad → filtro con la sintaxis de filtros,
    /// <c>["Blocked"] = "No"</c>) con las <paramref name="columns"/> dadas (nombres de propiedad, o <c>Extensión.Propiedad</c>
    /// para un campo de extensión de tabla). Sin columnas, las de la primera lista de la tabla o, si no tiene, sus campos.
    /// Lanza si son más de las que admite una exportación al momento.
    /// </summary>
    Task<ExcelFile> ExportAsync<T>(IReadOnlyDictionary<string, string>? filters = null, IReadOnlyList<string>? columns = null, CancellationToken cancellationToken = default)
        where T : TableEntity;
}

/// <summary>Un libro de Excel generado: nombre de archivo, tipo y contenido, y cuántas filas lleva.</summary>
public sealed record ExcelFile(string FileName, string ContentType, byte[] Content, int Rows);
