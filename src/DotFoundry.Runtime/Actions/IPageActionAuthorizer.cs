using DotFoundry.Extensions;
using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Actions;

/// <summary>
/// Permission hook: decides whether a user sees and runs an action. The UI asks before rendering the action bar and the
/// runtime asks again before running. Without a permission system, <see cref="AllowAllActions"/>.
/// </summary>
public interface IPageActionAuthorizer
{
    ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default);
}

/// <summary>Without a permission system, every action is allowed.</summary>
public sealed class AllowAllActions : IPageActionAuthorizer
{
    public ValueTask<bool> IsAllowedAsync(PageMetadata page, PageActionMetadata action, ICurrentUser user, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
}
