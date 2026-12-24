# Llamar a las páginas API

[English](../api.md) · **Español**

Esta guía es para quien **consume** una página API: una integración, una herramienta de BI, un script u otra aplicación
que lee y escribe los datos de un entorno por HTTP. Va paso a paso, desde conseguir un token hasta los webhooks, con
ejemplos para copiar. Cómo **publica** una extensión una página API (`ApiPage<T>`, `[ApiPage]`, `Build`,
`[ServiceEnabled]`) está en [Páginas API (OData v4)](sdk/api-pages.md).

Los ejemplos usan la API `accounts`, `contacts` y `opportunities` de la muestra Northwind CRM
(`tests/Fixtures/Northwind.Crm/Pages/*Api.Page.cs`), publicada en `northwind/crm/v1.0`, y una instancia en
`https://erp.example.com`. Todas las peticiones y respuestas de esta página se han ejecutado contra el host de
desarrollo; los ids y los ETag cambian en cada instancia.

## 1. Crear un cliente de la API

La API es solo para **clientes máquina a máquina** (OAuth 2.0 `client_credentials`); la sesión del navegador de una
persona no puede llamarla.

1. En el centro de administración (`/admin`), abre **API clients** y crea uno escribiendo su nombre en la ficha nueva.
   La ficha muestra el `client_id` y el **secreto una sola vez**: cópialos ahora. *New credential* añade otro secreto
   con su propia caducidad; revoca el antiguo cuando hayas desplegado el nuevo
   ([credenciales y rotación](security.md#credenciales-y-rotación)). El primer secreto dura un año.
2. Dale **roles** en la parte de la ficha. Un rol es un grupo de conjuntos de permisos ([seguridad](security.md)); el
   cliente necesita:
   - **Ejecutar** cada página API que llama (y las páginas de las partes que expande con `$expand` o en las que escribe);
   - **Leer** la tabla de la página para leer, **Insertar**, **Modificar** o **Borrar** para escribir.

   Normalmente bastan los conjuntos de permisos de la propia extensión (Northwind CRM declara `NW-CRM` y el de solo
   lectura `NW-CRM-READ`).
3. Si quieres, limita sus **Environments** en la ficha (por ejemplo, un cliente de pruebas que solo llega a un
   sandbox). Vacío significa todos los entornos de su organización.

## 2. Conseguir un token

```bash
HOST=https://erp.example.com
TOKEN=$(curl -s $HOST/connect/token \
  -d grant_type=client_credentials \
  -d client_id=integration-xxxx \
  -d client_secret='el-secreto' \
  -d scope=dotfoundry | jq -r .access_token)
```

La respuesta es `{"access_token": "…", "token_type": "Bearer", "expires_in": 600}`. El token dura **10 minutos**:
reutilízalo hasta entonces y pide otro cuando caduque (un 401 significa que ha caducado o que falta). Cada petición lo
lleva en `Authorization: Bearer <token>`.

Un token deja de valer en menos de 30 segundos si se borra el cliente o cambian sus roles o entornos (403, `DF0394`),
o si se revoca o caduca la credencial con cuyo secreto se obtuvo (403, `DF0556`): pide otro con un secreto vigente.

## 3. Encontrar la dirección

Cada página API vive dentro de su entorno:

```text
https://erp.example.com/{tenant}/{environment}/api/{publisher}/{group}/{version}/companies({companyId})/{entitySet}
```

| Parte | Qué es | Dónde encontrarla |
| --- | --- | --- |
| `{tenant}/{environment}` | El código de la organización y el nombre del entorno | Los dos primeros segmentos de la dirección al abrir ese entorno en el navegador (`/default/production/…` en desarrollo) |
| `{publisher}/{group}/{version}` | La API, tal como la declara la extensión en `[ApiPage]` | La documentación de la extensión o el código de la página API; `version` es `v1.0` salvo que diga otra |
| `companies({companyId})` | La empresa cuyos datos lees o escribes | `GET …/companies` (abajo) |
| `{entitySet}` | El conjunto: `accounts`, `contacts`… | El documento de servicio o `$metadata` (abajo) |

```bash
API=$HOST/default/production/api/northwind/crm/v1.0
```

**Documento de servicio**: los conjuntos de esa API.

```bash
curl -s -H "Authorization: Bearer $TOKEN" "$API/"
```

```json
{
  "@odata.context": "https://erp.example.com/default/production/api/northwind/crm/v1.0/$metadata",
  "value": [
    { "name": "companies", "kind": "EntitySet", "url": "companies" },
    { "name": "accounts", "kind": "EntitySet", "url": "accounts" },
    { "name": "contacts", "kind": "EntitySet", "url": "contacts" },
    { "name": "opportunities", "kind": "EntitySet", "url": "opportunities" }
  ]
}
```

**Empresas**: todos los demás conjuntos cuelgan de una de ellas.

```bash
curl -s -H "Authorization: Bearer $TOKEN" "$API/companies"
```

```json
{
  "@odata.context": "https://erp.example.com/default/production/api/northwind/crm/v1.0/$metadata#companies",
  "value": [
    { "id": "01a28e5c-027a-7466-940e-0a557b235a4c", "name": "Main", "displayName": "Main" }
  ]
}
```

```bash
COMPANY="$API/companies(01a28e5c-027a-7466-940e-0a557b235a4c)"
```

**`$metadata`**: el CSDL (XML) con cada entidad, sus propiedades y tipos, los enumerados con sus miembros y las acciones
enlazadas con sus parámetros. Las herramientas que hablan OData (Power BI, Power Automate, Excel, generadores de
clientes OData) lo leen directamente; si escribes un cliente a mano, léelo una vez para saber los nombres de las
propiedades. Una propiedad cuyo campo tiene ayuda emergente, y una entidad cuya página tiene texto de la página, llevan
ese texto como descripción (`Org.OData.Core.V1.Description`).

```bash
curl -s -H "Authorization: Bearer $TOKEN" "$API/\$metadata"
```

```xml
<EntityType Name="opportunity">
  <Key><PropertyRef Name="id" /></Key>
  <Property Name="id" Type="Edm.Guid" Nullable="false" />
  <Property Name="number" Type="Edm.String" Nullable="false" MaxLength="20" />
  <Property Name="stage" Type="DotFoundry.OpportunityStage" Nullable="false" />
  <Property Name="amount" Type="Edm.Decimal" Nullable="false" Scale="variable" />
  <Property Name="expectedClose" Type="Edm.Date" />
  <Property Name="lastModifiedDateTime" Type="Edm.DateTimeOffset" Nullable="false" />
  …
</EntityType>
<Action Name="markLost" IsBound="true">
  <Parameter Name="bindingParameter" Type="DotFoundry.opportunity" Nullable="false" />
  <Parameter Name="closedOn" Type="Edm.Date">
    <Annotation Term="Org.OData.Core.V1.OptionalParameter" />
  </Parameter>
</Action>
```

Qué significan los tipos en JSON:

| Tipo | En JSON | Ejemplo |
| --- | --- | --- |
| `Edm.Guid` | texto | `"01a28e5d-691e-7de5-9455-5d6869b71079"` |
| `Edm.String` (con `MaxLength`) | texto; más largo es un 400 | `"Seville"` |
| `Edm.Int32`, `Edm.Int64`, `Edm.Decimal` | número | `48000` |
| `Edm.Boolean` | `true` / `false` | `true` |
| `Edm.Date` | `"yyyy-MM-dd"` | `"2026-12-01"` |
| `Edm.DateTimeOffset` | ISO 8601 en UTC | `"2026-12-19T12:54:43.15Z"` |
| Un `EnumType` (`DotFoundry.OpportunityStage`) | el **nombre** del miembro | `"Negotiation"` |
| `DotFoundry.jsonObject` | cualquier objeto JSON | `{"tier": "gold"}` |

La clave de cada entidad es siempre `id` (un GUID, de solo lectura). `lastModifiedDateTime` es siempre la última
propiedad y es de solo lectura. Las propiedades sin `Nullable="false"` pueden ser `null`.

## 4. Leer

Un conjunto (`$COMPANY/accounts`) devuelve `{"value": [ … ]}`; una fila (`$COMPANY/accounts({id})`) devuelve el objeto
directamente. Las filas de una parte se leen a través de su cabecera: `$COMPANY/accounts({id})/contacts`.

```bash
curl -s -G -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts" \
  --data-urlencode "\$filter=type eq 'Customer' and employees ge 50" \
  --data-urlencode '$select=number,displayName,city' \
  --data-urlencode '$orderby=displayName desc' \
  --data-urlencode '$top=2' \
  --data-urlencode '$count=true'
```

```json
{
  "@odata.context": "https://erp.example.com/default/production/api/northwind/crm/v1.0/$metadata#companies(01a28e5c-…)/accounts(id,number,displayName,city)",
  "@odata.count": 3,
  "value": [
    { "id": "01a28e5d-6958-7992-a580-d174ef8fdffa", "number": "NW-1010", "displayName": "Northwind Traders Europe", "city": "Madrid" },
    { "id": "01a28e5d-691e-7de5-9455-5d6869b71079", "number": "NW-1000", "displayName": "Northwind Group", "city": "Seattle" }
  ]
}
```

`curl -G --data-urlencode` monta y codifica la cadena de consulta; en código, codifica cada valor (espacios, comillas,
`$`).

| Opción | Qué hace | Ejemplo |
| --- | --- | --- |
| `$filter` | Filtra filas (ver abajo) | `type eq 'Customer'` |
| `$select` | Solo estas propiedades (`id` viene siempre) | `number,displayName` |
| `$orderby` | Ordena, `asc` (por defecto) o `desc`, varias separadas por comas | `displayName desc,number` |
| `$top` / `$skip` | Como mucho N filas / saltar N filas | `$top=50&$skip=100` |
| `$count=true` | Añade `@odata.count`, el total que cumple el filtro | |
| `$expand` | Incluye las filas de una parte como array (sin opciones entre paréntesis) | `contacts` |

Cualquier otra opción (`$format`, `$search`, `$apply`…) es un 400.

**`$filter`** admite:

| Expresión | Ejemplo |
| --- | --- |
| `eq`, `ne`, `gt`, `ge`, `lt`, `le` | `amount ge 10000.5` |
| `and`, `or`, `not`, paréntesis | `contains(displayName,'north') and not (city eq 'Madrid')` |
| `null` (solo con `eq`, `ne`) | `email eq null` |
| `contains`, `startswith`, `endswith` (texto) | `startswith(number,'NW-10')` |
| `in` | `stage in ('Won','Lost')` |
| Literales | texto `'O''Brien'` (la comilla se duplica), enumerado por nombre `'Customer'`, fecha `2027-01-15`, fecha y hora `2026-12-19T12:00:00Z`, GUID `01a28e5d-…`, `true` |

Las comparaciones de texto no distinguen mayúsculas, como en la lista. Cada comparación tiene una propiedad en un lado y
un literal en el otro: funciones como `length(…)` o comparar dos propiedades son un 400.

**`$expand`** trae las filas de una parte dentro de cada fila:

```bash
curl -s -G -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts" \
  --data-urlencode '$select=number,displayName' --data-urlencode '$expand=contacts' --data-urlencode '$top=1'
```

```json
{ "value": [ { "id": "01a28e5d-…", "number": "NW-1000", "displayName": "Northwind Group", "contacts": [ { "id": "…", "number": 1, "displayName": "Maria Garcia", … } ] } ] }
```

**Paginación.** Una respuesta devuelve como mucho `PageSize` filas de la página (100 salvo que la página API diga otra
cosa). Si hay más, termina con `@odata.nextLink`: pide esa dirección **tal cual** hasta que una respuesta no traiga
`nextLink`.

```json
{
  "value": [ … 100 filas … ],
  "@odata.nextLink": "https://erp.example.com/default/production/api/northwind/crm/v1.0/companies(01a28e5c-…)/contacts?%24select=displayName&$skiptoken=01a28e5f-2a2f-7b83-9a95-17e0e144cf33"
}
```

Sin `$orderby` ni `$skip` las filas salen en orden de `id` y el enlace lleva un `$skiptoken`: todas las páginas cuestan
lo mismo y no se salta ni se repite ninguna fila aunque se inserten otras mientras tanto. Con `$orderby` o `$skip` el
enlace usa `$skip`. Con un `$top` mayor que una página (`$top=150`), el enlace lleva el resto (`$skip=100&$top=50`).

**Leer solo lo que ha cambiado.** Guarda el `lastModifiedDateTime` más alto que hayas leído y pide la próxima vez lo
que haya cambiado después:

```bash
curl -s -G -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts" \
  --data-urlencode '$filter=lastModifiedDateTime gt 2026-12-19T12:00:00Z'
```

Las filas borradas no aparecen así: para eso usa los [webhooks](#9-recibir-avisos-de-cambios-webhooks).

**ETag.** Leer **una fila** devuelve `@odata.etag` en el cuerpo y la cabecera `ETag`; las filas de una colección no lo
traen. Lo necesitas para cambiar o borrar esa fila.

```bash
curl -s -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts(01a28e5d-691e-7de5-9455-5d6869b71079)?\$select=number,displayName"
```

```json
{ "@odata.context": "…/accounts(id,number,displayName)/$entity", "@odata.etag": "W/\"1009\"", "id": "01a28e5d-691e-7de5-9455-5d6869b71079", "number": "NW-1000", "displayName": "Northwind Group" }
```

## 5. Crear, cambiar y borrar

Todo cuerpo es JSON con `Content-Type: application/json` (si no, 415). Cada propiedad se valida como en la ficha de la
página, en el orden de la página API, y después corren los triggers de la tabla y las series numéricas igual que al
guardar desde la aplicación.

**Crear**: `POST` sobre el conjunto. Responde **201** con la fila entera (incluidas las claves que rellenan las series
numéricas o el autoincremento), su `@odata.etag` y la cabecera `Location` con su dirección.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$COMPANY/accounts" \
  -d '{"displayName": "Contoso", "type": "Customer", "city": "Seville", "country": "ES"}'
```

```json
{
  "@odata.context": "…/accounts/$entity",
  "@odata.etag": "W/\"1231\"",
  "id": "01a28e5e-6ed4-7579-a905-0a4d8347c06a",
  "number": "NW-5001",
  "displayName": "Contoso",
  "type": "Customer",
  "industry": "Other",
  "city": "Seville",
  "country": "ES",
  "employees": 0,
  …
  "lastModifiedDateTime": "2026-12-19T12:54:43.1563156Z"
}
```

Las propiedades que no envías se quedan con el valor por defecto de la tabla. Una fila de una parte también se puede
crear a través de su cabecera, y entonces el enlace se rellena solo:

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)/contacts" -d '{"displayName": "Marta Sanz"}'
```

**Cambiar**: `PATCH` sobre la fila, solo con las propiedades que cambian y `If-Match` con el ETag que leíste. Responde
**200** con la fila entera y su nuevo `@odata.etag`.

```bash
curl -s -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -H 'If-Match: W/"1231"' \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)" -d '{"city": "Cadiz", "employees": 40}'
```

- Sin `If-Match`: **428** `PreconditionRequired`.
- Con un ETag antiguo (alguien cambió la fila después de que la leyeras): **412** `PreconditionFailed`. Vuelve a leer
  la fila, aplica tu cambio sobre lo que hay ahora y reintenta con el ETag nuevo.
- `If-Match: *` sobrescribe lo que haya. Úsalo solo cuando no importe perder el cambio de otro.
- Cambiar un campo de la clave (`number`) renombra la fila después de guardar el resto, en la misma transacción; si la
  tabla no se puede renombrar es un 400.

**Borrar**: `DELETE` sobre la fila con `If-Match`. Responde **204** sin cuerpo.

```bash
curl -s -X DELETE -H "Authorization: Bearer $TOKEN" -H 'If-Match: W/"1242"' \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)"
```

Un conjunto que no permite una operación (`InsertAllowed`, `ModifyAllowed` o `DeleteAllowed = false` en la página API)
responde **405**: las `opportunities` de Northwind no se pueden borrar.

## 6. Crear una fila con sus líneas (inserción profunda)

El `POST` de una fila puede llevar las filas de sus partes, como arrays con el nombre de la parte. Todo se guarda en
**una transacción**: primero la fila (con su número ya asignado) y después las filas de cada parte con el enlace
rellenado; si falla cualquier fila, no se guarda nada. La respuesta (201) incluye las partes.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" "$COMPANY/accounts" -d '{
  "displayName": "Fabrikam",
  "type": "Prospect",
  "contacts": [
    { "displayName": "Ana Ruiz", "jobTitle": "CFO", "decisionMaker": true },
    { "displayName": "Luis Gil" }
  ]
}'
```

```json
{
  "@odata.etag": "W/\"1260\"",
  "id": "01a28e5e-f81a-7167-938a-2c49957ff061",
  "number": "NW-5002",
  "displayName": "Fabrikam",
  …
  "contacts": [
    { "id": "01a28e5e-f828-…", "number": 4, "displayName": "Ana Ruiz", "accountNumber": "NW-5002", "jobTitle": "CFO", "decisionMaker": true, … },
    { "id": "01a28e5e-f82c-…", "number": 5, "displayName": "Luis Gil", "accountNumber": "NW-5002", … }
  ]
}
```

Para crear juntas filas de conjuntos distintos, o cambiar varias filas en una transacción, usa
[`$batch`](#8-varias-operaciones-en-una-petición-batch).

## 7. Llamar a acciones

Una acción que publica la página API (un `[PageAction]` con `[ServiceEnabled]`) es una **acción enlazada** a una fila:
`POST` a la dirección de la fila más `/DotFoundry.{nombreAcción}`. `$metadata` las lista como
`<Action IsBound="true">`, con sus parámetros. La acción se ejecuta exactamente como desde la página: el permiso del
cliente, su condición `Enabled` y su propia transacción (si falla, no queda nada de lo que hizo).

**Sin parámetros**: sin cuerpo (o `{}`). Responde **204** sin cuerpo.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" \
  "$COMPANY/opportunities(01a28e5d-6975-719c-83ad-5013c00e7e3f)/DotFoundry.markWon"
```

```text
HTTP/2 204
```

Vuelve a leer la fila si necesitas ver lo que cambió la acción (`stage` es ahora `Won` y `closed` es `true`).

**Con parámetros**: un objeto JSON con los parámetros por nombre. En el código son los campos de la tabla de opciones
de la acción (la fila que pide el diálogo de la página), en camelCase:

```csharp
// La extensión: markLost recibe una fila LoseOptions, así que su parámetro es closedOn.
[PageAction("Mark as lost", Permission = "Modify"), ServiceEnabled]
public void MarkLost(Opportunity opportunity, LoseOptions options) => …;
```

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$COMPANY/opportunities(01a28e5d-6998-730d-b719-c5ceb5edd088)/DotFoundry.markLost" \
  -d '{"closedOn": "2026-12-01"}'
```

- Todos los parámetros son opcionales: los que no envías se quedan con su valor por defecto (aquí, hoy).
- Cada uno se valida como en el diálogo de la página: `{"closedOn": "2030-01-01"}` responde 400 `ValidationFailed` con
  `"target": "closedOn"` y el mensaje de la propia acción («The close date cannot be in the future.»).
- Un parámetro que la acción no tiene es un 400 (`'reason' is not a parameter of DotFoundry.markLost.`).

**Acciones que devuelven un valor.** Una acción que abre una dirección en la aplicación (`context.Hyperlink(url)`, como
el enlace de una [página incrustada](sdk/public-embedded-pages.md#páginas-incrustadas)) responde **200** con esa dirección en lugar
de 204:

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)/DotFoundry.embedLink"
```

```json
{
  "@odata.context": "https://erp.example.com/default/production/api/northwind/crm/v1.0/$metadata#Edm.String",
  "value": "https://erp.example.com/default/production/embed/account-card?t=CfDJ8…"
}
```

Es decir: **204** significa que la acción se ejecutó y no devuelve nada; **200** significa que se ejecutó y `value` es
su resultado. Cualquier otro estado es un error ([apartado 10](#10-errores)). Otros detalles:

- Solo `POST`: un `GET` sobre una acción es un 405; una acción que no existe es un 404.
- Un error de negocio que lanza la acción es un 400 `BadRequest` con su mensaje; una acción que los roles del cliente
  no pueden ejecutar es un 403.
- Una acción que pregunta algo al usuario (una confirmación, una elección) no se puede contestar por la API: es un 400
  con la pregunta en el mensaje (`DF0204`). La extensión debería comprobar `GuiAllowed` u ofrecer un parámetro.

## 8. Varias operaciones en una petición: `$batch`

`POST {API}/$batch` ejecuta hasta **100** operaciones de la misma API en una petición, en el formato JSON de OData
(`Content-Type: application/json`; `multipart/mixed` es un 415). Cada operación tiene un `id`, un `method` (`GET`,
`POST`, `PATCH`, `DELETE`), una `url` relativa a la API (sin `/` delante, o absoluta), `headers` opcionales (como
`If-Match`) y un `body`.

```bash
CID=01a28e5c-027a-7466-940e-0a557b235a4c
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" "$API/\$batch" -d @- <<EOF
{
  "requests": [
    { "id": "1", "atomicityGroup": "g1", "method": "POST", "url": "companies($CID)/accounts",
      "headers": { "Content-Type": "application/json" }, "body": { "displayName": "Batch account" } },
    { "id": "2", "atomicityGroup": "g1", "method": "POST", "url": "\$1/contacts",
      "headers": { "Content-Type": "application/json" }, "body": { "displayName": "Eva Batch" } },
    { "id": "3", "dependsOn": ["g1"], "method": "GET",
      "url": "companies($CID)/accounts?\$filter=displayName eq 'Batch account'&\$expand=contacts" }
  ]
}
EOF
```

```json
{
  "responses": [
    { "id": "1", "status": 201, "headers": { "location": "…/accounts(01a28e5f-…)", "etag": "W/\"…\"" }, "body": { … } },
    { "id": "2", "status": 201, "headers": { … }, "body": { … } },
    { "id": "3", "status": 200, "headers": { … }, "body": { "value": [ … ] } }
  ]
}
```

- **El lote responde siempre 200**: mira el `status` y el `body` de cada operación, que son lo que habría respondido la
  operación por sí sola (incluido su error OData).
- **Grupos atómicos**: las operaciones consecutivas con el mismo `atomicityGroup` van en una transacción; si una falla,
  no se guarda ninguna del grupo y todas sus respuestas llevan ese error. La cabecera `Isolation: snapshot` hace de todo
  el lote un único grupo.
- **Referencias**: `$1` al principio de una `url` es la fila que creó la operación `1`, también dentro del mismo grupo
  (arriba, el contacto se crea bajo la cuenta nueva).
- **`dependsOn`**: operaciones o grupos anteriores que tienen que salir bien; si no, la operación no se ejecuta y
  responde **424** `FailedDependency`.
- **Los errores fuera de un grupo** no paran el lote. Con `Prefer: odata.continue-on-error=false` se para en el primero
  y las operaciones siguientes no aparecen en la respuesta.
- Más de 100 operaciones es un 400 `BatchTooLarge`. Cada operación se comprueba con los permisos del cliente y su
  propia empresa, como si fuera sola. Un `$batch` cuenta como una petición para el límite.

## 9. Recibir avisos de cambios (webhooks)

En lugar de preguntar cada cierto tiempo, un cliente puede suscribirse a un conjunto de una empresa. La dirección de
las suscripciones es fija por entorno: `{HOST}/{tenant}/{environment}/api/v1.0/subscriptions`.

**1. Prepara el receptor.** Tiene que contestar dos tipos de `POST`:

- El **handshake**: `POST {notificationUrl}?validationToken=…` sin cuerpo. Responde **200** con el token tal cual,
  como texto plano, en menos de 5 segundos.
- Las **notificaciones**: comprueba la firma, responde **2xx** en menos de 10 segundos y haz el trabajo después.

```js
// Receptor en Node.js (node receiver.mjs). SIGNING_SECRET es el signingSecret que devuelve la suscripción.
import http from 'node:http';
import crypto from 'node:crypto';

http.createServer((req, res) => {
  const validationToken = new URL(req.url, 'http://localhost').searchParams.get('validationToken');
  if (validationToken) {
    res.writeHead(200, { 'Content-Type': 'text/plain' });
    res.end(validationToken);
    return;
  }
  const chunks = [];
  req.on('data', chunk => chunks.push(chunk));
  req.on('end', () => {
    const body = Buffer.concat(chunks);                       // el cuerpo tal como llega
    const timestamp = req.headers['x-dotfoundry-timestamp'];
    const signature = String(req.headers['x-dotfoundry-signature'] ?? '');
    const expected = 'v1=' + crypto.createHmac('sha256', process.env.SIGNING_SECRET)
      .update(`${timestamp}.`).update(body).digest('hex');
    const fresh = Math.abs(Date.now() / 1000 - Number(timestamp)) < 300;
    const valid = signature.length === expected.length
      && crypto.timingSafeEqual(Buffer.from(signature), Buffer.from(expected));
    if (!valid || !fresh) { res.writeHead(401); res.end(); return; }
    res.writeHead(202); res.end();
    for (const change of JSON.parse(body).value) console.log(change.changeType, change.resource);
  });
}).listen(8090);
```

**2. Suscríbete.** `resource` es `{publisher}/{group}/{version}/companies({id})/{conjunto}` (con o sin `/api/` delante);
solo conjuntos de primer nivel. `clientState` es opcional y vuelve en cada notificación.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$HOST/default/production/api/v1.0/subscriptions" -d '{
  "notificationUrl": "https://integration.example.com/hooks/dotfoundry",
  "resource": "/api/northwind/crm/v1.0/companies(01a28e5c-027a-7466-940e-0a557b235a4c)/accounts",
  "clientState": "my-state"
}'
```

```json
{
  "@odata.etag": "W/\"639335409442849790\"",
  "subscriptionId": "0a70456c6e9545a38798155f69c2de8b",
  "notificationUrl": "https://integration.example.com/hooks/dotfoundry",
  "resource": "northwind/crm/v1.0/companies(01a28e5c-027a-7466-940e-0a557b235a4c)/accounts",
  "clientState": "my-state",
  "expirationDateTime": "2026-12-22T12:55:44.284979+00:00",
  "signingSecret": "g7sFnpNG-18U21e0Ua-0tWbV98ljrsi8LblqguuFu2o"
}
```

El **`signingSecret` solo aparece en esta respuesta**: guárdalo. Si se pierde, borra la suscripción y crea otra. Si el
handshake falla, la respuesta es 400 con `"target": "notificationUrl"`.

**3. Recibe las notificaciones.** Cada 30 segundos, si algo cambió, el receptor recibe:

```json
{
  "value": [
    {
      "subscriptionId": "0a70456c6e9545a38798155f69c2de8b",
      "clientState": "my-state",
      "expirationDateTime": "2026-12-22T12:55:44.284979+00:00",
      "resource": "northwind/crm/v1.0/companies(01a28e5c-027a-7466-940e-0a557b235a4c)/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)",
      "changeType": "updated",
      "lastModifiedDateTime": "2026-12-19T12:55:44.333439+00:00"
    }
  ]
}
```

- `changeType` es `created`, `updated` o `deleted`. Una notificación dice **qué** fila cambió, nunca sus datos: léela con
  `GET {API}/{resource}` (una fila `deleted` ya no existe).
- Varios cambios de una fila se juntan en uno. Con más de 1000 cambios llega un único elemento `collection` con el
  conjunto como `resource`: vuelve a leer con `$filter=lastModifiedDateTime gt …`.
- Cuentan los cambios hechos desde cualquier sitio (la aplicación, la API, los trabajos, el código de extensiones), solo
  una vez confirmados.
- Si el receptor no responde 2xx, la plataforma reintenta con esperas crecientes (30 s, 1 min, 2 min… hasta 1 h); tras
  36 horas de fallos la suscripción se desactiva.

**4. Renuévala.** Una suscripción dura **3 días**. Renuévala antes con un `PATCH` y su ETag actual (vuelve a leerlo con
`GET`: cambia cada vez que se envía una notificación). El `PATCH` repite el handshake, puede cambiar `notificationUrl` y
`clientState`, y reactiva una suscripción desactivada.

```bash
SUB="$HOST/default/production/api/v1.0/subscriptions('0a70456c6e9545a38798155f69c2de8b')"
ETAG=$(curl -s -H "Authorization: Bearer $TOKEN" "$SUB" | jq -r '."@odata.etag"')
curl -s -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -H "If-Match: $ETAG" \
  "$SUB" -d '{"clientState": "rotated"}'
```

**5. Lista y borra.** `GET …/subscriptions` lista las suscripciones del propio cliente (nunca las de otros),
`GET …/subscriptions('{id}')` lee una y `DELETE` con `If-Match` la quita (204).

La dirección del receptor tiene que ser `https://` y sin usuario ni contraseña. Las direcciones privadas, de loopback y
link-local se rechazan salvo que la instancia las permita (`DotFoundry__Api__Webhooks__AllowPrivateNetworks=true`,
[despliegue](deployment.md#variables-de-entorno)). A un conjunto publicado con `WebhooksAllowed = false` no se puede
suscribir nadie (400). Como mucho 200 suscripciones por cliente y entorno.

## 10. Errores

Todos los errores salvo 401 y 429 tienen la forma de OData:

```json
{ "error": { "code": "ValidationFailed", "message": "\"Alien\" is not a valid value for type (String: Prospect, Customer, Partner, Former).", "target": "type" } }
```

`code` es estable y está pensado para tu código; `message` es para personas; `target`, cuando viene, es la propiedad o
el parámetro culpable.

Cuando la operación encontró varios errores antes de rendirse ([Errores y trabajo protegido](sdk/protected-work-errors.md#recoger-los-errores-en-lugar-de-parar)),
la respuesta es un 400 `ValidationFailed` cuyo `message` dice cuántos hay y cita el primero, y `details` los lista todos,
cada uno con su `code`, su `message` y, si es de una propiedad, su `target`. No se guardó nada:

```json
{ "error": { "code": "ValidationFailed", "message": "2 errors were found and nothing was saved. The first one: Line 10000 has no project. (DF0560)",
  "details": [
    { "code": "ValidationFailed", "message": "Line 10000 has no project.", "target": "ProjectCode" },
    { "code": "ValidationFailed", "message": "Line 20000 has no hours.", "target": "Hours" } ] } }
```

| Estado | `code` | Cuándo | Qué hacer |
| --- | --- | --- | --- |
| 400 | `BadRequest` | Propiedad desconocida (`'colour' is not a property of account.`), JSON no válido, una opción de consulta o un `$filter` no admitidos, un id que no es un GUID, una clave duplicada (`Account 'NW-1000' already exists.`), un error de negocio de la tabla o de la acción, una acción que pregunta algo al usuario (`DF0204`) | Corrige la petición; el mensaje dice qué falla |
| 400 | `ValidationFailed` | Un valor no pasa la validación del campo: tipo erróneo, miembro de enumerado que no existe, texto demasiado largo, una propiedad de solo lectura (`openPipeline is read-only.`), las comprobaciones propias de la tabla o de la acción | Corrige la propiedad que dice `target` |
| 400 | `BatchTooLarge` | Un `$batch` con más de 100 operaciones | Divídelo |
| 401 | (sin cuerpo) | Sin token, o caducado; la respuesta lleva `WWW-Authenticate: Bearer` | Pide un token nuevo |
| 403 | `Forbidden` | Los roles del cliente no pueden ejecutar la página API, la operación sobre la tabla o la acción; el entorno no es de los del cliente; el cliente es de otra organización (`DF0357`) | Da al cliente un rol con los conjuntos de permisos adecuados, o permítele el entorno |
| 403 | (sin cuerpo) | El token se emitió antes de que se borrara o cambiara el cliente (`DF0394`), o su credencial se revocó o caducó (`DF0556`), en el log del servidor | Pide un token nuevo con un secreto vigente |
| 403 | `SessionClosed` | Un administrador cerró la llamada mientras se ejecutaba ([Sesiones activas](environments.md#sesiones-activas)); lo que no había guardado se descartó (`DF0660`) | Pregunta antes de repetirla |
| 404 | `NotFound` | No existe el entorno, la API, la empresa, el conjunto, la fila o la acción (o la suscripción es de otro cliente) | Comprueba la dirección con el documento de servicio y `$metadata` |
| 405 | `MethodNotAllowed` | El conjunto no permite insertar, cambiar o borrar; un método que no es `POST` sobre una acción; `PUT` u otro método que la API no usa (este sin cuerpo) | Usa las operaciones que permite la página API |
| 412 | `PreconditionFailed` | El ETag de `If-Match` es antiguo: alguien cambió la fila después de que la leyeras | Vuelve a leer la fila y reintenta con su ETag nuevo |
| 415 | `UnsupportedMediaType` | Un cuerpo que no es `application/json`; un `$batch` `multipart/mixed` | Envía JSON con `Content-Type: application/json` |
| 424 | `FailedDependency` | Dentro de un `$batch`: falló una operación de `dependsOn` | Mira la operación de la que depende |
| 428 | `PreconditionRequired` | `PATCH` o `DELETE` sin `If-Match` | Envía el ETag de la fila (o `*`) |
| 429 | `DF0387` | El cliente superó sus peticiones por minuto (`DotFoundry:Api:RequestsPerMinute`, 600 por defecto) | Espera los segundos de `Retry-After` y reintenta |
| 500 | `InternalError` | Un error inesperado en el código de la extensión | Avisa a quien gestiona la instancia; el mensaje lleva un id para el log del servidor |

La API nunca responde **409**: una clave duplicada es un 400 `BadRequest` y un cambio concurrente es un 412. Una
respuesta 429 es `{"error": {"code": "DF0387", "message": "Too many requests from this API client; try again later. (DF0387)"}}`
con la cabecera `Retry-After`.

## Un cliente completo en C#

Los mismos pasos con `HttpClient` y `System.Text.Json` (.NET 8 o posterior), sin paquetes adicionales:

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

using var http = new HttpClient { BaseAddress = new Uri("https://erp.example.com/") };

// 1. Token (client_credentials). Dura 10 minutos: pide otro cuando caduque.
var tokenResponse = await http.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
{
    ["grant_type"] = "client_credentials",
    ["client_id"] = Environment.GetEnvironmentVariable("CLIENT_ID")!,
    ["client_secret"] = Environment.GetEnvironmentVariable("CLIENT_SECRET")!,
    ["scope"] = "dotfoundry",
}));
tokenResponse.EnsureSuccessStatusCode();
var token = (await tokenResponse.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.GetValue<string>();
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

// 2. El id de la empresa.
const string api = "default/production/api/northwind/crm/v1.0/";
var companies = await http.GetFromJsonAsync<JsonObject>(api + "companies");
var companyId = companies!["value"]!.AsArray().First(c => c!["name"]!.GetValue<string>() == "Main")!["id"]!.GetValue<string>();
var company = $"{api}companies({companyId})/";

// 3. Leer todas las páginas de una consulta filtrada.
var url = company + "accounts?$filter=" + Uri.EscapeDataString("type eq 'Customer'") + "&$select=number,displayName";
while (url is not null)
{
    var page = await http.GetFromJsonAsync<JsonObject>(url);
    foreach (var account in page!["value"]!.AsArray())
        Console.WriteLine($"{account!["number"]} {account["displayName"]}");
    url = page["@odata.nextLink"]?.GetValue<string>();
}

// 4. Crear y después cambiar con el ETag.
var created = await http.PostAsJsonAsync(company + "accounts", new { displayName = "Contoso", type = "Prospect" });
var row = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
var patch = new HttpRequestMessage(HttpMethod.Patch, $"{company}accounts({row["id"]})")
{
    Content = JsonContent.Create(new { city = "Seville" }),
};
patch.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(row["@odata.etag"]!.GetValue<string>()));
var changed = await http.SendAsync(patch);
if (!changed.IsSuccessStatusCode)
{
    var error = (await changed.Content.ReadFromJsonAsync<JsonObject>())!["error"]!;
    throw new InvalidOperationException($"{(int)changed.StatusCode} {error["code"]}: {error["message"]} ({error["target"]})");
}

// 5. Acción enlazada con un parámetro (204 No Content).
var opportunities = await http.GetFromJsonAsync<JsonObject>(company + "opportunities?$filter=closed eq false&$top=1");
var opportunityId = opportunities!["value"]![0]!["id"];
var lost = await http.PostAsJsonAsync($"{company}opportunities({opportunityId})/DotFoundry.markLost", new { closedOn = "2026-12-01" });
lost.EnsureSuccessStatusCode();
```

En una integración real, registra el `HttpClient` con `IHttpClientFactory`, guarda el token hasta poco antes de
`expires_in`, reintenta un 429 tras `Retry-After` y un 412 después de volver a leer la fila.

## Ver también

- [Páginas API (OData v4)](sdk/api-pages.md): cómo publica una extensión una página API, sus campos,
  partes y acciones.
- [Consultas](queries.md): una consulta publicada como página API es de solo lectura (solo `GET`).
- [Seguridad](security.md#clientes-de-la-api): clientes de la API, tokens y permisos.
- [Servidor MCP](mcp.md): las mismas páginas API como herramientas para agentes, con los mismos clientes de la API.
- [Códigos de error](errors.md): el catálogo `DF`.
