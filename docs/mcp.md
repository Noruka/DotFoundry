# MCP server

**English** · [Español](es/mcp.md)

Every environment has an MCP server (Model Context Protocol) at `/{tenant}/{environment}/mcp`. An agent connects to it
and works with the environment's data through its API pages, with the same permissions, validation and errors as the
[API](api.md): the server generates one tool per operation that each API page allows, and one per action it publishes.
Nothing has to be declared: an extension that publishes an API page also publishes its tools (2026-12-20, "environment
MCP server" of the technical gaps plan; it accepts API client tokens, and every API page the caller can use is a tool).

## Connecting an agent

1. **Create an API client** in the Admin center and give it roles, as for the API
   ([Calling API pages](api.md#1-create-an-api-client)). The agent can do exactly what the client can: Execute on each
   API page and the table permissions behind it.
2. **Get a token** with `client_credentials` ([Get a token](api.md#2-get-a-token)). It lasts 10 minutes: a client that
   sends a fixed header needs a new one when it expires (`401`). The server only accepts API client tokens; a person
   cannot sign in to it with their own account.
3. **Give the agent the address** and the token in the `Authorization: Bearer <token>` header:

   | Address | Tools |
   | --- | --- |
   | `https://erp.example.com/{tenant}/{environment}/mcp` | Those of every API of the environment |
   | `https://erp.example.com/{tenant}/{environment}/mcp/{publisher}/{group}/{version}` | Those of one API (`…/mcp/northwind/crm/v1.0`): fewer tools for the agent to choose from |

A client configured with a JSON file usually takes an entry like this one:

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

Without a client, the protocol is JSON-RPC over `POST`; the answer comes as a server-sent event:

```bash
curl -s https://erp.example.com/default/production/mcp \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" -H "MCP-Protocol-Version: 2025-11-25" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"accounts_list","arguments":{"filter":"city eq '\''Lyon'\''","top":5}}}'
```

## Tools

| Tool | When | Arguments | What it does |
| --- | --- | --- | --- |
| `companies_list` | Always | — | Lists the companies (`id`, `name`, `displayName`) |
| `{entitySet}_list` | Every API page | `filter`, `orderby`, `select`, `expand`, `top`, `skip`, `skiptoken`, `count` | Lists records: 20 by default, at most the page's `PageSize` |
| `{entitySet}_get` | Every API page that is not a query | `id`, `select`, `expand` | Reads one record with its `@odata.etag` |
| `{entitySet}_create` | `InsertAllowed` | `record` | Creates a record; its parts can come in it as arrays (deep insert) |
| `{entitySet}_update` | `ModifyAllowed` | `id`, `record`, `etag` | Changes the properties in `record` |
| `{entitySet}_delete` | `DeleteAllowed` | `id`, `etag` | Deletes a record |
| `{entitySet}_{action}` | Each `[ServiceEnabled]` action | `id`, `parameters` (its options, if any) | Runs the action on a record |

- Every tool except `companies_list` takes `company`: the company's name, display name or id. It can be left out when
  the environment has only one.
- `filter` and `orderby` are OData expressions, as in `$filter` and `$orderby` ([Read](api.md#4-read)). `select` and
  `expand` take names separated by commas (or an array).
- `etag` is the `@odata.etag` of the record as the agent read it: the update or delete fails with `412` if someone
  changed the record since. Without it, the call applies to the current version (`If-Match: *`).
- Names are `{entitySet}_{operation}`. When two APIs in scope publish the same entity set (`v1.0` and `v2.0`), the name
  starts with the route: `northwind_crm_v2_0_accounts_list`. An action named like an operation is
  `{entitySet}_action_{name}`. Names have at most 64 characters: a longer one is cut and ends with a hash.

### What each caller sees

`tools/list` only shows the tools the caller can use: the API page's Execute permission and, on its table, Read for
`list` and `get`, Insert for `create`, Modify for `update`, Delete for `delete` and the action's permission for an
action. A tool that is not listed can still be called by name, and the API refuses it (`403`).

### Descriptions and hints

Agents choose and fill in tools by their descriptions, which come from the metadata: the API page's `AboutText`, every
property with its type, length and enum values, and the field's `[ToolTip]` (or its caption) in the `record` schemas.
Every tool carries hints for the client: `readOnlyHint` on `list`, `get` and actions with `Permission = "Read"`;
`destructiveHint` on `update`, `delete` and every other action, so that a client can ask the person before running them.

## Results and errors

A successful call returns JSON text:

| Tool | Result |
| --- | --- |
| `list` | `{"value": [ … ], "count": 3, "next": {"skip": 20}}`: `count` with `count: true`; `next` when there are more records, with the arguments to add to the same call (`skip`, or `skiptoken` without `orderby`) |
| `get`, `create`, `update` | The record as the API returns it, with `@odata.etag` and without `@odata.context` |
| `delete` | `{"deleted": true}` |
| action | `{"done": true}`, or `{"value": "https://…"}` when the action produces an address |

A call that fails is still a result, with `isError: true` and the API's status and error, so that the agent reads what
went wrong and corrects the call. Nothing was saved:

```json
{"status": 400, "error": {"code": "ValidationFailed", "message": "'NOPE-0' does not exist in Account.", "target": "AccountNo"}}
```

The errors are those of the API ([Errors](api.md#10-errors)): validation (`400`, with `details` for collected errors),
permissions (`403`), a missing record (`404`), a stale `etag` (`412`) and a busy database (`503`). Wrong arguments are
`DF0621`, and a missing or unknown company `DF0622` and `DF0623`, in the same shape. Only an unknown tool is a protocol
error (`DF0620`).

## How it works

- The server uses the official MCP SDK for .NET (`ModelContextProtocol.AspNetCore`) with the Streamable HTTP transport,
  **stateless**: every request carries its token, any instance can answer it, and there is no session. Only `POST` is
  served; `GET` and `DELETE` answer `405`.
- Before the protocol handler, each request checks the environment (and the API route) as the API does: `404` if it does
  not exist, `403` if the client cannot use it, `401` without a token. Requests count against the API rate limit of the
  client (`DotFoundry:Api:RequestsPerMinute`).
- Each `tools/call` is one API request run inside the MCP request through the same service as the OData API, like the
  operations of a `$batch`: permissions, field validation, events, the change log, webhooks, ETags and errors are the
  API's. There is no second path to the data.
- The tools come from the environment's metadata model and are cached per model: installing, updating or uninstalling an
  extension changes them at once.
- Every call sends the `DFT0014` signal to [telemetry](telemetry.md), attributed to the API page's extension, with the
  tool, its status and its duration; the instance also receives the client's id.
- Code in `src/DotFoundry.Runtime/Mcp`: `McpCatalog` (the tools), `McpService` (listing and calls) and `McpEndpoints`
  (registration and addresses).

## For extension developers

There is nothing to declare: every API page ([API pages](sdk/api-pages.md)) and every `[ServiceEnabled]` action becomes a
tool. What makes the tools good for agents is the same help that people read:

- `[ToolTip("…")]` on the fields: it is the description of each property in `list` and in the `record` schemas.
- `AboutText` on the API page: the first sentence of each of its tools.
- `Permission = "Read"` on actions that change nothing, so that they are marked read-only.

## Errors

The `DF0620`–`DF0629` codes are in [Error codes](errors.md#mcp-server-df0620df0629).
