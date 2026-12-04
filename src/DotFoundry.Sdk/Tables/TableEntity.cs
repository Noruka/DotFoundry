using System.ComponentModel.DataAnnotations.Schema;
using DotFoundry.Globalization;

namespace DotFoundry.Tables;

/// <summary>
/// Base of every table. Provides the system fields (such as <c>SystemId</c> and <c>SystemCreatedAt</c>) and the
/// triggers the runtime calls when saving. Everything else is plain EF Core: an extension queries with LINQ. There is no
/// <c>Init</c>: the default values of a new row come from C# property initializers or the constructor.
/// The framework fills in the system fields; business code does not write them.
/// </summary>
public abstract class TableEntity
{
    /// <summary>Unique row identifier, independent of the primary key. Assigned by the framework on insert.</summary>
    public Guid SystemId { get; set; }

    public DateTimeOffset SystemCreatedAt { get; set; }

    /// <summary>User who created the row, or <see cref="Guid.Empty"/> if a process did.</summary>
    public Guid SystemCreatedBy { get; set; }

    public DateTimeOffset SystemModifiedAt { get; set; }

    public Guid SystemModifiedBy { get; set; }

    /// <summary>
    /// Company the row belongs to, on per-company tables (<see cref="TableAttribute.DataPerCompany"/>). The framework
    /// fills it in on insert with the session's current company; on environment-wide tables it is not a column.
    /// </summary>
    public string CompanyName { get; set; } = string.Empty;

    private Dictionary<Type, TableExtension>? _extensions;
    private Dictionary<string, object?>? _pageVariables;

    /// <summary>
    /// The value page variable <paramref name="name"/> (<see cref="Pages.PageVariableAttribute"/>) had after this row
    /// was computed (<see cref="Pages.IAfterGetRecord{TEntity}"/>); null if the page has not computed it. Used by the UI engine.
    /// </summary>
    public object? PageVariable(string name) => _pageVariables is not null && _pageVariables.TryGetValue(name, out var value) ? value : null;

    /// <summary>Stores a page variable value for this row; called by the runtime when the page loads.</summary>
    public void SetPageVariable(string name, object? value) => (_pageVariables ??= new(StringComparer.Ordinal))[name] = value;

    /// <summary>
    /// The fields another extension added to this table with <see cref="ExtendsTableAttribute"/>:
    /// <c>customer.Extension&lt;CustomerLoyalty&gt;().Points</c>. The framework loads them with the row (list, card,
    /// an action's <c>Record</c>) and saves them with it; if they are not loaded yet, returns a new instance with the
    /// default values, which is saved when the row is saved.
    /// </summary>
    public TExtension Extension<TExtension>() where TExtension : TableExtension, new()
        => (TExtension)Extension(typeof(TExtension));

    /// <summary>Like <see cref="Extension{TExtension}"/>, with the type at run time (used by the UI engine).</summary>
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

    /// <summary>
    /// Attaches an extension row read from the database to this row. Called by the framework on load.
    /// </summary>
    public void AttachExtension(TableExtension extension)
    {
        _extensions ??= [];
        _extensions[extension.GetType()] = extension;
    }

    /// <summary>
    /// Independent copy of the row with its extension rows, to edit separately (the draft of a list cell) and apply or
    /// discard later. Copies property values, not the objects they point to.
    /// </summary>
    public TableEntity Clone()
    {
        var copy = (TableEntity)MemberwiseClone();
        copy._extensions = _extensions?.ToDictionary(pair => pair.Key, pair => (TableExtension)pair.Value.Clone());
        copy._pageVariables = _pageVariables is null ? null : new(_pageVariables, StringComparer.Ordinal);
        return copy;
    }

    /// <summary>The extension rows attached to this row (loaded, or created when requested).</summary>
    [NotMapped]
    public IReadOnlyCollection<TableExtension> AttachedExtensions => _extensions?.Values ?? (IReadOnlyCollection<TableExtension>)[];

    /// <summary>Runs before the row is inserted. Throw <see cref="PlatformException"/> to prevent it.</summary>
    public virtual void OnInsert() { }

    /// <summary>Runs before a modified row is saved.</summary>
    public virtual void OnModify() { }

    /// <summary>Runs before the row is deleted.</summary>
    public virtual void OnDelete() { }

    /// <summary>
    /// Runs before the row is renamed (its key changes), with the new key already set; read the old one with
    /// <see cref="IDataContext.OriginalAsync{TEntity}"/>. Throw <see cref="PlatformException"/> to prevent it. Renaming
    /// does not go through <see cref="OnModify"/>.
    /// </summary>
    public virtual void OnRename() { }

    /// <summary>
    /// Runs when the user changes a field on the card, with the property name. Throw
    /// <see cref="FieldValidationException"/> to reject the value; the UI shows it next to the field.
    /// </summary>
    public virtual void OnValidate(string fieldName) { }

    // The data-access triggers can read and write other tables. They receive the IDataContext of the same transaction
    // that saves the row. By default they call the trigger without data access, so a table overrides one or the other,
    // not both.

    /// <summary>
    /// <see cref="OnInsert"/> with access to other tables: <c>var plan = await data.GetAsync&lt;Plan&gt;(PlanCode);</c>.
    /// Runs inside the save, in its transaction; queries see the database, not what this save has not written yet.
    /// </summary>
    public virtual Task OnInsertAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnInsert();
        return Task.CompletedTask;
    }

    /// <summary><see cref="OnModify"/> with access to other tables.</summary>
    public virtual Task OnModifyAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnModify();
        return Task.CompletedTask;
    }

    /// <summary>
    /// <see cref="OnDelete"/> with access to other tables (e.g. to block the delete if rows depend on this one).
    /// </summary>
    public virtual Task OnDeleteAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnDelete();
        return Task.CompletedTask;
    }

    /// <summary>
    /// <see cref="OnRename"/> with access to other tables (<c>var previous = await data.OriginalAsync(this);</c>).
    /// </summary>
    public virtual Task OnRenameAsync(IDataContext data, CancellationToken cancellationToken)
    {
        OnRename();
        return Task.CompletedTask;
    }

    /// <summary>
    /// <see cref="OnValidate"/> with access to other tables: copy the plan's price when it is chosen, check that the
    /// resource is free. The card calls it in a short transaction; what the trigger changes in other tables is saved
    /// with it, the validated row is not (it is saved when the user leaves the field, as usual).
    /// </summary>
    public virtual Task OnValidateAsync(string fieldName, IDataContext data, CancellationToken cancellationToken)
    {
        OnValidate(fieldName);
        return Task.CompletedTask;
    }

    /// <summary>Fails if the field is empty.</summary>
    protected static void TestField<T>(T value, string fieldName)
    {
        var empty = value is null
            || (value is string s && string.IsNullOrWhiteSpace(s))
            || value.Equals(default(T));
        if (empty)
            throw new FieldValidationException(fieldName, Translations.T("'{0}' must have a value.", fieldName));
    }
}
