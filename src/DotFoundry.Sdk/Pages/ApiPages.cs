using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Página API (Shiruka, 15/10/2026, punto 4 del plan SaaS): lo que se publica
/// por OData v4 en <c>/{tenant}/{entorno}/api/{Publisher}/{Group}/{Version}/companies({id})/{EntitySetName}</c>. Nunca se
/// expone una tabla entera por defecto: solo los campos que declara <c>Build</c>, con sus nombres, y la clave de la entidad es
/// siempre <c>id</c> (la <c>SystemId</c> de la fila). Los nombres son camelCase; la combinación publicador, grupo, versión y
/// conjunto es única (<c>DF0086</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ApiPageAttribute : Attribute
{
    public string Publisher { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Version { get; set; } = "v1.0";
    /// <summary>Nombre de una entidad (singular, <c>account</c>).</summary>
    public string EntityName { get; set; } = string.Empty;
    /// <summary>Nombre del conjunto (plural, <c>accounts</c>): el último tramo de la dirección.</summary>
    public string EntitySetName { get; set; } = string.Empty;
    public bool InsertAllowed { get; set; } = true;
    public bool ModifyAllowed { get; set; } = true;
    public bool DeleteAllowed { get; set; } = true;
    /// <summary>Filas por respuesta como máximo; las siguientes se piden con <c>@odata.nextLink</c>.</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// Si un cliente de la API se puede suscribir a los cambios del conjunto (<c>…/api/v1.0/subscriptions</c>, los
    /// webhooks). Por defecto sí; <c>false</c> en un conjunto cuyos cambios no deben salir de la plataforma.
    /// </summary>
    public bool WebhooksAllowed { get; set; } = true;
}

/// <summary>
/// En una acción (<see cref="PageActionAttribute"/>) de una página API: se publica como acción enlazada de OData,
/// <c>POST …/{conjunto}({id})/DotFoundry.{nombreDelMétodoEnCamelCase}</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ServiceEnabledAttribute : Attribute;

/// <summary>Base de las páginas API (<see cref="ApiPageAttribute"/>).</summary>
public abstract class ApiPage<TEntity> : PageDefinition where TEntity : TableEntity
{
    public override PageKind Kind => PageKind.Api;
    public override Type EntityType => typeof(TEntity);

    protected abstract void Build(ApiBuilder<TEntity> api);

    public override PageLayout BuildLayout()
    {
        var builder = new ApiBuilder<TEntity>();
        Build(builder);
        return new PageLayout([], [], null, null, false) { Api = builder.ToLayout() };
    }
}

public sealed class ApiBuilder<TEntity> where TEntity : TableEntity
{
    private readonly List<ApiFieldBuilder> _fields = [];
    private readonly List<ApiPartBuilder<TEntity>> _parts = [];

    internal ApiBuilder() { }

    /// <summary>Un campo de la tabla publicado como propiedad; su nombre, por defecto, el de la propiedad en camelCase.</summary>
    public ApiFieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new ApiFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>Un campo que añade una extensión de tabla (<see cref="TableExtension{TEntity}"/>).</summary>
    public ApiFieldBuilder Field<TExtension, TValue>(Expression<Func<TExtension, TValue>> selector) where TExtension : TableExtension<TEntity>
    {
        var field = new ApiFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>
    /// Otra página API como navegación (<c>$expand=contacts</c> y <c>…/accounts({id})/contacts</c>), enlazada por
    /// <see cref="ApiPartBuilder{THost}.Link"/>.
    /// </summary>
    public ApiPartBuilder<TEntity> Part<TApiPage>(string name) where TApiPage : PageDefinition
    {
        var part = new ApiPartBuilder<TEntity>(typeof(TApiPage), name);
        _parts.Add(part);
        return part;
    }

    internal ApiLayout ToLayout() => new(_fields.Select(f => f.ToLayout()).ToList(), _parts.Select(p => p.ToLayout()).ToList());
}

public sealed class ApiFieldBuilder
{
    private readonly PropertyInfo _property;
    private string? _name;
    private bool _readOnly;

    internal ApiFieldBuilder(PropertyInfo property) => _property = property;

    /// <summary>Nombre de la propiedad en la API (camelCase).</summary>
    public ApiFieldBuilder Name(string name) { _name = name; return this; }

    /// <summary>Se lee pero no se escribe por la API (los calculados y los de sistema ya lo son).</summary>
    public ApiFieldBuilder ReadOnly() { _readOnly = true; return this; }

    internal ApiFieldLayout ToLayout() => new(_property, _name, _readOnly);
}

public sealed class ApiPartBuilder<THost> where THost : TableEntity
{
    private readonly Type _page;
    private readonly string _name;
    private readonly List<PartLink> _links = [];

    internal ApiPartBuilder(Type page, string name)
    {
        _page = page;
        _name = name;
    }

    /// <summary>Un campo de la entidad de la parte que debe coincidir con uno del anfitrión; se puede llamar varias veces.</summary>
    public ApiPartBuilder<THost> Link<TPart>(Expression<Func<TPart, object?>> partField, Expression<Func<THost, object?>> hostField) where TPart : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(hostField)));
        return this;
    }

    internal ApiPartLayout ToLayout() => new(_page, _name, _links);
}

/// <summary>Lo que declara una página API.</summary>
public sealed record ApiLayout(IReadOnlyList<ApiFieldLayout> Fields, IReadOnlyList<ApiPartLayout> Parts);

public sealed record ApiFieldLayout(PropertyInfo Property, string? Name, bool ReadOnly);

public sealed record ApiPartLayout(Type PageType, string Name, IReadOnlyList<PartLink> Links);
