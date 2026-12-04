using System.ComponentModel.DataAnnotations.Schema;
using DotFoundry.Globalization;

namespace DotFoundry.Tables;

/// <summary>
/// Base de toda tabla. Aporta los campos de sistema (como <c>SystemId</c> y <c>SystemCreatedAt</c>) y
/// los ganchos que el runtime llama al guardar. Todo lo demás es EF Core normal: una extensión consulta con LINQ. No hay
/// <c>Init</c>: los valores por defecto de una fila nueva los dan los inicializadores de propiedad o el constructor de C#.
/// Los campos de sistema los rellena el framework; el código de negocio no los escribe.
/// </summary>
public abstract class TableEntity
{
    /// <summary>Identificador único de la fila, independiente de la clave primaria. Lo asigna el framework al insertar.</summary>
    public Guid SystemId { get; set; }

    public DateTimeOffset SystemCreatedAt { get; set; }

    /// <summary>Usuario que creó la fila, o <see cref="Guid.Empty"/> si actuó un proceso.</summary>
    public Guid SystemCreatedBy { get; set; }

    public DateTimeOffset SystemModifiedAt { get; set; }

    public Guid SystemModifiedBy { get; set; }

    /// <summary>
    /// Empresa a la que pertenece la fila, en las tablas por empresa (<see cref="TableAttribute.DataPerCompany"/>). La rellena
    /// el framework al insertar con la empresa actual de la sesión; en las tablas comunes al entorno no existe como columna.
    /// </summary>
    public string CompanyName { get; set; } = string.Empty;

    private Dictionary<Type, TableExtension>? _extensions;
    private Dictionary<string, object?>? _pageVariables;

    /// <summary>
    /// El valor que tenía la variable de página <paramref name="name"/> (<see cref="Pages.PageVariableAttribute"/>) tras
    /// calcular esta fila (<see cref="Pages.IAfterGetRecord{TEntity}"/>); null si la página no la ha calculado. Lo usa el motor de UI.
    /// </summary>
    public object? PageVariable(string name) => _pageVariables is not null && _pageVariables.TryGetValue(name, out var value) ? value : null;

    /// <summary>Guarda el valor de una variable de página para esta fila; lo llama el runtime al cargar la página.</summary>
    public void SetPageVariable(string name, object? value) => (_pageVariables ??= new(StringComparer.Ordinal))[name] = value;

    /// <summary>
    /// Los campos que otra extensión añadió a esta tabla con <see cref="ExtendsTableAttribute"/>:
    /// <c>customer.Extension&lt;CustomerLoyalty&gt;().Points</c>. El framework los
    /// carga junto a la fila (lista, ficha, <c>Record</c> de una acción) y los guarda con ella; si aún no se han cargado,
    /// devuelve una instancia nueva con los valores por defecto, que se guardará al guardar la fila.
    /// </summary>
    public TExtension Extension<TExtension>() where TExtension : TableExtension, new()
        => (TExtension)Extension(typeof(TExtension));

    /// <summary>Como <see cref="Extension{TExtension}"/>, con el tipo en tiempo de ejecución (lo usa el motor de UI).</summary>
    public TableExtension Extension(Type extensionType)
    {
        _extensions ??= [];
        if (!_extensions.TryGetValue(extensionType, out var extension))
        {
            extension = (TableExtension)Activator.CreateInstance(extensionType)!;
            extension.SystemId = SystemId;
            extension.CompanyName = CompanyName;
            _extensions[extensionType] = extension;
        }
        return extension;
    }

    /// <summary>Deja una fila de extensión leída de la base de datos junto a esta fila. Lo llama el framework al cargar.</summary>
    public void AttachExtension(TableExtension extension)
    {
        _extensions ??= [];
        _extensions[extension.GetType()] = extension;
    }

    /// <summary>
    /// Copia independiente de la fila con sus filas de extensión, para editarla aparte (el borrador de una celda en una
    /// lista) y volcarla o descartarla después. Copia los valores de las propiedades, no los objetos a los que apuntan.
    /// </summary>
    public TableEntity Clone()
    {
        var copy = (TableEntity)MemberwiseClone();
        copy._extensions = _extensions?.ToDictionary(pair => pair.Key, pair => (TableExtension)pair.Value.Clone());
        copy._pageVariables = _pageVariables is null ? null : new(_pageVariables, StringComparer.Ordinal);
        return copy;
    }

    /// <summary>Las filas de extensión que acompañan a esta fila (cargadas o creadas al pedirlas).</summary>
    [NotMapped]
    public IReadOnlyCollection<TableExtension> AttachedExtensions => _extensions?.Values ?? (IReadOnlyCollection<TableExtension>)[];

    /// <summary>Se ejecuta antes de insertar la fila. Lanza <see cref="PlatformException"/> para impedirlo.</summary>
    public virtual void OnInsert() { }

    /// <summary>Se ejecuta antes de guardar una fila modificada.</summary>
    public virtual void OnModify() { }

    /// <summary>Se ejecuta antes de borrar la fila.</summary>
    public virtual void OnDelete() { }

    /// <summary>
    /// Se ejecuta antes de renombrar la fila (cambiar su clave; 03/12/2026), con la clave nueva ya puesta; la anterior se lee con
    /// <see cref="IDataContext.OriginalAsync{TEntity}"/>. Lanza <see cref="PlatformException"/> para impedirlo. Renombrar no pasa
    /// por <see cref="OnModify"/>.
    /// </summary>
    public virtual void OnRename() { }

    /// <summary>
    /// Se ejecuta cuando el usuario cambia un campo en la ficha, con el nombre de la propiedad. Lanza
    /// <see cref="FieldValidationException"/> para rechazar el valor; la UI lo muestra junto al campo.
    /// </summary>
    public virtual void OnValidate(string fieldName) { }

    // Los ganchos con acceso a datos (15/10/2026) pueden leer y escribir otras tablas.
    // Reciben el IDataContext de la misma transacción que guarda la fila. Por defecto llaman al gancho
    // sin datos, así que una tabla sobrescribe uno u otro, no los dos.

    /// <summary>
    /// <see cref="OnInsert"/> con acceso a otras tablas: <c>var plan = await data.GetAsync&lt;Plan&gt;(PlanCode);</c>. Corre
    /// dentro del guardado, en su transacción; las consultas ven la base y lo que este guardado aún no ha escrito no.
    /// </summary>
    public virtual Task OnInsertAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnInsert();
        return Task.CompletedTask;
    }

    /// <summary><see cref="OnModify"/> con acceso a otras tablas.</summary>
    public virtual Task OnModifyAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnModify();
        return Task.CompletedTask;
    }

    /// <summary><see cref="OnDelete"/> con acceso a otras tablas (p. ej., impedir el borrado si hay filas que dependen de esta).</summary>
    public virtual Task OnDeleteAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnDelete();
        return Task.CompletedTask;
    }

    /// <summary><see cref="OnRename"/> con acceso a otras tablas (<c>var anterior = await data.OriginalAsync(this);</c>).</summary>
    public virtual Task OnRenameAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnRename();
        return Task.CompletedTask;
    }

    /// <summary>
    /// <see cref="OnValidate"/> con acceso a otras tablas: copiar el precio del plan al elegirlo, comprobar que el recurso
    /// está libre. La ficha lo llama en una transacción corta; lo que el gancho cambie en otras tablas se guarda con ella,
    /// la fila validada no (se guarda al salir del campo, como siempre).
    /// </summary>
    public virtual Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
    {
        OnValidate(fieldName);
        return Task.CompletedTask;
    }

    /// <summary>Falla si el campo está vacío.</summary>
    protected static void TestField<T>(T value, string fieldName)
    {
        var empty = value is null
            || (value is string s && string.IsNullOrWhiteSpace(s))
            || value.Equals(default(T));
        if (empty)
            throw new FieldValidationException(fieldName, Translations.T("'{0}' must have a value.", fieldName));
    }
}
