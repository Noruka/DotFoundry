using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

public sealed record PageMetadata(
    Type ClrType,
    string Name,
    string Caption,
    PageKind Kind,
    TableMetadata Table,
    ExtensionMetadata Extension,
    PageLayout Layout,
    UsageCategory Category = UsageCategory.None)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    /// <summary>What the page is for (<see cref="PageAttribute.AboutText"/>) in the user's language, or null.</summary>
    public string? AboutText => SourceAboutText is { } text ? Translations.Of(ClrType.Assembly, text) : null;

    /// <summary>The <see cref="PageAttribute.AboutText"/> in code, in English (the translation key), or null.</summary>
    public string? SourceAboutText { get; init; }

    /// <summary>The extension's own search group (<see cref="PageAttribute.CategoryType"/>), or null.</summary>
    public UsageCategoryMetadata? CustomCategory { get; init; }

    /// <summary>Shows up in search (Ctrl+K) only if it has a usage category, built-in or the extension's own.</summary>
    public bool Searchable => Category != UsageCategory.None || CustomCategory is not null;

    /// <summary>
    /// Delayed insert (<see cref="PageAttribute.DelayedInsert"/>): on a list, "New" adds a line in the grid; on a card, the new
    /// record is inserted when leaving it rather than when its key is complete.
    /// </summary>
    public bool DelayedInsert { get; init; }

    /// <summary>Whether users and profiles can personalize the page (<see cref="PageAttribute.Personalizable"/>, true by default).</summary>
    public bool Personalizable { get; init; } = true;

    /// <summary>Whether the list offers "Export to Excel" (<see cref="PageAttribute.ExcelExport"/>): internal lists and list parts only.</summary>
    public bool ExcelExport { get; init; }

    /// <summary>Whether the list offers "Import from Excel" (<see cref="PageAttribute.ExcelImport"/>); insert or modify permission is also required.</summary>
    public bool ExcelImport { get; init; }

    /// <summary>Also served without a session at <c>/{tenant}/{environment}/public/{page}</c> (<see cref="PageAccess.Public"/>).</summary>
    public bool IsPublic { get; init; }

    /// <summary>Whether the page can be opened embedded with a signed link (<see cref="PageAccess.Embedded"/>).</summary>
    public bool IsEmbeddable { get; init; }

    /// <summary>On an API page, what it publishes through OData (<see cref="ApiPageAttribute"/>); null otherwise.</summary>
    public ApiMetadata? Api { get; init; }

    /// <summary>The page variables (<see cref="PageVariableAttribute"/>), as read-only fields that are not part of the table.</summary>
    public IReadOnlyList<FieldMetadata> Variables { get; init; } = [];

    /// <summary>Whether the page computes something per row on load (<see cref="IAfterGetRecord{TEntity}"/> or <see cref="IAfterGetRecords{TEntity}"/>).</summary>
    public bool HandlesRecords { get; init; }

    /// <summary>The page state properties (<see cref="PageStateAttribute"/>), copied between instances.</summary>
    public IReadOnlyList<PropertyInfo> State { get; init; } = [];

    /// <summary>Whether the page implements <see cref="IOnOpenPage"/>.</summary>
    public bool OnOpenPage { get; init; }

    /// <summary>Whether the page implements <see cref="IOnNewRecord{TEntity}"/>.</summary>
    public bool OnNewRecord { get; init; }

    /// <summary>Whether the page implements <see cref="IOnQueryClosePage{TEntity}"/>.</summary>
    public bool OnQueryClosePage { get; init; }

    /// <summary>What a page column or field shows: a table field (or a table extension's) or a page variable.</summary>
    public FieldMetadata? FindField(PropertyInfo property)
        => property.DeclaringType?.IsAssignableTo(typeof(PageDefinition)) == true
            ? Variables.FirstOrDefault(v => v.Property.Name == property.Name)
            : Table.FindField(property);

    public FieldMetadata Field(PropertyInfo property) => FindField(property)
        ?? throw new KeyNotFoundException($"{ClrType.Name} shows no field '{property.DeclaringType?.Name}.{property.Name}'.");

    /// <summary>Whether the page or its fields have <c>Editable</c> rules, which are checked on save.</summary>
    public bool HasEditableRules => Layout.EditableWhen is not null
        || Layout.Columns.Concat(Layout.Groups.SelectMany(g => g.Fields)).Any(f => f.EditableWhen is not null);

    /// <summary>The page actions in declaration order: the class's own, then those added with <see cref="ExtendsPageAttribute"/>.</summary>
    public IReadOnlyList<PageActionMetadata> Actions { get; init; } = [];

    /// <summary>The <c>[ExtendsPage]</c> classes that add something to this page (its page extensions), in compilation order.</summary>
    public IReadOnlyList<Type> ExtendedBy { get; init; } = [];

    /// <summary>
    /// The page's field rules and change reactions (<see cref="IPageValidations{TEntity}"/>) followed by those of its page
    /// extensions: they run only when the user changes a field on this page, after the table's.
    /// </summary>
    public IReadOnlyList<FieldValidation> Validations { get; init; } = [];

    public PageActionMetadata? FindAction(string name) => Actions.FirstOrDefault(a => a.Name == name);

    /// <summary>The reports placed on the page with <see cref="Reports.PageReportAttribute"/>.</summary>
    public IReadOnlyList<PageReportMetadata> Reports { get; init; } = [];
}

/// <summary>
/// A search group declared by an extension (<see cref="UsageCategoryDefinition"/>). Its identity (<see cref="Name"/>) is the
/// full type name.
/// </summary>
public sealed record UsageCategoryMetadata(Type ClrType, string SourceCaption, ExtensionMetadata Extension)
{
    public string Name => ClrType.FullName!;

    /// <summary>The caption in the user's language.</summary>
    public string Caption => Translations.Of(ClrType.Assembly, SourceCaption);
}
