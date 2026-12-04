namespace DotFoundry.Testing;

/// <summary>
/// Los códigos de error del kit de pruebas (<c>DF0300</c>–<c>DF0309</c>). No son errores del modelo: dicen que la prueba
/// pide algo que la página o el entorno no permiten, y qué corregir. Catálogo en <c>docs/errores.md</c>.
/// </summary>
public static class DotFoundryTestErrors
{
    /// <summary>No hay base de datos: ni <c>DOTFOUNDRY_TEST_PG</c> ni <see cref="DotFoundryTestOptions.ConnectionString"/>.</summary>
    public const string DatabaseUnavailable = "DF0300";

    /// <summary>La extensión no compila como modelo o su paquete no valida.</summary>
    public const string ExtensionInvalid = "DF0301";

    /// <summary>La extensión depende de otra que no se añadió al entorno de prueba.</summary>
    public const string DependencyMissing = "DF0302";

    /// <summary>La clase no es una página del modelo instalado, o no es del tipo que se abre (una ficha abierta como lista).</summary>
    public const string PageUnknown = "DF0303";

    /// <summary>El campo no está en la página, o está oculto (Visible) para la fila.</summary>
    public const string FieldNotOnPage = "DF0304";

    /// <summary>El usuario no podría editar el campo: calculado, de solo lectura, clave de una fila ya insertada o Editable.</summary>
    public const string FieldNotEditable = "DF0305";

    /// <summary>La acción no existe en la página, o está oculta o deshabilitada para las filas actuales.</summary>
    public const string ActionUnavailable = "DF0306";

    /// <summary>La sesión no tiene permiso para la acción, la página o la tabla.</summary>
    public const string ActionDenied = "DF0307";

    /// <summary>La acción pide opciones (su diálogo) y la prueba no las dio.</summary>
    public const string ActionOptionsMissing = "DF0308";

    /// <summary>La fila no existe o los filtros de la página la ocultan.</summary>
    public const string RecordNotFound = "DF0309";
}

/// <summary>Un error de la prueba con su código <c>DF03xx</c> (<see cref="DotFoundryTestErrors"/>); el mensaje dice qué corregir.</summary>
public sealed class DotFoundryTestException(string code, string message) : Exception($"{code}: {message}")
{
    public string Code { get; } = code;
}
