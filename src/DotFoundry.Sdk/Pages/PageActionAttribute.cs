namespace DotFoundry.Pages;

/// <summary>
/// Declara un método de una página (o de una clase con <see cref="ExtendsPageAttribute"/>) como acción.
/// El método es público, de instancia, devuelve <c>void</c>, <c>Task</c> o
/// <c>ValueTask</c> y recibe, en el orden que quiera, cualquiera de: <see cref="ActionContext{TEntity}"/>, la entidad
/// actual (<c>TEntity</c>), <c>IQueryable&lt;TEntity&gt;</c> con las filas seleccionadas, <see cref="Tables.IDataContext"/>,
/// <see cref="Extensions.ICurrentUser"/>, <see cref="CancellationToken"/>, un <see cref="ActionFile"/> que la UI pide al
/// usuario antes de ejecutar y cualquier servicio registrado. Cada ejecución corre en su propio ámbito de
/// unidad de trabajo: si el método termina, se guarda y confirma; si lanza, se revierte y el error llega a la UI.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class PageActionAttribute(string caption) : Attribute
{
    /// <summary>Texto del botón o de la entrada del menú (clave de recursos, como <see cref="Tables.CaptionAttribute"/>).</summary>
    public string Caption { get; } = caption;

    /// <summary>Nombre de un icono de Lucide (<c>ban</c>, <c>trending-up</c>…); sin icono, solo el texto.</summary>
    public string? Icon { get; init; }

    /// <summary>Área del menú de acciones.</summary>
    public ActionArea Area { get; init; } = ActionArea.Process;

    /// <summary>Promocionada: un botón propio en la barra de acciones. Sin promocionar, va en el menú desplegable de su área.</summary>
    public bool Promoted { get; init; }

    /// <summary>Submenú dentro del área (varias acciones con el mismo grupo comparten submenú).</summary>
    public string? Group { get; init; }

    /// <summary>Si se indica, la UI pide confirmación con este texto antes de ejecutar.</summary>
    public string? Confirm { get; init; }

    /// <summary>La confirmación se pinta como destructiva (botón rojo).</summary>
    public bool Destructive { get; init; }

    /// <summary>
    /// Qué necesita la acción para habilitarse. Con <see cref="ActionScope.Auto"/> se deduce de los parámetros: la entidad
    /// → <see cref="ActionScope.Record"/>, <c>IQueryable&lt;TEntity&gt;</c> → <see cref="ActionScope.Selection"/>, nada → <see cref="ActionScope.Page"/>.
    /// </summary>
    public ActionScope Scope { get; init; } = ActionScope.Auto;

    /// <summary>
    /// Permiso que el usuario necesita para ver y ejecutar la acción. Lo comprueba el autorizador de acciones del runtime
    /// (punto de enganche del sistema de permisos); sin permiso declarado, la acción es de quien pueda abrir la página.
    /// </summary>
    public string? Permission { get; init; }

    /// <summary>Texto de ayuda que se muestra al pasar el ratón por el botón de la acción (un <c>BbTooltip</c>).</summary>
    public string? Tooltip { get; init; }

    /// <summary>
    /// Método de la misma clase que dice si la acción está habilitada: público, de instancia y
    /// devuelve <c>bool</c>. Puede no recibir la fila, como un booleano de la página (<c>Enabled = nameof(Locked)</c> con
    /// <c>bool Locked()</c>), o recibirla (<c>Enabled = nameof(CanPost)</c> con <c>bool CanPost(Invoice i)</c>), que sin fila
    /// no restringe. Deshabilitada, el botón se pinta apagado y el runtime se niega a ejecutarla.
    /// </summary>
    public string? Enabled { get; init; }

    /// <summary>Como <see cref="Enabled"/> (con o sin fila), pero la acción ni se muestra.</summary>
    public string? Visible { get; init; }

    /// <summary>
    /// En una acción que recibe un <see cref="ActionFile"/>: los tipos de archivo que se ofrecen al elegirlo (<c>.nupkg</c>,
    /// <c>.csv,.xlsx</c>, <c>image/*</c>). Sin él, cualquiera.
    /// </summary>
    public string? Accept { get; init; }

    /// <summary>En una acción que recibe un <see cref="ActionFile"/>: tamaño máximo en bytes (10 MB por defecto).</summary>
    public long MaxFileSize { get; init; } = DefaultMaxFileSize;

    /// <summary>Tamaño máximo por defecto de un archivo de acción.</summary>
    public const long DefaultMaxFileSize = 10 * 1024 * 1024;
}

/// <summary>Áreas del menú de acciones.</summary>
public enum ActionArea
{
    /// <summary>Operaciones sobre los datos de la página (Procesar).</summary>
    Process,
    /// <summary>Abrir otras páginas (Navegar).</summary>
    Navigation,
    /// <summary>Informes.</summary>
    Reports,
    /// <summary>Páginas relacionadas con el registro.</summary>
    Related,
}

/// <summary>Sobre qué actúa una acción, y por tanto cuándo está habilitada.</summary>
public enum ActionScope
{
    /// <summary>Se deduce de los parámetros del método.</summary>
    Auto,
    /// <summary>Siempre habilitada; no depende de ninguna fila.</summary>
    Page,
    /// <summary>Una fila: la de la ficha o la única seleccionada en la lista.</summary>
    Record,
    /// <summary>Una o más filas: la selección de la lista (también «todas las que coinciden») o la fila de la ficha.</summary>
    Selection,
}

/// <summary>
/// Añade acciones a una página de otra extensión (o de la misma): los métodos con
/// <see cref="PageActionAttribute"/> de esta clase se muestran en la página indicada. La clase necesita un constructor
/// sin parámetros; se instancia en cada ejecución.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ExtendsPageAttribute(Type pageType) : Attribute
{
    public Type PageType { get; } = pageType;
}
