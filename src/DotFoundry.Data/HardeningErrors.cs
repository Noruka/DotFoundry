namespace DotFoundry.Data;

/// <summary>
/// Códigos de los errores de solidez en tiempo de ejecución (03/12/2026, tramo <c>DF0380</c>–<c>DF0389</c>): no los da el
/// compilador de metadatos, sino la plataforma cuando el código de una extensión o una operación se sale de lo previsto. El
/// código va al final del mensaje; el catálogo está en <c>docs/errores.md</c>.
/// </summary>
public static class HardeningErrors
{
    /// <summary>Los suscriptores «después» de un guardado se realimentan sin fin.</summary>
    public const string SaveCascade = "DF0380";

    /// <summary>Un error no previsto en el código de una extensión (acción, disparador, variable de página); lleva un id para buscarlo en el registro.</summary>
    public const string UnexpectedError = "DF0381";

    /// <summary>Otra sesión cambió el registro mientras una acción lo modificaba.</summary>
    public const string ConcurrentChange = "DF0382";

    /// <summary>Un error de la base de datos en una acción (restricción, tipo, tiempo de espera) que no traduce ninguna regla.</summary>
    public const string DatabaseError = "DF0383";

    /// <summary>Una operación masiva supera el máximo de filas que admite.</summary>
    public const string TooManyRows = "DF0384";

    /// <summary>Ya no sale (03/12/2026): la cola de trabajos no vuelve a tomar una entrada en proceso. Queda reservado.</summary>
    public const string JobOverlap = "DF0385";

    /// <summary>Un job de una extensión superó su tiempo máximo y se canceló.</summary>
    public const string JobTimeout = "DF0386";

    /// <summary>Un cliente de la API superó su límite de peticiones (429).</summary>
    public const string RateLimited = "DF0387";

    /// <summary>No se pudo hacer la copia de un entorno de producción antes de actualizar una extensión: la actualización no se hace.</summary>
    public const string SnapshotFailed = "DF0388";
}
