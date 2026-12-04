using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Writes the permission sets declared in code (<c>[PermissionSet]</c>) to the security database when a model is
/// applied. Implemented by DotFoundry.Security; without security registered (tests) it does nothing.
/// </summary>
public interface IPermissionSetSync
{
    Task SyncAsync(IReadOnlyList<PermissionSetMetadata> permissionSets, CancellationToken cancellationToken = default);
}

public sealed class NoPermissionSetSync : IPermissionSetSync
{
    public Task SyncAsync(IReadOnlyList<PermissionSetMetadata> permissionSets, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
