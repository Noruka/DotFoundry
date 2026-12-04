using DotFoundry.Extensions;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Actions;

/// <summary>
/// Punto de enganche del sistema de permisos: decide si un usuario ve y ejecuta una acción. La UI pregunta antes de
/// pintar la barra y el runtime vuelve a preguntar antes de ejecutar. Mientras no haya permisos, <see cref="AllowAllActions"/>.
/// </summary>
public interface IPageActionAuthorizer
{
    ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default);
}

/// <summary>Sin sistema de permisos, toda acción está permitida.</summary>
public sealed class AllowAllActions : IPageActionAuthorizer
{
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
}
