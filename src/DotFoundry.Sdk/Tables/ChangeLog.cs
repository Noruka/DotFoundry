namespace DotFoundry.Tables;

/// <summary>
/// Saca una tabla o un campo del registro de cambios (20/11/2026). El registro de cambios
/// está siempre activo en todas las tablas de PostgreSQL de todas las extensiones (Shiruka, 13/11/2026):
/// este atributo es la única forma de excluir algo, para tablas de telemetría, colas o campos que cambian a cada momento
/// (el último número usado de una serie). En una tabla virtual o en un campo que no se guarda (calculado, FlowFilter,
/// variable de página) no hace nada y es el error <c>DF0281</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class NoChangeLogAttribute : Attribute;

/// <summary>Qué le pasó a la fila en una entrada del registro de cambios.</summary>
public enum ChangeLogType
{
    /// <summary>Se insertó la fila (una entrada por fila, sin valores: los tiene la propia fila).</summary>
    Insertion,
    /// <summary>Cambió un campo: una entrada por campo, con el valor anterior y el nuevo.</summary>
    Modification,
    /// <summary>Se borró la fila: una entrada con la foto de todos sus campos.</summary>
    Deletion,
}

/// <summary>Quién hizo el cambio: una persona con sesión, un cliente de la API (M2M) o un proceso del sistema.</summary>
public enum ChangeLogOrigin
{
    User,
    [Caption("API client")] ApiClient,
    System,
}

/// <summary>
/// Una entrada del historial de una fila (<see cref="IChangeLog.HistoryAsync"/>). Los valores van como texto en formato
/// invariante (fechas ISO 8601, punto decimal, nombre del enumerado); <see cref="FieldCaption"/> es el del idioma del
/// usuario si el campo sigue existiendo.
/// </summary>
public sealed record ChangeLogRecord(
    DateTimeOffset ChangedAt,
    ChangeLogType Type,
    string? Field,
    string? FieldCaption,
    string? OldValue,
    string? NewValue,
    Guid UserId,
    string? UserCode,
    ChangeLogOrigin Origin);

/// <summary>
/// El registro de cambios para el código de una extensión (se recibe por inyección). Las entradas se escriben en segundo
/// plano, en otra transacción, alrededor de un segundo después del guardado: <see cref="FlushAsync"/> espera a que se escriba
/// lo pendiente (para un informe o una prueba que necesite verlo ya).
/// </summary>
public interface IChangeLog
{
    /// <summary>Los cambios de una fila, del más reciente al más antiguo, hasta <paramref name="take"/>.</summary>
    Task<IReadOnlyList<ChangeLogRecord>> HistoryAsync(TableEntity row, int take = 100, CancellationToken cancellationToken = default);

    /// <summary>Escribe ya las entradas que esperan en la cola de este proceso.</summary>
    Task FlushAsync(CancellationToken cancellationToken = default);
}
