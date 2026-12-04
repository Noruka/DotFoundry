using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Lo que una acción recibe del runtime: los datos de su unidad de trabajo, quién la ejecuta, y la forma de avisar al
/// usuario o abrir otra página al terminar. Lo construye el runtime; el código de negocio solo lo consume.
/// </summary>
public abstract class ActionContext : DotFoundry.Dialogs.IUserDialogs
{
    private readonly List<string> _messages = [];
    private readonly List<PageOpenRequest> _opens = [];
    private readonly List<ActionDialog> _dialogs = [];

    protected ActionContext(IDataContext data, ICurrentUser user, int selectedCount, CancellationToken cancellationToken)
    {
        Data = data;
        User = user;
        SelectedCount = selectedCount;
        CancellationToken = cancellationToken;
    }

    /// <summary>Consultas y cambios dentro de la transacción de la acción.</summary>
    public IDataContext Data { get; }

    public ICurrentUser User { get; }

    /// <summary>Cuántas filas abarca la acción (0 en una acción de página).</summary>
    public int SelectedCount { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>Si hay un usuario delante que pueda contestar una pregunta (no en la API ni en un job).</summary>
    public bool GuiAllowed => DotFoundry.Dialogs.Dialog.GuiAllowed;

    /// <summary>
    /// Pregunta sí o no a mitad de la acción y espera la respuesta (03/12/2026). Antes de guardar nada: después de escribir
    /// en la base de datos no se puede preguntar (<c>DF0205</c>). Ver <see cref="DotFoundry.Dialogs.IUserDialogs"/>.
    /// </summary>
    public Task<bool> ConfirmAsync(string question, bool defaultAnswer = true) => DotFoundry.Dialogs.Dialog.ConfirmAsync(question, defaultAnswer);

    /// <summary>Elegir una opción a mitad de la acción: la posición elegida o null si se cancela.</summary>
    public Task<int?> StrMenuAsync(IReadOnlyList<string> options, int defaultOption = 0, string? instruction = null) => DotFoundry.Dialogs.Dialog.StrMenuAsync(options, defaultOption, instruction);

    /// <summary>Elegir un valor de un enumerado a mitad de la acción, o null si se cancela.</summary>
    public Task<TEnum?> StrMenuAsync<TEnum>(string? instruction = null, TEnum? defaultValue = null) where TEnum : struct, Enum => DotFoundry.Dialogs.Dialog.StrMenuAsync(instruction, defaultValue);

    /// <summary>Texto que la UI muestra al usuario cuando la acción termina bien (una notificación).</summary>
    public void Message(string text) => _messages.Add(text);

    /// <summary>Abre una página encima de la actual al terminar: una lista, o una ficha de la fila dada (nueva si es null).</summary>
    public void Open<TPage>(TableEntity? record = null) where TPage : PageDefinition => Open(typeof(TPage), record?.SystemId);

    /// <summary>Como <see cref="Open{TPage}(TableEntity)"/>, con el tipo de página en tiempo de ejecución.</summary>
    public void Open(Type pageType, Guid? systemId = null) => _opens.Add(new PageOpenRequest(pageType, systemId));

    /// <summary>
    /// Abre al terminar una lista o un diagrama filtrados (19/10/2026): campo (nombre de propiedad) → filtro con la sintaxis de
    /// filtros. Los filtros van en la dirección y el usuario los ve y los puede
    /// quitar: <c>context.OpenFiltered&lt;FlowDesigner&gt;(new() { ["FlowCode"] = flow.Code })</c> enseña un solo flujo.
    /// </summary>
    public void OpenFiltered<TPage>(Dictionary<string, string> filters) where TPage : PageDefinition => _opens.Add(new PageOpenRequest(typeof(TPage), null) { Filters = filters });

    /// <summary>
    /// Abre al terminar la ficha de una fila nueva con valores ya puestos (nombre de propiedad → valor), como una ficha nueva
    /// desde una subpágina: «Copy» de un entorno abre el entorno nuevo con el origen y el tipo rellenos. La fila no se
    /// inserta hasta que el usuario completa la ficha.
    /// </summary>
    public void OpenNew<TPage>(IReadOnlyDictionary<string, object?> defaults) where TPage : PageDefinition => _opens.Add(new PageOpenRequest(typeof(TPage), null, defaults));

    /// <summary>
    /// Abre una dirección al terminar: una página que no es de la plataforma (el panel de
    /// Hangfire), otro entorno o una web externa. Una dirección de otro sitio se abre en otra pestaña.
    /// </summary>
    public void Hyperlink(string url) => Link = url;

    /// <summary>
    /// Muestra al terminar un diálogo con un texto que el usuario puede leer entero y copiar: un
    /// secreto que solo se enseña una vez, un informe. Para un aviso corto basta <see cref="Message"/>.
    /// </summary>
    public void Show(string caption, string text) => _dialogs.Add(new ActionDialog(caption, text));

    /// <summary>
    /// Entrega un archivo al navegador al terminar (19/10/2026): una exportación a Excel o
    /// CSV, un ZIP. Uno por acción (varios van en un ZIP; otra llamada lo sustituye). No se guarda en el almacenamiento: el
    /// runtime lo tiene en memoria unos minutos para una sola descarga de quien ejecutó la acción. Para un archivo que se
    /// quede con un registro, <c>IFileStorage</c>.
    /// </summary>
    public void Download(string fileName, string contentType, byte[] content) => DownloadFile = new ActionFile(fileName, contentType, content);

    /// <summary>El archivo que la acción pidió descargar, o null.</summary>
    public ActionFile? DownloadFile { get; private set; }

    /// <summary>La dirección que la acción pidió abrir, o null.</summary>
    public string? Link { get; private set; }

    /// <summary>Los diálogos que la acción pidió mostrar.</summary>
    public IReadOnlyList<ActionDialog> Dialogs => _dialogs;

    /// <summary>Lo que la acción pidió mostrar; lo lee la UI al terminar.</summary>
    public IReadOnlyList<string> Messages => _messages;

    /// <summary>Las páginas que la acción pidió abrir; las apila la UI al terminar.</summary>
    public IReadOnlyList<PageOpenRequest> Opens => _opens;
}

/// <summary>El contexto tipado con la tabla de la página.</summary>
public sealed class ActionContext<TEntity> : ActionContext where TEntity : TableEntity
{
    public ActionContext(IDataContext data, ICurrentUser user, TEntity? record, IQueryable<TEntity> selected, int selectedCount, CancellationToken cancellationToken)
        : base(data, user, selectedCount, cancellationToken)
    {
        Record = record;
        Selected = selected;
    }

    /// <summary>
    /// La fila actual, rastreada: en una ficha, la que se muestra (ya guardada); en una lista, la única seleccionada. Null
    /// en una acción de página o con varias filas seleccionadas. Los cambios que se le hagan se guardan al terminar.
    /// </summary>
    public TEntity? Record { get; }

    /// <summary>
    /// Las filas sobre las que actúa: la selección de la lista (si el usuario eligió «todas las que coinciden», todas las
    /// que cumplen los filtros, aunque no estén en pantalla) o la fila de la ficha. Es una consulta: se puede recorrer,
    /// contar o afinar con LINQ, y las entidades que devuelve se rastrean.
    /// </summary>
    public IQueryable<TEntity> Selected { get; }

    /// <summary>
    /// En un diario (<see cref="WorksheetPage{TLine}"/>, 03/12/2026): todas las líneas del lote abierto (y del usuario, con
    /// <c>PerUser</c>), estén o no seleccionadas o en pantalla; lo que procesa «Post». Fuera de un diario, ninguna fila. Es
    /// una consulta: las entidades que devuelve se rastrean, así que borrarlas o cambiarlas se guarda al terminar.
    /// </summary>
    public IQueryable<TEntity> Batch { get; init; } = Enumerable.Empty<TEntity>().AsQueryable();

    /// <summary>En un diario con lote, la clave del lote abierto; null en otro caso.</summary>
    public string? BatchKey { get; init; }
}

/// <summary>Petición de abrir una página al terminar una acción; en una ficha nueva, <see cref="Defaults"/> rellena la fila.</summary>
public sealed record PageOpenRequest(Type PageType, Guid? SystemId, IReadOnlyDictionary<string, object?>? Defaults = null)
{
    /// <summary>Los filtros con los que se abre una lista o un diagrama (campo → filtro), o null.</summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
}

/// <summary>Un texto que la acción pidió mostrar en un diálogo (<see cref="ActionContext.Show"/>).</summary>
public sealed record ActionDialog(string Caption, string Text);

/// <summary>
/// El archivo que el usuario elige al ejecutar una acción que lo recibe como parámetro:
/// la UI lo pide antes de ejecutar (<see cref="PageActionAttribute.Accept"/>, <see cref="PageActionAttribute.MaxFileSize"/>)
/// y la acción recibe el nombre, el tipo y el contenido. Sin archivo, la acción no se ejecuta.
/// </summary>
public sealed record ActionFile(string Name, string ContentType, byte[] Content)
{
    public Stream OpenRead() => new MemoryStream(Content, writable: false);
}
