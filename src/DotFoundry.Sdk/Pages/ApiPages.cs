using System.Linq.Expressions;
using System.Reflection;
using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// API page: what is published over OData v4 at
/// <c>/{tenant}/{environment}/api/{Publisher}/{Group}/{Version}/companies({id})/{EntitySetName}</c>. A whole table is
/// never exposed by default: only the fields <c>Build</c> declares, with their names, and the entity key is always
/// <c>id</c> (the row's <c>SystemId</c>). Names are camelCase; the publisher, group, version and entity set combination
/// is unique (<c>DF0086</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ApiPageAttribute : Attribute
{
    public string Publisher { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Version { get; set; } = "v1.0";
    /// <summary>Name of an entity (singular, <c>account</c>).</summary>
    public string EntityName { get; set; } = string.Empty;
    /// <summary>Name of the entity set (plural, <c>accounts</c>): the last segment of the address.</summary>
    public string EntitySetName { get; set; } = string.Empty;
    public bool InsertAllowed { get; set; } = true;
    public bool ModifyAllowed { get; set; } = true;
    public bool DeleteAllowed { get; set; } = true;
    /// <summary>Maximum rows per response; the next ones are requested with <c>@odata.nextLink</c>.</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// Whether an API client can subscribe to changes in the entity set (<c>…/api/v1.0/subscriptions</c>, the webhooks).
    /// True by default; <c>false</c> for an entity set whose changes must not leave the platform.
    /// </summary>
    public bool WebhooksAllowed { get; set; } = true;
}

/// <summary>
/// On an action (<see cref="PageActionAttribute"/>) of an API page: published as an OData bound action,
/// <c>POST …/{entitySet}({id})/DotFoundry.{methodNameInCamelCase}</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ServiceEnabledAttribute : Attribute;

/// <summary>Base class of API pages (<see cref="ApiPageAttribute"/>).</summary>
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

    /// <summary>A table field published as a property; its name defaults to the property name in camelCase.</summary>
    public ApiFieldBuilder Field<TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        var field = new ApiFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>A field added by a table extension (<see cref="TableExtension{TEntity}"/>).</summary>
    public ApiFieldBuilder Field<TExtension, TValue>(Expression<Func<TExtension, TValue>> selector) where TExtension : TableExtension<TEntity>
    {
        var field = new ApiFieldBuilder(ExpressionHelper.Property(selector));
        _fields.Add(field);
        return field;
    }

    /// <summary>
    /// Another API page as a navigation (<c>$expand=contacts</c> and <c>…/accounts({id})/contacts</c>), linked by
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

    /// <summary>Property name in the API (camelCase).</summary>
    public ApiFieldBuilder Name(string name) { _name = name; return this; }

    /// <summary>Readable but not writable through the API (computed and system fields already are).</summary>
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

    /// <summary>A field of the part's entity that must match one of the host's; can be called several times.</summary>
    public ApiPartBuilder<THost> Link<TPart>(Expression<Func<TPart, object?>> partField, Expression<Func<THost, object?>> hostField) where TPart : TableEntity
    {
        _links.Add(new PartLink(ExpressionHelper.Property(partField), ExpressionHelper.Property(hostField)));
        return this;
    }

    internal ApiPartLayout ToLayout() => new(_page, _name, _links);
}

/// <summary>What an API page declares.</summary>
public sealed record ApiLayout(IReadOnlyList<ApiFieldLayout> Fields, IReadOnlyList<ApiPartLayout> Parts);

public sealed record ApiFieldLayout(PropertyInfo Property, string? Name, bool ReadOnly);

public sealed record ApiPartLayout(Type PageType, string Name, IReadOnlyList<PartLink> Links);
