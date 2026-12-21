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
  (`DotFoundry:Api:RequestsPerMinute`, 600): al pasarlo, 429 con `Retry-After` (`DF0387`). `$metadata` da el CSDL (espacio de nombres `DotFoundry`), con el `[ToolTip]` de los campos y el `AboutText` de la página como descripciones, y la raíz de la ruta, el documento de servicio.
- **Escritura**: `POST` en el conjunto (o en la navegación de una fila, `accounts({id})/contacts`, que rellena los enlaces),
  `PATCH` y `DELETE` sobre `conjunto({id})` con `If-Match` (el `@odata.etag` que devolvió la lectura, o `*`): sin él, 428;
  si la fila cambió, 412. Cada propiedad se valida como en la ficha (`OnValidate`, los suscriptores `OnAfterValidate`), en
  el orden de la página y en la misma transacción que el guardado, así que lo que una validación escribe en otras tablas
  solo se queda si la fila se guarda; después corren los ganchos y la serie numérica igual que al guardar desde la UI. Un
  `DELETE` solo borra la fila si al borrarla aún tiene la versión de `If-Match`. Una propiedad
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
  `POST .../DotFoundry.markLost` con `{"closedOn": "2026-10-01"}`; cada uno se valida como en el diálogo, dentro de la
  transacción de la acción, y los que no llegan quedan con su valor por defecto. Un parámetro que la acción no tiene es un 400. Una acción que llama a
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

## Base de datos ocupada y peticiones repetidas

- **Fallos transitorios** (`DF0530`): si la petición encuentra una fila que otra sesión tiene bloqueada más tiempo que el
  límite de espera (`DotFoundry:Data:LockTimeout`, 10 s), un interbloqueo o un fallo de serialización, no se guarda nada y
  la respuesta es 503 `ServiceUnavailable` con `Retry-After: 2`. La misma petición se puede enviar otra vez tal cual.
  Dentro de un `$batch`, la respuesta de la operación lleva `retry-after`.
- **`Idempotency-Key`**: un `POST` (inserción, acción o un `$batch` entero) con la cabecera `Idempotency-Key` (de 1 a 255
  caracteres ASCII imprimibles, única por cliente) se ejecuta una sola vez. Si el cliente no recibió la respuesta (un
  tiempo de espera agotado, una conexión cortada), envía la misma petición con la misma clave y recibe la respuesta
  guardada con `Idempotent-Replayed: true`, sin insertar ni ejecutar nada otra vez. La clave se reserva antes de ejecutar
  la petición:
  - mientras la primera petición se ejecuta, o si se detuvo antes de saber su resultado, otra con la misma clave recibe 409;
  - la misma clave con otro método, dirección o cuerpo recibe 422 (`DF0532`);
  - una clave vacía, demasiado larga o que no es ASCII imprimible recibe 400 (`DF0534`);
  - una petición que falla (cualquier estado desde 400) libera su clave, porque no se guardó nada, y se puede reintentar con ella;
  - una respuesta de más de 1 MB no se guarda: una repetición recibe 409 (`DF0533`) y el resultado se lee con `GET`.

  Las claves y respuestas se guardan `DotFoundry:Api:IdempotencyHours` (24) en `dotfoundry.api_idempotency_key`
  ([datos](../data.md)). Las operaciones de dentro de un `$batch` no usan claves propias: las cubre la clave del lote.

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

## Herramientas para agentes

Cada página API es también un conjunto de herramientas del [servidor MCP](../mcp.md) del entorno, sin declarar nada:
`list`, `get`, `create`, `update` y `delete` en la medida en que la página los permite, y una herramienta por cada acción
`[ServiceEnabled]`. Los agentes leen las descripciones de las herramientas, que salen del `AboutText` de la página y del
`[ToolTip]` de los campos: escríbelos para alguien que no conoce la extensión. Una acción que no cambia nada debería
decir `Permission = "Read"`, para que la herramienta se marque como de solo lectura.
