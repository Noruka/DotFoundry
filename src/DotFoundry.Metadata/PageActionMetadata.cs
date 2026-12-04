using System.Reflection;
using DotFoundry.Globalization;
using DotFoundry.Pages;

namespace DotFoundry.Metadata;

/// <summary>
/// Una acción de una página, ya validada: el método que la ejecuta, la clase que lo declara (la página o una clase con
/// <see cref="ExtendsPageAttribute"/>) y cómo se muestra. El ámbito está resuelto (nunca <see cref="ActionScope.Auto"/>).
/// </summary>
public sealed record PageActionMetadata(
    string Name,
    string Caption,
    string? Icon,
    ActionArea Area,
    bool Promoted,
    string? Group,
    string? Confirm,
    bool Destructive,
    ActionScope Scope,
    string? Permission,
    MethodInfo Method,
    Type TargetType,
    IReadOnlyList<ActionParameter> Parameters,
    string? Tooltip = null)
{
    private readonly string _caption = Caption;

    /// <summary>El caption en el idioma del usuario (<see cref="Translations"/>); <see cref="SourceCaption"/> es el del código.</summary>
    public string Caption { get => Translations.Of(Method.DeclaringType?.Assembly, _caption); init => _caption = value; }

    /// <summary>El caption del código, en inglés: la clave de las traducciones y de las direcciones.</summary>
    public string SourceCaption => _caption;

    /// <summary>La confirmación y el tooltip en el idioma del usuario.</summary>
    public string? ConfirmText => Confirm is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Confirm);
    public string? TooltipText => Tooltip is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Tooltip);
    public string? GroupText => Group is null ? null : Translations.Of(Method.DeclaringType?.Assembly, Group);

    /// <summary>
    /// El permiso que se comprueba (03/12/2026, auditoría S-02): el declarado o, sin declarar, el del área. Una acción de
    /// <see cref="ActionArea.Process"/> cambia datos y pide <c>Modify</c> sobre la tabla de la página; las demás abren
    /// páginas o informes y piden <c>Read</c>. Una acción que solo lee y va en Process lo declara: <c>Permission = "Read"</c>.
    /// </summary>
    public string EffectivePermission => string.IsNullOrWhiteSpace(Permission) ? DefaultPermission(Area) : Permission;

    /// <summary>El permiso de una acción sin <c>Permission</c> en esa área.</summary>
    public static string DefaultPermission(ActionArea area) => area == ActionArea.Process ? "Modify" : "Read";

    /// <summary>La acción declarada por una clase ajena a la página (<see cref="ExtendsPageAttribute"/>).</summary>
    public bool IsExtension => !Method.DeclaringType!.IsAssignableTo(typeof(PageDefinition));

    /// <summary>El tipo de cada parámetro, en el mismo orden que <see cref="Parameters"/>; en los de tipo <see cref="ActionParameter.Service"/> es el servicio a resolver.</summary>
    public IReadOnlyList<Type> ParameterTypes { get; init; } = [];

    /// <summary>El método <c>bool M()</c> o <c>bool M(TEntity)</c> de <see cref="PageActionAttribute.Enabled"/>, o null (siempre habilitada).</summary>
    public MethodInfo? EnabledWhen { get; init; }

    /// <summary>El método <c>bool M()</c> o <c>bool M(TEntity)</c> de <see cref="PageActionAttribute.Visible"/>, o null (siempre visible).</summary>
    public MethodInfo? VisibleWhen { get; init; }

    /// <summary>Si la acción recibe un <see cref="ActionFile"/>: la UI pide el archivo antes de ejecutarla.</summary>
    public bool NeedsFile => Parameters.Contains(ActionParameter.File);

    /// <summary>
    /// La tabla virtual de las opciones que el usuario rellena antes de ejecutar (un parámetro que es una fila de ella), o
    /// null. La UI las pide en un diálogo con un editor por campo, con sus lookups y su <c>OnValidate</c>.
    /// </summary>
    public TableMetadata? Options { get; init; }

    /// <summary>Los tipos de archivo que ofrece (<see cref="PageActionAttribute.Accept"/>), o null.</summary>
    public string? Accept { get; init; }

    /// <summary>Tamaño máximo del archivo, en bytes (<see cref="PageActionAttribute.MaxFileSize"/>).</summary>
    public long MaxFileSize { get; init; } = PageActionAttribute.DefaultMaxFileSize;
}

/// <summary>Qué recibe cada parámetro del método de la acción.</summary>
public enum ActionParameter
{
    Context,
    Record,
    Selected,
    Data,
    User,
    CancellationToken,
    /// <summary>Un servicio de una extensión o de la plataforma, resuelto por inyección de dependencias al ejecutar.</summary>
    Service,
    /// <summary>El archivo que el usuario elige antes de ejecutar (<see cref="ActionFile"/>).</summary>
    File,
    /// <summary>Las opciones que el usuario rellena antes de ejecutar: una fila de la tabla virtual <see cref="PageActionMetadata.Options"/>.</summary>
    Options,
}
