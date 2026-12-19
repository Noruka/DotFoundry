# Páginas API

[English](../../sdk/api-pages.md) · **Español**

Una clase `ApiPage<T>` con `[ApiPage]` publica una tabla por OData v4 para integraciones (BI, Power Automate, otro ERP). Solo sale
lo que declara `Build`, con el nombre que se le da; nada de exponer una tabla entera por defecto. Esta página trata de
publicarla; para llamarla desde una integración (token, leer, escribir, acciones, `$batch`, webhooks, errores), ver
[Llamar a las páginas API](../api.md).

```csharp
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "account", EntitySetName = "accounts")]
public class AccountApi : ApiPage<Account>
{
    protected override void Build(ApiBuilder<Account> api)
    {
        api.Field(a => a.No).Name("number");       // por defecto, el nombre de la propiedad en camelCase
        api.Field(a => a.Name).Name("displayName");
        api.Field(a => a.Type);                    // enumerado: viaja por el nombre del miembro
        api.Field(a => a.OpenPipeline);            // calculado: solo lectura
        api.Field<AccountSupport, SupportTier>(s => s.SupportTier);   // campo de una extensión de tabla
        api.Part<ContactApi>("contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Mark as won", Permission = "Modify"), ServiceEnabled]
    public Task MarkWon(Account account, ActionContext<Account> context) => ...;
}
```

- **Dirección**: `/{tenant}/{entorno}/api/{publisher}/{group}/{version}/companies({id})/{entitySetName}`. `tenant` es el
  código del cliente del entorno y `entorno` su nombre (`/default/production/api/northwind/crm/v1.0/...` en desarrollo);
  `companies` lista las empresas del entorno con su `id`. `Version` por defecto `v1.0` (o `vX.Y`, `beta`).
- **Clave**: siempre `id`, la `SystemId` de la fila: `accounts(01a1...)`. Va la primera y es de solo lectura.
- **Lectura**: `$filter` (comparaciones, `and`/`or`/`not`, `null`, `contains`, `startswith`, `endswith`, `in`; los textos sin
  distinguir mayúsculas, como la lista), `$orderby`, `$select`, `$expand` de las partes (sin opciones dentro), `$top`,
  `$skip` y `$count=true`. Cada respuesta trae como mucho `PageSize` filas (100 por defecto) y `@odata.nextLink` para
  seguir. Sin `$orderby` ni `$skip`, la lectura va en el orden de `id` y el enlace sigue con `$skiptoken=<último id>`
 : leer la página 500 cuesta lo mismo que la primera y no se saltan ni repiten filas si otras se insertan
  mientras tanto. Con `$orderby` o `$skip`, el enlace usa `$skip`. Cada cliente tiene un límite de peticiones por minuto
  (`DotFoundry:Api:RequestsPerMinute`, 600): al pasarlo, 429 con `Retry-After` (`DF0387`). `$metadata` da el CSDL (espacio de nombres `DotFoundry`) y la raíz de la ruta, el documento de servicio.
- **Escritura**: `POST` en el conjunto (o en la navegación de una fila, `accounts({id})/contacts`, que rellena los enlaces),
  `PATCH` y `DELETE` sobre `conjunto({id})` con `If-Match` (el `@odata.etag` que devolvió la lectura, o `*`): sin él, 428;
  si la fila cambió, 412. Cada propiedad se valida como en la ficha (`OnValidate`, los suscriptores `OnAfterValidate`), en
  el orden de la página; después corren los ganchos y la serie numérica igual que al guardar desde la UI. Una propiedad
  desconocida o de solo lectura es un error 400 con la propiedad en `target`. `InsertAllowed`, `ModifyAllowed` y
  `DeleteAllowed = false` responden 405. Un `PATCH` que cambia un campo de la clave [renombra](relations.md#renombrar-registros) la
  fila después de guardar lo demás, en la misma transacción; en una tabla que no se renombra es un error 400.
- **Inserción profunda**: el `POST` de una fila puede traer las filas de sus partes como arrays con el nombre
  de la parte (`{"displayName": "…", "contacts": [{…}, {…}]}`). Todo va en una transacción: la fila primero (con su serie
  o autoincremental ya puestos), después cada parte con los enlaces rellenos, también partes de partes; si una falla, no
  queda nada. La validación de cada propiedad ve lo que ya se escribió en ella. La parte necesita `InsertAllowed`. La
  respuesta (201) trae la fila con las partes insertadas. `TableService.InTransactionAsync` es lo que la sostiene.
- **Acciones**: un método `[PageAction]` con `[ServiceEnabled]` que actúa sobre una fila se publica como acción enlazada:
  `POST .../opportunities({id})/DotFoundry.markWon` (204). Corre como en la página: permiso, `Enabled`, transacción.
  Sus opciones ([Acciones que piden datos](actions.md#acciones-que-piden-datos)) son sus parámetros, en camelCase y opcionales:
  `POST .../DotFoundry.markLost` con `{"closedOn": "2026-10-01"}`; cada uno se valida como en el diálogo y los que no
  llegan quedan con su valor por defecto. Un parámetro que la acción no tiene es un 400. Una acción que llama a
  `context.Hyperlink(url)` responde 200 con `{"value": "url"}` en vez de 204 (así devuelve el enlace de una
  [página incrustada](public-embedded-pages.md#páginas-incrustadas)).
- **Permisos**: el token es de un cliente M2M (`client_credentials`, [seguridad](../security.md)); sus roles deciden. Hace
  falta poder ejecutar la página API (`Execute` en el conjunto de permisos) y los permisos de tabla de cada operación;
  si no, 403 con `{"error":{"code":"Forbidden",...}}`.
- Errores del compilador: `DF0086` (nombres, versión, conjuntos repetidos en una ruta, partes y acciones inválidas).
- **`lastModifiedDateTime`**: toda entidad la lleva, de solo lectura y al final, con el
  `SystemModifiedAt` de la fila; sirve para leer solo lo cambiado (`$filter=lastModifiedDateTime gt …`). Si la
  página ya publica `SystemModifiedAt` (con ese nombre o con otro), no se repite. Ningún otro campo puede llamarse así
  (`DF0086`).
- Muestra: `tests/Fixtures/Northwind.Crm/Pages/` (`AccountApi.Page.cs`, `ContactApi.Page.cs`, `OpportunityApi.Page.cs`) (`accounts`, `contacts`, `opportunities` con `markWon` y `markLost`); recorrido
  `tests/e2e/api.mjs`.

```bash
TOKEN=$(curl -s https://host/connect/token -d grant_type=client_credentials -d client_id=... -d client_secret=... -d scope=dotfoundry | jq -r .access_token)
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies"
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies(<id>)/accounts?\$filter=type eq 'Customer'&\$expand=contacts"
```

## Lotes y webhooks

Toda API acepta también peticiones `$batch` (hasta 100 operaciones, con grupos atómicos) y suscripciones a cambios
(webhooks) sin declarar nada: ver [Varias operaciones en una petición](../api.md#8-varias-operaciones-en-una-petición-batch)
y [Recibir avisos de cambios](../api.md#9-recibir-avisos-de-cambios-webhooks). Del lado de quien publica:

- `[ApiPage(..., WebhooksAllowed = false)]` desactiva las suscripciones a un conjunto; pedir una da 400.
- Los avisos cubren todo cambio guardado en la tabla, desde la interfaz, la API, un job o el código de una extensión,
  cuando la transacción confirma. Un cambio en una extensión de tabla es un cambio de la fila base.
- Los receptores en redes privadas se rechazan salvo que la instancia ponga
  `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` ([despliegue](../deployment.md#variables-de-entorno)).
- La página *API subscriptions* (`Ctrl+K`, Administración) lista las suscripciones del entorno con su estado, intentos y
  último error; desde ahí solo se pueden borrar, las crea el cliente.
