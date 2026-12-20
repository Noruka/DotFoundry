# Servidor MCP

[English](../mcp.md) · **Español**

Cada entorno tiene un servidor MCP (Model Context Protocol) en `/{tenant}/{environment}/mcp`. Un agente se conecta a él
y trabaja con los datos del entorno a través de sus páginas API, con los mismos permisos, validaciones y errores que la
[API](api.md): el servidor genera una herramienta por cada operación que permite cada página API, y una por cada acción
que publica. No hay que declarar nada: una extensión que publica una página API publica también sus herramientas
(20/12/2026, «servidor MCP del entorno» del plan de huecos técnicos; admite tokens de clientes de la API, y cada página
API que el llamante puede usar es una herramienta).

## Conectar un agente

1. **Crea un cliente de la API** en el Admin center y dale roles, igual que para la API
   ([Llamar a las páginas API](api.md#1-crear-un-cliente-de-la-api)). El agente puede hacer exactamente lo que puede el
   cliente: Ejecutar cada página API y los permisos de tabla que hay detrás.
2. **Consigue un token** con `client_credentials` ([Conseguir un token](api.md#2-conseguir-un-token)). Dura 10
   minutos: un cliente que envía una cabecera fija necesita uno nuevo cuando caduca (`401`). El servidor solo admite tokens
   de clientes de la API; una persona no puede entrar en él con su propia cuenta.
3. **Da al agente la dirección** y el token en la cabecera `Authorization: Bearer <token>`:

   | Dirección | Herramientas |
   | --- | --- |
   | `https://erp.example.com/{tenant}/{environment}/mcp` | Las de todas las API del entorno |
   | `https://erp.example.com/{tenant}/{environment}/mcp/{publisher}/{group}/{version}` | Las de una API (`…/mcp/northwind/crm/v1.0`): menos herramientas entre las que elegir |

Un cliente que se configura con un archivo JSON suele aceptar una entrada como esta:

```json
{
  "mcpServers": {
    "dotfoundry": {
      "type": "http",
      "url": "https://erp.example.com/default/production/mcp",
      "headers": { "Authorization": "Bearer <token>" }
    }
  }
}
```

Sin cliente, el protocolo es JSON-RPC sobre `POST`; la respuesta llega como un evento enviado por el servidor:

```bash
curl -s https://erp.example.com/default/production/mcp \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" -H "MCP-Protocol-Version: 2025-11-25" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"accounts_list","arguments":{"filter":"city eq '\''Lyon'\''","top":5}}}'
```

## Herramientas

| Herramienta | Cuándo | Argumentos | Qué hace |
| --- | --- | --- | --- |
| `companies_list` | Siempre | — | Lista las empresas (`id`, `name`, `displayName`) |
| `{entitySet}_list` | Cada página API | `filter`, `orderby`, `select`, `expand`, `top`, `skip`, `skiptoken`, `count` | Lista registros: 20 por defecto, como mucho el `PageSize` de la página |
| `{entitySet}_get` | Cada página API que no es una consulta | `id`, `select`, `expand` | Lee un registro con su `@odata.etag` |
| `{entitySet}_create` | `InsertAllowed` | `record` | Crea un registro; sus partes pueden venir dentro como arrays (inserción profunda) |
| `{entitySet}_update` | `ModifyAllowed` | `id`, `record`, `etag` | Cambia las propiedades de `record` |
| `{entitySet}_delete` | `DeleteAllowed` | `id`, `etag` | Borra un registro |
| `{entitySet}_{acción}` | Cada acción `[ServiceEnabled]` | `id`, `parameters` (sus opciones, si tiene) | Ejecuta la acción sobre un registro |

- Todas las herramientas salvo `companies_list` admiten `company`: el nombre, el nombre para mostrar o el id de la
  empresa. Se puede omitir cuando el entorno solo tiene una.
- `filter` y `orderby` son expresiones OData, como en `$filter` y `$orderby` ([Leer](api.md#4-leer)). `select` y
  `expand` admiten nombres separados por comas (o un array).
- `etag` es el `@odata.etag` del registro tal como lo leyó el agente: el cambio o el borrado fallan con `412` si alguien
  cambió el registro desde entonces. Sin él, la llamada se aplica a la versión actual (`If-Match: *`).
- Los nombres son `{entitySet}_{operación}`. Cuando dos API del ámbito publican el mismo conjunto de entidades (`v1.0` y
  `v2.0`), el nombre empieza por la ruta: `northwind_crm_v2_0_accounts_list`. Una acción que se llama como una operación
  es `{entitySet}_action_{nombre}`. Los nombres tienen como mucho 64 caracteres: uno más largo se corta y acaba en un
  hash.

### Qué ve cada llamante

`tools/list` solo muestra las herramientas que el llamante puede usar: el permiso de Ejecutar la página API y, sobre su
tabla, Leer para `list` y `get`, Insertar para `create`, Modificar para `update`, Borrar para `delete` y el permiso de la
acción para una acción. Una herramienta que no aparece se puede llamar igualmente por su nombre, y la API la rechaza
(`403`).

### Descripciones e indicaciones

Los agentes eligen y rellenan las herramientas por sus descripciones, que salen de los metadatos: el `AboutText` de la
página API, cada propiedad con su tipo, longitud y valores del enum, y el `[ToolTip]` del campo (o su título) en los
esquemas de `record`. Cada herramienta lleva indicaciones para el cliente: `readOnlyHint` en `list`, `get` y las acciones
con `Permission = "Read"`; `destructiveHint` en `update`, `delete` y el resto de acciones, para que el cliente pueda
preguntar a la persona antes de ejecutarlas.

## Resultados y errores

Una llamada que sale bien devuelve texto JSON:

| Herramienta | Resultado |
| --- | --- |
| `list` | `{"value": [ … ], "count": 3, "next": {"skip": 20}}`: `count` con `count: true`; `next` cuando hay más registros, con los argumentos que hay que añadir a la misma llamada (`skip`, o `skiptoken` sin `orderby`) |
| `get`, `create`, `update` | El registro tal como lo devuelve la API, con `@odata.etag` y sin `@odata.context` |
| `delete` | `{"deleted": true}` |
| acción | `{"done": true}`, o `{"value": "https://…"}` cuando la acción produce una dirección |

Una llamada que falla también es un resultado, con `isError: true` y el estado y el error de la API, para que el agente
lea qué ha ido mal y corrija la llamada. No se ha guardado nada:

```json
{"status": 400, "error": {"code": "ValidationFailed", "message": "'NOPE-0' does not exist in Account.", "target": "AccountNo"}}
```

Los errores son los de la API ([Errores](api.md#10-errores)): validación (`400`, con `details` para los errores
recogidos), permisos (`403`), un registro que no existe (`404`), un `etag` caducado (`412`) y una base de datos ocupada
(`503`). Los argumentos incorrectos son `DF0621`, y una empresa que falta o no existe `DF0622` y `DF0623`, con la misma
forma. Solo una herramienta desconocida es un error del protocolo (`DF0620`).

## Cómo funciona

- El servidor usa el SDK oficial de MCP para .NET (`ModelContextProtocol.AspNetCore`) con el transporte Streamable HTTP,
  **sin estado**: cada petición lleva su token, cualquier instancia puede responderla y no hay sesión. Solo se atiende
  `POST`; `GET` y `DELETE` responden `405`.
- Antes del manejador del protocolo, cada petición comprueba el entorno (y la ruta de la API) igual que la API: `404` si
  no existe, `403` si el cliente no puede usarlo, `401` sin token. Las peticiones cuentan para el límite de la API del
  cliente (`DotFoundry:Api:RequestsPerMinute`).
- Cada `tools/call` es una petición a la API que se ejecuta dentro de la petición MCP mediante el mismo servicio que la
  API OData, como las operaciones de un `$batch`: los permisos, la validación de campos, los eventos, el registro de
  cambios, los webhooks, los ETag y los errores son los de la API. No hay un segundo camino a los datos.
- Las herramientas salen del modelo de metadatos del entorno y se guardan por modelo: instalar, actualizar o desinstalar
  una extensión las cambia en el acto.
- Cada llamada envía la señal `DFT0014` a la [telemetría](telemetry.md), atribuida a la extensión de la página API, con
  la herramienta, su estado y su duración; la instancia recibe además el id del cliente.
- Código en `src/DotFoundry.Runtime/Mcp`: `McpCatalog` (las herramientas), `McpService` (la lista y las llamadas) y
  `McpEndpoints` (el registro y las direcciones).

## Para desarrolladores de extensiones

No hay nada que declarar: cada página API ([Páginas API](sdk/api-pages.md)) y cada acción `[ServiceEnabled]` se convierte
en una herramienta. Lo que hace buenas las herramientas para un agente es la misma ayuda que leen las personas:

- `[ToolTip("…")]` en los campos: es la descripción de cada propiedad en `list` y en los esquemas de `record`.
- `AboutText` en la página API: la primera frase de cada una de sus herramientas.
- `Permission = "Read"` en las acciones que no cambian nada, para que se marquen como de solo lectura.

## Errores

Los códigos `DF0620`–`DF0629` están en [Códigos de error](errors.md#servidor-mcp-df0620df0629).
