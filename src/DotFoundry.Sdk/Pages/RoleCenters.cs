namespace DotFoundry.Pages;

/// <summary>
/// Página de inicio de un perfil: una rejilla de widgets (indicadores, listas,
/// gráficos y enlaces) que la extensión declara con una disposición por defecto y que cada usuario puede cambiar a su
/// gusto. Se identifica por su nombre completo de tipo; no hay ids numéricos. Un <see cref="ProfileAttribute"/> sobre la
/// clase crea su perfil al arrancar.
/// </summary>
public abstract class RoleCenter
{
    protected abstract void Build(RoleCenterBuilder roleCenter);

    /// <summary>Ejecuta <c>Build</c> y devuelve la disposición por defecto; la llama el compilador de metadatos.</summary>
    public RoleCenterLayout BuildLayout()
    {
        var builder = new RoleCenterBuilder();
        Build(builder);
        return builder.ToLayout();
    }
}

/// <summary>
/// Perfil: un código, un nombre y el Role Center que abre. Cada usuario tiene un perfil asignado
/// (si no, el perfil por defecto). Las filas se crean en <c>dotfoundry.profile</c> la primera vez que se ve la extensión; después
/// el administrador las edita desde la lista de perfiles y no se sobrescriben.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProfileAttribute(string code) : Attribute
{
    /// <summary>Código del perfil (<c>SALES MANAGER</c>), único en el tenant.</summary>
    public string Code { get; } = code;

    /// <summary>Nombre visible; por defecto el caption del Role Center.</summary>
    public string? Caption { get; init; }

    /// <summary>Perfil de los usuarios sin perfil asignado. Si varios lo piden, gana el primero en crearse.</summary>
    public bool IsDefault { get; init; }
}

public sealed class RoleCenterBuilder
{
    private readonly List<WidgetPlacementBuilder> _widgets = [];

    internal RoleCenterBuilder() { }

    /// <summary>Añade un widget. Sin <see cref="WidgetPlacementBuilder.At"/> se coloca a continuación del anterior, de izquierda a derecha.</summary>
    public WidgetPlacementBuilder Widget<TWidget>() where TWidget : Widget
    {
        var placement = new WidgetPlacementBuilder(typeof(TWidget));
        _widgets.Add(placement);
        return placement;
    }

    internal RoleCenterLayout ToLayout() => new(_widgets.Select(w => w.ToPlacement()).ToList());
}

/// <summary>Posición y tamaño de un widget en la rejilla de 12 columnas; cada método devuelve el mismo objeto para encadenar.</summary>
public sealed class WidgetPlacementBuilder
{
    internal WidgetPlacementBuilder(Type widgetType) => WidgetType = widgetType;

    internal Type WidgetType { get; }
    internal int? Column { get; private set; }
    internal int? Row { get; private set; }
    internal int? ColumnSpan { get; private set; }
    internal int? RowSpan { get; private set; }

    /// <summary>Columna (1 a 12) y fila (desde 1) donde empieza; sin ella se coloca a continuación del widget anterior.</summary>
    public WidgetPlacementBuilder At(int column, int row)
    {
        Column = Math.Clamp(column, 1, RoleCenterDefaults.Columns);
        Row = Math.Max(1, row);
        return this;
    }

    /// <summary>Ancho en columnas (1 a 12) y alto en filas; sin él, el tamaño por defecto de su tipo de widget.</summary>
    public WidgetPlacementBuilder Size(int columns, int rows)
    {
        ColumnSpan = Math.Clamp(columns, 1, RoleCenterDefaults.Columns);
        RowSpan = Math.Max(1, rows);
        return this;
    }

    internal WidgetPlacement ToPlacement() => new(WidgetType, Column, Row, ColumnSpan, RowSpan);
}

/// <summary>Un widget en la disposición por defecto; lo que falte lo completa el compilador de metadatos con los tamaños del widget.</summary>
public sealed record WidgetPlacement(Type WidgetType, int? Column, int? Row, int? ColumnSpan, int? RowSpan);

/// <summary>Resultado inmutable de <c>Build</c>: los widgets del Role Center en el orden declarado.</summary>
public sealed record RoleCenterLayout(IReadOnlyList<WidgetPlacement> Widgets);

public static class RoleCenterDefaults
{
    /// <summary>Columnas de la rejilla (en pantallas medianas y pequeñas la UI las reduce).</summary>
    public const int Columns = 12;

    /// <summary>Alto de una fila de la rejilla en píxeles.</summary>
    public const int RowHeight = 40;

    /// <summary>Separación entre widgets en píxeles.</summary>
    public const int Gap = 12;
}
