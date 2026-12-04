using DotFoundry.UI.Shared;

namespace DotFoundry.Tests;

/// <summary>Las secciones de la barra de acciones: separador solo entre dos secciones visibles, nunca delante de la primera.</summary>
public class ActionBarTests
{
    private static readonly object Filters = new(), New = new(), Selection = new(), Promoted = new(), Menus = new(), Back = new();

    [Fact]
    public void The_first_visible_section_has_no_separator_and_the_rest_have_one()
    {
        var sections = new ActionBarSections();
        sections.Add(Filters, visible: true);
        sections.Add(New, visible: true);
        sections.Add(Selection, visible: true);

        Assert.False(sections.NeedsSeparator(Filters));
        Assert.True(sections.NeedsSeparator(New));
        Assert.True(sections.NeedsSeparator(Selection));
        Assert.Equal(3, sections.VisibleCount);
    }

    [Fact]
    public void Hidden_sections_neither_show_a_separator_nor_count_for_the_ones_after_them()
    {
        // Un lector sin permiso de insertar ni borrar, en una subpágina sin panel de filtros: solo quedan las acciones.
        var sections = new ActionBarSections();
        sections.Add(Filters, visible: false);
        sections.Add(New, visible: false);
        sections.Add(Selection, visible: false);
        sections.Add(Promoted, visible: true);
        sections.Add(Menus, visible: true);

        Assert.False(sections.NeedsSeparator(Filters));
        Assert.False(sections.NeedsSeparator(New));
        Assert.False(sections.NeedsSeparator(Promoted));
        Assert.True(sections.NeedsSeparator(Menus));
        Assert.Equal(2, sections.VisibleCount);
    }

    [Fact]
    public void Changing_visibility_moves_the_first_separator()
    {
        var sections = new ActionBarSections();
        sections.Add(New, visible: true);
        sections.Add(Promoted, visible: true);
        Assert.True(sections.NeedsSeparator(Promoted));

        // Sin permiso de insertar, las promocionadas pasan a ser la primera sección.
        Assert.True(sections.Set(New, visible: false));
        Assert.False(sections.NeedsSeparator(Promoted));

        // Volver a poner lo mismo no es un cambio; recuperar la visibilidad sí.
        Assert.False(sections.Set(New, visible: false));
        Assert.True(sections.Set(New, visible: true));
        Assert.True(sections.NeedsSeparator(Promoted));
    }

    [Fact]
    public void A_child_component_registered_late_takes_its_declared_position()
    {
        // La ficha registra Save, Delete y Back antes de que PageActions (asíncrono) registre sus dos secciones.
        var sections = new ActionBarSections();
        sections.Add(New, visible: false, position: 10);
        sections.Add(Selection, visible: false, position: 20);
        sections.Add(Back, visible: true, position: 50);
        sections.Add(Promoted, visible: true, position: 40);
        sections.Add(Menus, visible: true, position: 41);

        Assert.False(sections.NeedsSeparator(Promoted));
        Assert.True(sections.NeedsSeparator(Menus));
        Assert.True(sections.NeedsSeparator(Back));

        // Cambiar la posición reordena; a igual posición manda el orden de registro.
        Assert.True(sections.Set(Back, visible: true, position: 5));
        Assert.False(sections.NeedsSeparator(Back));
        Assert.True(sections.NeedsSeparator(Promoted));
        sections.Add(Filters, visible: true, position: 5);
        Assert.True(sections.NeedsSeparator(Filters));
    }

    [Fact]
    public void Sections_keep_their_declaration_order_and_can_be_removed()
    {
        var sections = new ActionBarSections();
        sections.Add(Promoted, visible: false);
        sections.Add(Back, visible: true);
        Assert.False(sections.NeedsSeparator(Back));

        // Una sección no registrada se registra al fijarle la visibilidad, al final del orden.
        Assert.True(sections.Set(Menus, visible: true));
        Assert.True(sections.NeedsSeparator(Menus));

        // Al quitar la que iba delante, la siguiente deja de llevar separador.
        Assert.True(sections.Remove(Back));
        Assert.False(sections.Remove(Back));
        Assert.False(sections.NeedsSeparator(Menus));
        Assert.False(sections.NeedsSeparator(Promoted));
        Assert.Equal(1, sections.VisibleCount);
    }
}
