using System.Reflection;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>
/// La disposición de una página como árbol de elementos con nombre (25/11/2026): cómo se funden en él las extensiones de
/// página (los atajos de siempre y las anclas <c>AddAfter</c>/<c>AddBefore</c>/<c>AddFirst</c>/<c>AddLast</c>/<c>Modify</c>) y
/// qué reglas comprueba (<c>DF0022</c>–<c>DF0026</c>).
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>Un elemento del árbol mientras se funde: los contenedores tienen hijos y los grupos, campos.</summary>
    private sealed class ElementNode
    {
        public required PageElement Element { get; set; }
        public List<ElementNode>? Children { get; init; }
        public List<PageFieldLayout>? Fields { get; init; }
        /// <summary>Una zona (Content, Start o End): raíz del árbol, sin elemento propio que reconstruir.</summary>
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

    /// <summary>Las tres zonas de una página, mutables, con las búsquedas por nombre que usan las anclas.</summary>
    private sealed class ElementTree(PageLayout layout)
    {
        public ElementNode Content { get; } = ElementNode.Zone(PageZones.Content, layout.Content);
        public ElementNode Start { get; } = ElementNode.Zone(PageZones.Start, layout.Start);
        public ElementNode End { get; } = ElementNode.Zone(PageZones.End, layout.End);

        private IEnumerable<ElementNode> Zones => [Content, Start, End];

        /// <summary>El elemento con ese nombre y el contenedor donde está; null si no hay.</summary>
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

        /// <summary>El grupo que contiene un campo con ese nombre (el primero, si se repite) y su posición; null si no hay.</summary>
        public (ElementNode Group, int Index)? FindField(Func<PageFieldLayout, bool> match)
        {
            foreach (var group in Groups())
            {
                var index = group.Fields!.FindIndex(f => match(f));
                if (index >= 0) return (group, index);
            }
            return null;
        }

        public ElementNode? Zone(string name) => name switch
        {
            PageZones.Content => Content,
            PageZones.Start => Start,
            PageZones.End => End,
            _ => null,
        };

        /// <summary>Todos los grupos del contenido, en orden.</summary>
        public IEnumerable<ElementNode> Groups() => Descendants(Content).Where(n => n.Fields is not null);

        public static IEnumerable<ElementNode> Descendants(ElementNode node)
        {
            foreach (var child in node.Children ?? [])
            {
                yield return child;
                foreach (var inner in Descendants(child)) yield return inner;
            }
        }

        /// <summary>Detrás del último grupo del primer nivel del contenido, o al final si no hay grupos (donde iban siempre).</summary>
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
        });
    }

    /// <summary>
    /// Funde en el árbol lo que añade una extensión: campos (junto a otro, en un grupo o en el último), grupos (detrás del
    /// último grupo), subpáginas y FactBoxes (al final de su zona), elementos con ancla y, por último, los <c>Modify</c>.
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
                target = tree.Groups().LastOrDefault()?.Fields;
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
        foreach (var change in added.Modifications)
            Modify(type, page, tree, change, errors);

        return tree.ApplyTo(layout);
    }

    private static void PlaceElements(Type type, PageMetadata page, ElementTree tree, PlacedElements placed, Func<PropertyInfo, string, bool> known, List<MetadataError> errors)
    {
        // Los campos de lo que se añade (sueltos o en grupos) tienen que ser de la tabla o de sus extensiones.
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
            if (container.Fields is not null)
            {
                InsertFields(type, page, container.Fields, placed.Position == ElementPosition.First ? 0 : container.Fields.Count, placed, errors);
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
        // Junto a un campo: solo campos, en su grupo.
        if (tree.FindField(f => f.ElementName == placed.Anchor) is { } field)
        {
            InsertFields(type, page, field.Group.Fields!, placed.Position == ElementPosition.After ? field.Index + 1 : field.Index, placed, errors);
            return;
        }
        errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' adds elements {where}, which {page.ClrType.Name} does not have.", type.FullName));
    }

    private static void InsertElements(Type type, ElementNode container, int index, PlacedElements placed, List<MetadataError> errors)
    {
        foreach (var element in placed.Elements)
        {
            // En unas pestañas solo van pestañas; una pestaña suelta, solo en unas pestañas.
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
                errors.Add(new(MetadataErrorCodes.InvalidPageExtension, $"'{type.Name}' adds '{field.Field.Property.Name}', which the group already shows.", type.FullName));
                continue;
            }
            fields.Insert(index++, field.Field);
        }
    }

    private static void Modify(Type type, PageMetadata page, ElementTree tree, ElementModification change, List<MetadataError> errors)
    {
        if (change.Span is { } span and (< 1 or > 12))
            errors.Add(new(MetadataErrorCodes.InvalidElementSpan, $"'{type.Name}' gives '{change.Name}' a span of {span}; it must be 1 to 12.", type.FullName));
        if (tree.Find(change.Name) is { } found)
        {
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
        if (tree.FindField(f => f.ElementName == change.Name) is { } field)
        {
            var fields = field.Group.Fields!;
            var layout = fields[field.Index];
            if (change.Caption is { } caption) layout = layout with { Caption = caption };
            if (change.Visible is { } visible) layout = layout with { VisibleWhen = visible ? null : _ => false };
            fields[field.Index] = layout;
            return;
        }
        errors.Add(new(MetadataErrorCodes.UnknownElementAnchor, $"'{type.Name}' modifies '{change.Name}', which {page.ClrType.Name} does not have.", type.FullName));
    }

    /// <summary>
    /// Las reglas del árbol de una página ya fundida con sus extensiones: nombres únicos (<c>DF0022</c>), cada elemento en
    /// un sitio que lo admite (<c>DF0024</c>) y <c>Span</c> solo dentro de una fila y de 1 a 12 (<c>DF0025</c>).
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
