using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>
/// A page layout as a tree of named elements: how page extensions merge into it
/// (the usual shortcuts, the <c>AddAfter</c>/<c>AddBefore</c>/<c>AddFirst</c>/<c>AddLast</c> anchors, <c>Move</c> and
/// <c>Modify</c>) and which rules it checks (<c>DF0022</c>–<c>DF0028</c>).
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>A tree element during merging: containers have children and groups have fields.</summary>
    private sealed class ElementNode
    {
        public required PageElement Element { get; set; }
        public List<ElementNode>? Children { get; init; }
        public List<PageFieldLayout>? Fields { get; init; }
        /// <summary>An area (Content, Start or End): tree root, with no element of its own to rebuild.</summary>
        public bool IsZone { get; init; }
        public string Name => Element.Name;

        public static ElementNode From(PageElement element) => element switch
        {
            GroupElement group => new() { Element = element, Fields = [.. group.Group.Fields] },
            _ when PageLayoutTree.Children(element) is { } children => new() { Element = element, Children = [.. children.Select(From)] },
            _ => new() { Element = element },
        };

        public static ElementNode Zone(string name, IReadOnlyList<PageElement> elements) =>
            new() { Element = new RowElement(name, []), Children = [.. elements.Select(From)], IsZone = true };

        public PageElement Build() => Element switch
        {
            GroupElement group => group with { Group = group.Group with { Fields = [.. Fields!] } },
            _ when Children is not null => PageLayoutTree.WithChildren(Element, [.. Children.Select(c => c.Build())]),
            _ => Element,
        };
    }

    /// <summary>The three areas of a page, mutable, with the lookups by name that anchors use.</summary>
    private sealed class ElementTree(PageLayout layout)
    {
        public ElementNode Content { get; } = ElementNode.Zone(PageZones.Content, layout.Content);
        public ElementNode Start { get; } = ElementNode.Zone(PageZones.Start, layout.Start);
        public ElementNode End { get; } = ElementNode.Zone(PageZones.End, layout.End);

        /// <summary>The list's columns, which live outside the tree but are anchors like the fields of a group.</summary>
        public List<PageFieldLayout> Columns { get; } = [.. layout.Columns];

        private IEnumerable<ElementNode> Zones => [Content, Start, End];

        /// <summary>The element with that name and its container; null if none.</summary>
        public (ElementNode Parent, ElementNode Node)? Find(string name)
        {
            foreach (var zone in Zones)
                if (Find(zone, name) is { } found) return found;
            return null;
        }

        private static (ElementNode, ElementNode)? Find(ElementNode parent, string name)
        {
            foreach (var child in parent.Children ?? [])
            {
                if (child.Name == name) return (parent, child);
                if (Find(child, name) is { } found) return found;
            }
            return null;
        }

        /// <summary>The group containing a field with that name (the first, if repeated) and its position; null if none.</summary>
        public (ElementNode Group, int Index)? FindField(Func<PageFieldLayout, bool> match)
        {
            foreach (var group in Groups())
            {
                var index = group.Fields!.FindIndex(f => match(f));
                if (index >= 0) return (group, index);
            }
            return null;
        }

        /// <summary>
        /// The field or column an extension refers to (by property, or by name) with the list that holds it: a group's
        /// fields or the columns. Groups are searched first.
        /// </summary>
        public (List<PageFieldLayout> Fields, int Index, bool IsColumn)? Locate(ElementRef target)
        {
            if (FindField(f => Matches(target, f)) is { } field) return (field.Group.Fields!, field.Index, false);
            var column = Columns.FindIndex(f => Matches(target, f));
            return column >= 0 ? (Columns, column, true) : null;
        }

        /// <summary>The fields a container holds: a group's, or the columns for the list's table; null for anything else.</summary>
        public (List<PageFieldLayout> Fields, bool IsColumn)? FieldsOf(ElementNode container) => container switch
        {
            { Fields: { } fields } => (fields, false),
            { Element: RepeaterElement } => (Columns, true),
            _ => null,
        };

        public ElementNode? Zone(string name) => name switch
        {
            PageZones.Content => Content,
            PageZones.Start => Start,
            PageZones.End => End,
            _ => null,
        };

        /// <summary>All content groups, in order.</summary>
        public IEnumerable<ElementNode> Groups() => Descendants(Content).Where(n => n.Fields is not null);

        public static IEnumerable<ElementNode> Descendants(ElementNode node)
        {
            foreach (var child in node.Children ?? [])
            {
                yield return child;
                foreach (var inner in Descendants(child)) yield return inner;
            }
        }

        /// <summary>After the last top-level content group, or at the end if there are no groups (the default position).</summary>
        public void AddGroupAfterLast(ElementNode group)
        {
            var last = Content.Children!.FindLastIndex(n => n.Element is GroupElement);
            Content.Children.Insert(last + 1, group);
        }

        public PageLayout ApplyTo(PageLayout layout) => PageLayoutTree.Normalize(layout with
        {
            Content = [.. Content.Children!.Select(c => c.Build())],
            Start = [.. Start.Children!.Select(c => c.Build())],
            End = [.. End.Children!.Select(c => c.Build())],
            Columns = [.. Columns],
        });
    }

    /// <summary>
    /// Merges what an extension adds into the tree: fields (next to another field, in a group or in the last one), groups
    /// (after the last group), subpages and FactBoxes (at the end of their area), anchored elements and, finally, <c>Modify</c>.
    /// </summary>
    private static PageLayout ExtendElements(Type type, PageMetadata page, PageLayout layout, PageExtensionLayout added, Func<PropertyInfo, string, bool> known, List<MetadataError> errors)
    {
        var tree = new ElementTree(layout);

        foreach (var placed in added.Fields)
        {
            if (!known(placed.Field.Property, "adds field")) continue;
            if (page.Kind is not (PageKind.Card or PageKind.FactBox or PageKind.List))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds a field to {page.ClrType.Name}, which is not a card or a FactBox; use AddColumn.", type.FullName));
                continue;
            }
            var anchor = placed.After ?? placed.Before;
            List<PageFieldLayout>? target = null;
            if (anchor is not null)
                target = tree.FindField(f => SameProperty(f.Property, anchor))?.Group.Fields;
            else if (placed.Group is not null)
                target = tree.Groups().FirstOrDefault(g => ((GroupElement)g.Element).Group.Caption == placed.Group || g.Name == placed.Group)?.Fields;
            else
                target = placed.First ? tree.Groups().FirstOrDefault()?.Fields : tree.Groups().LastOrDefault()?.Fields;
            if (target is null)
            {
                if (anchor is not null)
                    errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' places '{placed.Field.Property.Name}' next to '{anchor.Name}', which {page.ClrType.Name} does not show.", type.FullName));
                else if (placed.Group is not null)
                    errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' places '{placed.Field.Property.Name}' in group '{placed.Group}', which {page.ClrType.Name} does not have.", type.FullName));
                else if (page.Kind == PageKind.List)
                    errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds a field to {page.ClrType.Name}, which has no group; use AddColumn.", type.FullName));
                else
                    tree.AddGroupAfterLast(ElementNode.From(new GroupElement(string.Empty, new PageGroupLayout(string.Empty, [placed.Field]))));
                continue;
            }
            Place(target, placed, type, errors);
        }
        foreach (var group in added.Groups)
        {
            if (page.Kind is not (PageKind.Card or PageKind.List))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds a group to {page.ClrType.Name}, which is not a card.", type.FullName));
                continue;
            }
            if (group.Fields.All(f => known(f.Property, "adds field")))
                tree.AddGroupAfterLast(ElementNode.From(new GroupElement(group.Caption, group)));
        }
        foreach (var part in added.Parts)
        {
            var zone = part.Area switch { PartArea.FactBox => tree.End, PartArea.Start => tree.Start, _ => tree.Content };
            zone.Children!.Add(ElementNode.From(new PartElement(part.ElementName, part) { ExplicitName = part.Name is not null }));
        }

        foreach (var placed in added.Placed)
            PlaceElements(type, page, tree, placed, known, errors);
        var moved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var move in added.Moves)
            Move(type, page, tree, move, moved, errors);
        foreach (var change in added.Modifications)
            Modify(type, page, tree, change, errors);

        return tree.ApplyTo(layout);
    }

    private static void PlaceElements(Type type, PageMetadata page, ElementTree tree, PlacedElements placed, Func<PropertyInfo, string, bool> known, List<MetadataError> errors)
    {
        // Added fields (loose or in groups) must belong to the table or its extensions.
        var fields = PageLayoutTree.Flatten(placed.Elements).SelectMany(e => e switch
        {
            FieldElement field => [field.Field],
            GroupElement group => group.Group.Fields,
            _ => [],
        });
        if (!fields.All(f => known(f.Property, "adds field"))) return;

        var where = $"{placed.Position} '{placed.Anchor}'";
        if (placed.Position is ElementPosition.First or ElementPosition.Last)
        {
            var container = tree.Zone(placed.Anchor) ?? tree.Find(placed.Anchor)?.Node;
            if (container is null)
            {
                errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' adds elements {where}, which {page.ClrType.Name} does not have.", type.FullName));
                return;
            }
            if (tree.FieldsOf(container) is { } holder)
            {
                InsertFields(type, page, holder.Fields, placed.Position == ElementPosition.First ? 0 : holder.Fields.Count, placed, errors);
                return;
            }
            if (container.Children is null)
            {
                errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' adds elements {where}, which is not a container (a zone, a row, tabs, a tab or a group).", type.FullName));
                return;
            }
            InsertElements(type, container, placed.Position == ElementPosition.First ? 0 : container.Children.Count, placed, errors);
            return;
        }

        if (tree.Find(placed.Anchor) is { } found)
        {
            var index = found.Parent.Children!.IndexOf(found.Node);
            InsertElements(type, found.Parent, placed.Position == ElementPosition.After ? index + 1 : index, placed, errors);
            return;
        }
        // Next to a field or a column: only fields, in its group or among the columns.
        if (tree.Locate(new ElementRef(placed.Anchor, null)) is { } field)
        {
            InsertFields(type, page, field.Fields, placed.Position == ElementPosition.After ? field.Index + 1 : field.Index, placed, errors);
            return;
        }
        errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' adds elements {where}, which {page.ClrType.Name} does not have.", type.FullName));
    }

    private static void InsertElements(Type type, ElementNode container, int index, PlacedElements placed, List<MetadataError> errors)
    {
        foreach (var element in placed.Elements)
        {
            // Tabs only contain tabs; a loose tab only goes inside tabs.
            if ((container.Element is TabsElement && !container.IsZone) != element is TabElement)
            {
                errors.Add(new(MetadataErrorCodes.ElementNotAllowed, element is TabElement
                    ? $"'{type.Name}' adds tab '{element.Name}' {placed.Position} '{placed.Anchor}', which is not in tabs."
                    : $"'{type.Name}' adds '{element.Name}' {placed.Position} '{placed.Anchor}', inside tabs: only tabs go there.", type.FullName));
                continue;
            }
            container.Children!.Insert(index++, ElementNode.From(element));
        }
    }

    private static void InsertFields(Type type, PageMetadata page, List<PageFieldLayout> fields, int index, PlacedElements placed, List<MetadataError> errors)
    {
        foreach (var element in placed.Elements)
        {
            if (element is not FieldElement field)
            {
                errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' adds '{element.Name}' {placed.Position} '{placed.Anchor}', inside a group of {page.ClrType.Name}: only fields go there.", type.FullName));
                continue;
            }
            if (fields.Any(f => SameProperty(f.Property, field.Field.Property)))
            {
                errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds '{field.Field.Property.Name}', which {page.ClrType.Name} already shows there.", type.FullName));
                continue;
            }
            fields.Insert(index++, field.Field);
        }
    }

    private static void Modify(Type type, PageMetadata page, ElementTree tree, ElementModification change, List<MetadataError> errors)
    {
        var target = change.Target;
        if (change.Span is { } span and (< 1 or > 12))
            errors.Add(new(MetadataErrorCodes.InvalidElementSpan, $"'{type.Name}' gives '{target}' a span of {span}; it must be 1 to 12.", type.FullName));
        if (change.Field is null && tree.Find(change.Name) is { } found)
        {
            if (change.ReadOnly is not null || change.Importance is not null || change.Width is not null || change.Help is not null || change.ToolTip is not null)
                errors.Add(new(MetadataErrorCodes.InvalidElementModification, $"'{type.Name}' sets ReadOnly, Importance, Width, Help or ToolTip on '{change.Name}', which is not a field.", type.FullName));
            var node = found.Node;
            var element = node.Element;
            if (change.Caption is { } caption)
            {
                element = element switch
                {
                    GroupElement group => group with { Group = group.Group with { Caption = caption } },
                    PartElement part => part with { Part = part.Part with { Caption = caption } },
                    TabElement tab => tab with { Caption = caption },
                    _ => element,
                };
            }
            if (change.Collapsed is { } collapsed && element is GroupElement folded)
                element = folded with { Group = folded.Group with { Collapsed = collapsed } };
            if (change.Visible is { } visible) element = element with { Hidden = !visible };
            if (change.Span is { } columns) element = element with { Span = columns };
            node.Element = element;
            return;
        }
        if (tree.Locate(target) is { } field)
        {
            var layout = field.Fields[field.Index];
            if (change.Caption is { } caption) layout = layout with { Caption = caption };
            if (change.Visible is { } visible)
                layout = field.IsColumn ? layout with { HiddenByExtension = !visible } : layout with { VisibleWhen = visible ? null : _ => false };
            if (change.ReadOnly is { } readOnly) layout = layout with { ReadOnly = readOnly };
            if (change.Importance is { } importance) layout = layout with { Importance = importance };
            if (change.Width is { } width) layout = layout with { Width = width };
            if (change.Help is { } help) layout = layout with { Help = help };
            if (change.ToolTip is { } toolTip) layout = layout with { ToolTip = toolTip };
            field.Fields[field.Index] = layout;
            return;
        }
        errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' modifies '{target}', which {page.ClrType.Name} does not have.", type.FullName));
    }

    /// <summary>
    /// Moves an element already in the tree, or a field or column, to its new place. An element goes next to another
    /// element or into a container; a field next to another field or into a group; a column next to another column or
    /// to the start or end of the list's table.
    /// </summary>
    private static void Move(Type type, PageMetadata page, ElementTree tree, ElementMove move, HashSet<string> moved, List<MetadataError> errors)
    {
        var what = move.Element.ToString();
        if (move.Anchor is not { } anchor)
        {
            errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' without saying where: call After, Before, First or Last.", type.FullName));
            return;
        }
        var where = $"{move.Position} '{anchor}'";
        if (!moved.Add(what))
        {
            errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' twice.", type.FullName));
            return;
        }
        if (move.Element == anchor)
        {
            errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' {where}, which is itself.", type.FullName));
            return;
        }
        var container = move.Position is ElementPosition.First or ElementPosition.Last && anchor.Name is { } name
            ? tree.Zone(name) ?? tree.Find(name)?.Node
            : null;

        if (move.Element.Name is { } elementName && tree.Find(elementName) is { } found)
        {
            var node = found.Node;
            ElementNode target;
            int index;
            if (move.Position is ElementPosition.First or ElementPosition.Last)
            {
                if (container is null)
                {
                    errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' moves '{what}' {where}, which {page.ClrType.Name} does not have.", type.FullName));
                    return;
                }
                if (container.Children is null)
                {
                    errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' moves '{what}' {where}, which is not a container of elements (a zone, a row, tabs or a tab).", type.FullName));
                    return;
                }
                if (container == node || ElementTree.Descendants(node).Contains(container))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' {where}, which is inside it.", type.FullName));
                    return;
                }
                found.Parent.Children!.Remove(node);
                target = container;
                index = move.Position == ElementPosition.First ? 0 : container.Children.Count;
            }
            else
            {
                if ((anchor.Name is { } anchorName ? tree.Find(anchorName) : null) is not { } next)
                {
                    errors.Add(tree.Locate(anchor) is null
                        ? new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' moves '{what}' {where}, which {page.ClrType.Name} does not have.", type.FullName)
                        : new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' moves '{what}' {where}, a field: only fields go next to a field.", type.FullName));
                    return;
                }
                if (ElementTree.Descendants(node).Contains(next.Node))
                {
                    errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' {where}, which is inside it.", type.FullName));
                    return;
                }
                found.Parent.Children!.Remove(node);
                target = next.Parent;
                index = target.Children!.IndexOf(next.Node) + (move.Position == ElementPosition.After ? 1 : 0);
            }
            if ((target.Element is TabsElement && !target.IsZone) != node.Element is TabElement)
            {
                errors.Add(new(MetadataErrorCodes.ElementNotAllowed, node.Element is TabElement
                    ? $"'{type.Name}' moves tab '{what}' {where}, which is not in tabs."
                    : $"'{type.Name}' moves '{what}' {where}, inside tabs: only tabs go there.", type.FullName));
                return;
            }
            target.Children!.Insert(index, node);
            return;
        }

        if (tree.Locate(move.Element) is not { } source)
        {
            errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' moves '{what}', which {page.ClrType.Name} does not have.", type.FullName));
            return;
        }
        var layout = source.Fields[source.Index];
        if (Matches(anchor, layout))
        {
            errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' {where}, which is itself.", type.FullName));
            return;
        }
        List<PageFieldLayout> fields;
        bool isColumn;
        int at;
        source.Fields.RemoveAt(source.Index);
        if (move.Position is ElementPosition.First or ElementPosition.Last)
        {
            if (container is null)
            {
                source.Fields.Insert(source.Index, layout);
                errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' moves '{what}' {where}, which {page.ClrType.Name} does not have.", type.FullName));
                return;
            }
            if (tree.FieldsOf(container) is not { } holder)
            {
                source.Fields.Insert(source.Index, layout);
                errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' moves field '{what}' {where}: a field goes inside a group, and a column in the list's table.", type.FullName));
                return;
            }
            (fields, isColumn) = holder;
            at = move.Position == ElementPosition.First ? 0 : fields.Count;
        }
        else
        {
            if (tree.Locate(anchor) is not { } next)
            {
                source.Fields.Insert(source.Index, layout);
                errors.Add(anchor.Name is { } anchorName && tree.Find(anchorName) is not null
                    ? new(MetadataErrorCodes.ElementNotAllowed, $"'{type.Name}' moves field '{what}' {where}, which is not a field: a field goes inside a group.", type.FullName)
                    : new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' moves '{what}' {where}, which {page.ClrType.Name} does not have.", type.FullName));
                return;
            }
            (fields, isColumn) = (next.Fields, next.IsColumn);
            at = next.Index + (move.Position == ElementPosition.After ? 1 : 0);
        }
        if (isColumn != source.IsColumn)
        {
            source.Fields.Insert(source.Index, layout);
            errors.Add(new(MetadataErrorCodes.InvalidElementMove, $"'{type.Name}' moves '{what}' {where}: a column only moves among the list's columns, and a field among the groups.", type.FullName));
            return;
        }
        fields.Insert(at, layout);
    }

    /// <summary>Whether a reference (by property or by name) is that field or column.</summary>
    private static bool Matches(ElementRef target, PageFieldLayout field) =>
        target.Property is { } property ? SameProperty(field.Property, property) : field.ElementName == target.Name;

    /// <summary>Removes the list columns that an extension hid, once every extension has used them as anchors.</summary>
    private static PageLayout WithoutHiddenColumns(PageLayout layout) =>
        layout.Columns.Any(c => c.HiddenByExtension) ? layout with { Columns = [.. layout.Columns.Where(c => !c.HiddenByExtension)] } : layout;

    /// <summary>
    /// The tree rules of a page already merged with its extensions: unique names (<c>DF0022</c>), each element in
    /// a place that accepts it (<c>DF0024</c>) and <c>Span</c> only inside a row and from 1 to 12 (<c>DF0025</c>).
    /// </summary>
    private static void ValidateElements(PageMetadata page, List<MetadataError> errors)
    {
        var layout = page.Layout;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in PageLayoutTree.All(layout).Where(e => e is not FieldElement || e.ExplicitName)
                     .Concat(PageLayoutTree.All(layout).OfType<GroupElement>().SelectMany(g => g.Group.Fields).Where(f => f.Name is not null)
                         .Select(f => (PageElement)new FieldElement(f.Name!, f))))
        {
            if (PageZones.IsZone(element.Name))
                errors.Add(new(MetadataErrorCodes.DuplicateElementName, $"Page '{page.ClrType.Name}' has an element named '{element.Name}', which is the name of a zone.", page.Name));
            else if (element.Name.Length > 0 && !names.Add(element.Name))
                errors.Add(new(MetadataErrorCodes.DuplicateElementName, $"Page '{page.ClrType.Name}' has two elements named '{element.Name}'; give one another name with .Name(\"…\").", page.Name));
        }

        var isList = page.Kind is PageKind.List or PageKind.ListPart or PageKind.Worksheet;
        var repeaters = 0;
        void Check(IReadOnlyList<PageElement> elements, string zone, PageElement? parent)
        {
            foreach (var element in elements)
            {
                var place = parent is null ? zone : $"'{parent.Name}'";
                if (element is FieldElement)
                    errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' has field '{element.Name}' in {place}: a field goes inside a group.", page.Name));
                if (element is RepeaterElement)
                {
                    repeaters++;
                    if (!isList || zone != PageZones.Content || parent is not null)
                        errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' places the table '{element.Name}' in {place}: it only goes in the content of a list, not inside a row or tabs.", page.Name));
                }
                if (zone != PageZones.Content && element is not PartElement)
                    errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' places '{element.Name}' in the {zone} panel: the side panels only hold parts (FactBoxes and ListParts).", page.Name));
                if (page.Kind == PageKind.ListPart && zone == PageZones.Content && element is not RepeaterElement)
                    errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' is a ListPart and places '{element.Name}' in its content: a ListPart only shows its table.", page.Name));
                if (element.Span is < 1 or > 12)
                    errors.Add(new(MetadataErrorCodes.InvalidElementSpan, $"Page '{page.ClrType.Name}' gives '{element.Name}' a span of {element.Span}; it must be 1 to 12.", page.Name));
                else if (element.Span != 12 && parent is not RowElement)
                    errors.Add(new(MetadataErrorCodes.InvalidElementSpan, $"Page '{page.ClrType.Name}' gives '{element.Name}' a span of {element.Span}, but it is not inside a row.", page.Name));
                if (parent is TabsElement != element is TabElement)
                    errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' places '{element.Name}' in {place}: tabs only hold tabs, and a tab only goes in tabs.", page.Name));
                if (PageLayoutTree.Children(element) is { } children) Check(children, zone, element);
            }
        }
        Check(layout.Content, PageZones.Content, null);
        Check(layout.Start, PageZones.Start, null);
        Check(layout.End, PageZones.End, null);
        if (repeaters > 1)
            errors.Add(new(MetadataErrorCodes.ElementNotAllowed, $"Page '{page.ClrType.Name}' has {repeaters} tables; a list has one.", page.Name));
    }
}
