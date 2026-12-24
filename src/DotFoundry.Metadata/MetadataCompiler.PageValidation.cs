using DotFoundry.Pages;

namespace DotFoundry.Metadata;

public static partial class MetadataCompiler
{
    /// <summary>The checks that need every page compiled: a page can refer to one of another extension.</summary>
    private static void ValidatePages(List<ExtensionMetadata> extensions, List<TableMetadata> tables, List<PageMetadata> pages, List<MetadataError> errors)
    {
        foreach (var page in pages)
        {
            ValidateFields(page, errors);
            ValidateElements(page, errors);
            ValidateTotals(page, errors);
            ValidatePreview(page, errors);
            ValidatePersonalization(page, errors);
            ValidatePublic(page, errors);
            ValidateEmbedded(page, errors);
            ValidateChangeLog(page, errors);
            ValidateTriggers(page, errors);
        }
        // Subpages are validated once all pages exist: a card can place a subpage from another extension.
        var pagesByType = pages.ToDictionary(p => p.ClrType);
        foreach (var page in pages)
        {
            ValidateParts(page, pagesByType, errors);
            ValidateOpensCard(page, pagesByType, errors);
            ValidateSearch(page, errors);
            ValidateNewDialog(page, errors);
        }
        ValidateTablePages(tables, pagesByType, errors);
        ValidateWizards(pages, extensions, errors);
        ValidateWorksheets(pages, errors);
        ValidateQueryPages(pages, pagesByType, errors);
    }

    /// <summary>Every field the page shows (columns, groups, filters) is a field of its table or of a table extension.</summary>
    private static void ValidateFields(PageMetadata page, List<MetadataError> errors)
    {
        var shown = page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)).Concat(page.Layout.FilterFields);
        foreach (var field in shown)
        {
            if (page.FindField(field.Property) is null && !field.IsVariable)
                errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"Page '{page.ClrType.Name}' shows '{field.Property.DeclaringType?.Name}.{field.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
        }
        // A FlowFilter field has no value to render: it only goes in the filter pane.
        foreach (var field in page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields)))
        {
            if (page.Table.FindField(field.Property) is { IsFlowFilter: true } flowFilter)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' shows the FlowFilter field '{flowFilter.Key}' as a column or field; it has no value: users set it in the filter pane (Filter totals by).", page.Name));
        }
        foreach (var view in page.Layout.Views)
        {
            if (string.IsNullOrWhiteSpace(view.Caption) || view.Filters.Count == 0)
                errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' has a view without a caption or without filters.", page.Name));
            foreach (var filter in view.Filters.Where(f => page.Table.FindField(f.Property) is null))
                errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"View '{view.Caption}' of page '{page.ClrType.Name}' filters '{filter.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
            ValidateFilters($"View '{view.Caption}' of page '{page.ClrType.Name}'", page.Table, view.Filters, errors, page.Name);
        }
        if (page.Layout.Views.GroupBy(v => v.Caption, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } repeated)
            errors.Add(new(MetadataErrorCodes.InvalidFilter, $"Page '{page.ClrType.Name}' has two views called '{repeated.Key}'.", page.Name));
        foreach (var filter in page.Layout.TableView.Where(f => page.Table.FindField(f.Property) is null))
            errors.Add(new(MetadataErrorCodes.PageWithoutTable, $"The SourceTableView of page '{page.ClrType.Name}' filters '{filter.Property.Name}', which is not a field of {page.Table.ClrType.Name}.", page.Name));
        ValidateFilters($"The SourceTableView of page '{page.ClrType.Name}'", page.Table, page.Layout.TableView, errors, page.Name);
    }

    /// <summary>
    /// A subpage must be an installed FactBox or ListPart page (only ListPart in the content area), and each
    /// link must join a field of its table with a field of the same type in the host table.
    /// </summary>
    /// <summary>
    /// An inline-insert list can only insert if the user can fill in the key: each field of
    /// <see cref="TableMetadata.KeyToFill"/> must be an editable column or come through the subpage link.
    /// </summary>
    private static void ValidateDelayedInsert(string pageName, TableMetadata table, PageLayout layout, IReadOnlyCollection<string>? linked, string where, List<MetadataError> errors)
    {
        foreach (var key in table.KeyToFill)
        {
            var editable = layout.Columns.Any(c => c.Property.Name == key.Property.Name && c.Property.DeclaringType!.IsAssignableFrom(table.ClrType) && !c.ReadOnly);
            if (!editable && linked?.Contains(key.Property.Name) != true)
                errors.Add(new(MetadataErrorCodes.InvalidDelayedInsert,
                    $"Page '{pageName}' has DelayedInsert but key field '{table.ClrType.Name}.{key.Property.Name}' is not an editable column{(linked is null ? "" : " nor linked to the host page")}, so a new line could never be inserted. Add the column or make the field [AutoIncrement].",
                    where));
        }
    }

    /// <summary>
    /// <c>OpensCard</c>: the card is an installed <c>CardPage</c> (not a setup page), the key is a field of the list's table
    /// with the type of the card's key (its single-field primary key or <c>SystemId</c>), and the list does not also declare
    /// its own card (<c>DF0111</c>).
    /// </summary>
    private static void ValidateOpensCard(PageMetadata page, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        if (page.Layout.OpensCard is not { } type) return;
        void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidOpensCard, $"Page '{page.ClrType.Name}' opens '{type.Name}' {message}.", page.Name));
        if (page.Kind is not (PageKind.List or PageKind.ListPart))
        {
            Error($"from a {page.Kind} page; only a list opens a card of another table");
            return;
        }
        if (page.Layout.CardPageType is not null)
        {
            Error("and also declares CardPage; a list opens one card");
            return;
        }
        if (!pages.TryGetValue(type, out var card) || card.Kind != PageKind.Card || card.Table.IsSetup)
        {
            Error("which is not an installed CardPage of a table with a key");
            return;
        }
        var key = page.Layout.OpensCardKey is { } property ? page.Table.FindField(property) : null;
        if (key is null || !key.IsStored && !key.IsCalculated)
        {
            Error($"by '{page.Layout.OpensCardKey?.Name}', which is not a field of {page.Table.ClrType.Name}");
            return;
        }
        var target = card.Table.BusinessKey.ToList();
        var targetType = target.Count == 1 ? target[0].ClrType : typeof(Guid);
        static Type Plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;
        if (target.Count > 1 || Plain(key.ClrType) != Plain(targetType))
            Error($"by '{key.Property.Name}' ({TypeName(key.ClrType)}), but {card.Table.ClrType.Name} is opened by {(target.Count > 1 ? "a key of " + target.Count + " fields" : TypeName(targetType))}");
    }

    private static void ValidateParts(PageMetadata page, Dictionary<Type, PageMetadata> pages, List<MetadataError> errors)
    {
        foreach (var part in page.Layout.Parts)
        {
            if (!pages.TryGetValue(part.PartPageType, out var partPage))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPagePart, $"Page '{page.ClrType.Name}' places '{part.PartPageType.Name}', which is not an installed page.", page.Name));
                continue;
            }
            // A FactBox or a ListPart fits anywhere (a FactBox in the content area too).
            if (partPage.Kind is not (PageKind.FactBox or PageKind.ListPart))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPagePart, $"Page '{page.ClrType.Name}' places '{partPage.ClrType.Name}' as a {(part.Area == PartArea.Content ? "part" : "FactBox")}, but it is a {partPage.Kind} page (only FactBoxPage and ListPartPage go there).", page.Name));
                continue;
            }
            // With FromPart, the host side of the link is the selected row of another subpage of the page.
            var host = page.Table;
            if (part.FromPart is { } fromName)
            {
                var source = page.Layout.Parts.FirstOrDefault(p => p.ElementName == fromName);
                var sourcePage = source is null ? null : pages.GetValueOrDefault(source.PartPageType);
                if (source is null || ReferenceEquals(source, part) || source.ElementName == part.ElementName || sourcePage is null || sourcePage.Kind != PageKind.ListPart)
                {
                    errors.Add(new(MetadataErrorCodes.InvalidFromPart, $"Page '{page.ClrType.Name}' makes '{part.ElementName}' follow '{fromName}', which is not another ListPart of the page.", page.Name));
                    continue;
                }
                host = sourcePage.Table;
            }
            foreach (var link in part.Links)
            {
                var partField = partPage.Table.Fields.FirstOrDefault(f => f.Property.Name == link.PartProperty.Name && f.Property.DeclaringType!.IsAssignableFrom(partPage.Table.ClrType));
                var hostField = host.Fields.FirstOrDefault(f => f.Property.Name == link.HostProperty.Name && f.Property.DeclaringType!.IsAssignableFrom(host.ClrType));
                var code = part.FromPart is null ? MetadataErrorCodes.InvalidPartLink : MetadataErrorCodes.InvalidFromPart;
                if (partField is null || !link.PartProperty.DeclaringType!.IsAssignableFrom(partPage.Table.ClrType))
                    errors.Add(new(MetadataErrorCodes.InvalidPartLink, $"Page '{page.ClrType.Name}' links '{partPage.ClrType.Name}' by '{link.PartProperty.DeclaringType?.Name}.{link.PartProperty.Name}', which is not a field of {partPage.Table.ClrType.Name}.", page.Name));
                else if (hostField is null || !link.HostProperty.DeclaringType!.IsAssignableFrom(host.ClrType))
                    errors.Add(new(code, $"Page '{page.ClrType.Name}' links '{partPage.ClrType.Name}' by '{link.HostProperty.Name}', which is not a field of {host.ClrType.Name}.", page.Name));
                else if ((Nullable.GetUnderlyingType(partField.ClrType) ?? partField.ClrType) != (Nullable.GetUnderlyingType(hostField.ClrType) ?? hostField.ClrType))
                    errors.Add(new(code, $"Page '{page.ClrType.Name}' links '{partPage.Table.ClrType.Name}.{partField.Property.Name}' ({partField.ClrType.Name}) with '{host.ClrType.Name}.{hostField.Property.Name}' ({hostField.ClrType.Name}): the fields must have the same type.", page.Name));
            }
            // An inline-insert subpage receives part of its key through the link (the lines' "Document No.").
            if (partPage.DelayedInsert)
                ValidateDelayedInsert(partPage.ClrType.Name, partPage.Table, partPage.Layout, [.. part.Links.Select(l => l.PartProperty.Name)], page.Name, errors);
        }
    }

    /// <summary>
    /// A list's totals (<c>Total()</c>, <c>ShowCount()</c>): only numeric columns of a list or list subpage,
    /// that are not page variables (DF0320).
    /// </summary>
    private static void ValidateTotals(PageMetadata page, List<MetadataError> errors)
    {
        void Error(string message) => errors.Add(new(MetadataErrorCodes.InvalidTotal, $"Page '{page.ClrType.Name}' {message}.", page.Name));
        var isList = page.Kind is PageKind.List or PageKind.ListPart or PageKind.Worksheet;
        if (page.Layout.ShowCount && !isList)
            Error($"asks for ShowCount, but it is a {page.Kind} page; the totals bar is only under a list");
        foreach (var field in page.Layout.Groups.SelectMany(g => g.Fields).Concat(page.Layout.FilterFields).Where(f => f.Total is not null))
            Error($"asks for a total on '{field.Property.Name}', which is not a list column");
        foreach (var column in page.Layout.Columns.Where(c => c.Total is not null))
        {
            if (!isList)
                Error($"asks for a total on '{column.Property.Name}', but it is a {page.Kind} page; totals are only under a list");
            else if (column.IsVariable)
                Error($"asks for a total on the page variable '{column.Property.Name}'; totals are calculated in SQL over table fields");
            else if (page.Table.FindField(column.Property) is { IsInMemory: true })
                errors.Add(new(MetadataErrorCodes.MemoryComputedInQuery,
                    $"Page '{page.ClrType.Name}' asks for a total on '{column.Property.Name}', a computed field calculated in memory; totals are calculated in SQL (use .Sql for this field).", page.Name));
            else if (!FieldControls.IsNumeric(FieldControls.Underlying(column.Property.PropertyType)))
                Error($"asks for a total on '{column.Property.Name}', which is not a number ({column.Property.PropertyType.Name})");
        }
    }

    /// <summary><c>Hidden()</c> and <c>Locked()</c> (DF0321): not both, and <c>Hidden()</c> never on the key or a required field.</summary>
    private static void ValidatePersonalization(PageMetadata page, List<MetadataError> errors)
    {
        var items = page.Layout.Columns.Concat(page.Layout.Groups.SelectMany(g => g.Fields));
        foreach (var item in items.Where(f => f.Hidden))
        {
            if (item.Locked)
                errors.Add(new(MetadataErrorCodes.InvalidPersonalization, $"Page '{page.ClrType.Name}' marks '{item.Property.Name}' both Hidden and Locked.", page.Name));
            else if (!item.IsVariable && page.Table.FindField(item.Property) is { } field && (field.IsKey || field.Property.IsDefined(typeof(System.ComponentModel.DataAnnotations.RequiredAttribute), true)))
                errors.Add(new(MetadataErrorCodes.InvalidPersonalization, $"Page '{page.ClrType.Name}' hides '{item.Property.Name}', which is {(field.IsKey ? "part of the key" : "required")} and always shown.", page.Name));
        }
    }

    /// <summary>A list's preview pane (<c>Preview(field)</c>): the field is a <c>[Media]</c> field of the page's table (DF0322).</summary>
    private static void ValidatePreview(PageMetadata page, List<MetadataError> errors)
    {
        if (page.Layout.Preview is not { } preview) return;
        if (page.IsPublic)
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' is public and shows a file preview; public pages show no files.", page.Name));
        if (preview.Field is { } property && page.Table.FindField(property) is not { IsMedia: true })
            errors.Add(new(MetadataErrorCodes.InvalidPreview, $"Page '{page.ClrType.Name}' previews '{property.Name}', which is not a [Media] field of {page.Table.Name}.", page.Name));
    }

    /// <summary>
    /// A public page (no session) is a sign-up form or a read-only list, nothing else: no actions,
    /// subpages, FactBoxes or attachments, and a list without a card or editing (DF0088).
    /// </summary>
    /// <summary>An embeddable page (<c>PageAccess.Embedded</c>) is a single-record card or a diagram (DF0326).</summary>
    private static void ValidateEmbedded(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.IsEmbeddable) return;
        if (page.Kind is not (PageKind.Card or PageKind.Diagram))
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' is a {page.Kind} page; only a CardPage (one record) or a DiagramPage can be embedded.", page.Name));
        else if (page.Table.IsSetup)
            errors.Add(new(MetadataErrorCodes.InvalidEmbeddedPage, $"Embedded page '{page.ClrType.Name}' shows a setup table.", page.Name));
    }

    /// <summary>
    /// The change log FactBox (<c>ChangeLog()</c>) is only allowed on a list or card of a table that is
    /// logged: not virtual, not a table extension, and without <c>[NoChangeLog]</c> (DF0280).
    /// </summary>
    private static void ValidateChangeLog(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.Layout.ChangeLog) return;
        if (page.Table.IsVirtual || page.Table.IsExtension || page.Table.NoChangeLog)
            errors.Add(new(MetadataErrorCodes.InvalidChangeLogPart,
                $"Page '{page.ClrType.Name}' shows the change log of {page.Table.ClrType.Name}, which is {(page.Table.IsVirtual ? "a virtual table" : page.Table.IsExtension ? "a table extension" : "marked [NoChangeLog]")}; it has no change log.",
                page.Name));
        else if (page.Kind is not (PageKind.List or PageKind.Card))
            errors.Add(new(MetadataErrorCodes.InvalidChangeLogPart, $"Page '{page.ClrType.Name}' is a {page.Kind} page; only lists and cards show the change log FactBox.", page.Name));
    }

    private static void ValidatePublic(PageMetadata page, List<MetadataError> errors)
    {
        if (!page.IsPublic) return;
        void Error(string reason) => errors.Add(new(MetadataErrorCodes.InvalidPublicPage, $"Public page '{page.ClrType.Name}' {reason}.", page.Name));
        if (page.Kind is not (PageKind.Card or PageKind.List))
            Error($"is a {page.Kind} page; only a CardPage (a form to add a record) or a ListPage (read-only) can be public");
        if (page.Table.IsSetup)
            Error("shows a setup table");
        if (page.Actions.Count > 0)
            Error($"has actions ({string.Join(", ", page.Actions.Select(a => a.Name))})");
        if (page.Layout.Parts.Count > 0)
            Error("has subpages or FactBoxes");
        if (page.Layout.Attachments)
            Error("shows attachments");
        if (page.Layout.ChangeLog)
            Error("shows the change log");
        if (page.Kind == PageKind.List && (page.Layout.CardPageType is not null || page.Layout.EditableWhen is not null || page.DelayedInsert))
            Error("opens a card or edits rows; a public list is read-only");
    }
}
