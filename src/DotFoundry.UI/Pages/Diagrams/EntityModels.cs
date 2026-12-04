using Blazor.Diagrams.Core.Geometry;
using Blazor.Diagrams.Core.Models;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.UI.Pages.Diagrams;

/// <summary>Un nodo del diagrama: la fila que representa. Su id es el <c>SystemId</c> de la fila.</summary>
public sealed class EntityNodeModel(PageMetadata page, TableEntity entity, Point position) : NodeModel(entity.SystemId.ToString(), position)
{
    public PageMetadata Page { get; } = page;
    public TableEntity Entity { get; private set; } = entity;

    /// <summary>Al recargar, el nodo se queda (con su renderer y su observador de tamaño) y solo cambian la fila y la posición.</summary>
    public void Update(TableEntity entity, Point position)
    {
        Entity = entity;
        if (!Position.Equals(position))
            SetPosition(position.X, position.Y);
        Refresh();
    }
}

/// <summary>
/// Un enlace del diagrama: la fila de la tabla de enlaces, o null mientras el usuario lo está arrastrando (se rellena al
/// guardarlo) y en los enlaces que vienen de un campo padre.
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
