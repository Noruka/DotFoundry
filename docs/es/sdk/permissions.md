# Conjuntos de permisos en código

[English](../../sdk/permissions.md) · **Español**

Los usuarios reciben permisos por sus roles, y los roles por conjuntos de permisos. Una extensión declara sus propios
conjuntos de permisos en código, así que el administrador solo tiene que asignarlos a roles; también puede dar a su
código permisos indirectos que solo valen mientras ese código se ejecuta. Cómo funcionan usuarios, roles y comprobaciones
está en [Seguridad](../security.md).

```csharp
[PermissionSet("FLEET", "Fleet management")]
public sealed class FleetPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions)
    {
        permissions.AllTables(TablePermission.All).AllPages();                            // lo de esta extensión
        permissions.Table<Customer>(TablePermission.Read).Page<CustomerList>().Page<CustomerCard>();
    }
}
```

Un conjunto también da permisos **indirectos**: `permissions.Indirect<CustLedgerEntry>(TablePermission.Read |
TablePermission.Insert)` solo vale dentro del código que lo declara con `[IndirectPermission]`:

```csharp
[IndirectPermission<CustLedgerEntry>(TablePermission.Insert | TablePermission.Read)]
[PageAction("Post", Area = ActionArea.Process)]
public async Task PostAsync(ActionContext<SalesInvoice> context, IDataContext data) { … }
```

El código de una extensión lee y escribe con los permisos de quien actúa más esos indirectos (acciones, suscriptores, jobs
y ganchos de tabla; `[IndirectPermission]` en la clase vale para todos sus métodos y en una tabla para sus ganchos); los
pasos de instalación y actualización lo pueden todo. Detalle en [seguridad](../security.md#permisos-en-el-código).

Al instalar o actualizar la extensión, el conjunto aparece en la página **Permission sets** como **del sistema** (no se edita
ni se borra a mano; una versión nueva lo actualiza en sitio) y el administrador lo asigna a roles. `AllTables`/`AllPages`
abarcan las tablas (también las compañeras) y páginas de la propia extensión; una tabla o página que no existe es `DF0055`.
Un conjunto creado a mano con el mismo código no se toca (queda avisado en el registro).
