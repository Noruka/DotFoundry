using Blazor.Diagrams.Core.Geometry;
using Blazor.Diagrams.Core.Models;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Diagrams;

/// <summary>A diagram node: the row it represents. Its id is the row's <c>SystemId</c>.</summary>
public sealed class EntityNodeModel(PageMetadata page, TableEntity entity, Point position) : NodeModel(entity.SystemId.ToString(), position)
{
    public PageMetadata Page { get; } = page;
    public TableEntity Entity { get; private set; } = entity;

    /// <summary>
    /// On reload the node stays (with its renderer and size observer); only the row and position change.
    /// </summary>
    public void Update(TableEntity entity, Point position)
    {
        Entity = entity;
        if (!Position.Equals(position))
            SetPosition(position.X, position.Y);
        Refresh();
    }
}

/// <summary>
/// A diagram link: the link table row, or null while the user is dragging it (filled in when saved) and for links
/// that come from a parent field.
/// </summary>
public sealed class EntityLinkModel : LinkModel
{
    public EntityLinkModel(EntityNodeModel source, EntityNodeModel target, TableEntity? entity)
        : base(entity?.SystemId.ToString() ?? Guid.NewGuid().ToString(), source, target)
    {
        Entity = entity;
    }

    public EntityLinkModel(Blazor.Diagrams.Core.Anchors.Anchor source, Blazor.Diagrams.Core.Anchors.Anchor target) : base(source, target) { }

    public TableEntity? Entity { get; set; }

    public EntityNodeModel? SourceNode => Source.Model as EntityNodeModel;
    public EntityNodeModel? TargetNode => Target.Model as EntityNodeModel;
}
