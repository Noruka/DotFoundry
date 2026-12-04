using DotFoundry.Metadata;

namespace DotFoundry.Runtime.Security;

/// <summary>
/// Lleva a la base de datos de seguridad los conjuntos de permisos declarados en código (<c>[PermissionSet]</c>) al aplicar
/// un modelo. Lo implementa DotFoundry.Security; sin seguridad registrada (pruebas) no hace nada.
/// </summary>
public interface IPermissionSetSync
{
    Task SyncAsync(IReadOnlyList<PermissionSetMetadata> permissionSets, CancellationToken cancellationToken = default);
}

public sealed class NoPermissionSetSync : IPermissionSetSync
{
    public Task SyncAsync(IReadOnlyList<PermissionSetMetadata> permissionSets, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
