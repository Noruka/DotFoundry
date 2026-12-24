# Calling API pages

**English** · [Español](es/api.md)

This guide is for whoever **consumes** an API page: an integration, a BI tool, a script or another application that
reads and writes an environment's data over HTTP. It goes step by step, from getting a token to webhooks, with examples
you can copy. How an extension **publishes** an API page (`ApiPage<T>`, `[ApiPage]`, `Build`, `[ServiceEnabled]`) is in
[API pages (OData v4)](sdk/api-pages.md).

The examples use the `accounts`, `contacts` and `opportunities` API of the Northwind CRM sample
(`tests/Fixtures/Northwind.Crm/Pages/*Api.Page.cs`), published at `northwind/crm/v1.0`, and an instance at
`https://erp.example.com`. Every request and response shown here was run against the development host; ids and
ETags change on each instance.

## 1. Create an API client

The API is only for **machine-to-machine clients** (OAuth 2.0 `client_credentials`); a person's browser session cannot
call it.

1. In the Admin center (`/admin`), open **API clients** and create one by typing its name on the new card. The card
   shows the `client_id` and the **secret only once**: copy both now. *New credential* adds another secret with its own
   expiry; revoke the old one once the new one is deployed ([credentials and rotation](security.md#credentials-and-rotation)).
   The first secret lasts a year.
2. Give it **roles** in the card's part. A role is a set of permission sets ([security](security.md)); the client
   needs:
   - **Execute** on each API page it calls (and on the pages of the parts it `$expand`s or writes to);
   - **Read** on the page's table to read, **Insert**, **Modify** or **Delete** to write.

   The extension's own permission sets usually cover this (Northwind CRM declares `NW-CRM` and the read-only
   `NW-CRM-READ`).
3. Optionally, limit its **Environments** on the card (for example, a test client that only reaches a sandbox). Empty
   means all the environments of its organization.

## 2. Get a token

```bash
HOST=https://erp.example.com
TOKEN=$(curl -s $HOST/connect/token \
  -d grant_type=client_credentials \
  -d client_id=integration-xxxx \
  -d client_secret='the-secret' \
  -d scope=dotfoundry | jq -r .access_token)
```

The response is `{"access_token": "…", "token_type": "Bearer", "expires_in": 600}`. The token lasts **10 minutes**:
reuse it until then and request a new one when it expires (a 401 means it expired or is missing). Every request
carries it in `Authorization: Bearer <token>`.

A token stops working within 30 seconds if the client is deleted or its roles or environments change (403, `DF0394`),
or if the credential whose secret got it is revoked or expires (403, `DF0556`): request a new one with a current
secret.

## 3. Find the address

Every API page lives under its environment:

```text
https://erp.example.com/{tenant}/{environment}/api/{publisher}/{group}/{version}/companies({companyId})/{entitySet}
```

| Part | What it is | Where to find it |
| --- | --- | --- |
| `{tenant}/{environment}` | The organization's code and the environment's name | The first two segments of the address when you open that environment in the browser (`/default/production/…` in development) |
| `{publisher}/{group}/{version}` | The API, as the extension declares it in `[ApiPage]` | The extension's documentation, or the API page's source; `version` is `v1.0` unless it says otherwise |
| `companies({companyId})` | The company whose data you read or write | `GET …/companies` (below) |
| `{entitySet}` | The set: `accounts`, `contacts`… | The service document or `$metadata` (below) |

```bash
API=$HOST/default/production/api/northwind/crm/v1.0
```

**Service document**: the sets of that API.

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

**Companies**: every other set hangs from one of them.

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

**`$metadata`**: the CSDL (XML) with every entity, its properties and types, the enums with their members and the
bound actions with their parameters. Tools that speak OData (Power BI, Power Automate, Excel, OData client
generators) read it directly; when writing a client by hand, read it once to know the property names. A property whose
field has a tooltip, and an entity whose page has an about text, carry that text as its description
(`Org.OData.Core.V1.Description`).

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

What the types mean in JSON:

| Type | In JSON | Example |
| --- | --- | --- |
| `Edm.Guid` | string | `"01a28e5d-691e-7de5-9455-5d6869b71079"` |
| `Edm.String` (with `MaxLength`) | string; longer is a 400 | `"Seville"` |
| `Edm.Int32`, `Edm.Int64`, `Edm.Decimal` | number | `48000` |
| `Edm.Boolean` | `true` / `false` | `true` |
| `Edm.Date` | `"yyyy-MM-dd"` | `"2026-12-01"` |
| `Edm.DateTimeOffset` | ISO 8601 in UTC | `"2026-12-19T12:54:43.15Z"` |
| An `EnumType` (`DotFoundry.OpportunityStage`) | the member's **name** | `"Negotiation"` |
| `DotFoundry.jsonObject` | any JSON object | `{"tier": "gold"}` |

Each entity's key is always `id` (a GUID, read-only). `lastModifiedDateTime` is always the last property and is
read-only. Properties without `Nullable="false"` can be `null`.

## 4. Read

A set (`$COMPANY/accounts`) returns `{"value": [ … ]}`; one row (`$COMPANY/accounts({id})`) returns the object itself.
Rows of a part are read through their host: `$COMPANY/accounts({id})/contacts`.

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

`curl -G --data-urlencode` builds and encodes the query string; in code, encode each value (spaces, quotes, `$`).

| Option | What it does | Example |
| --- | --- | --- |
| `$filter` | Filters rows (see below) | `type eq 'Customer'` |
| `$select` | Only these properties (`id` always comes) | `number,displayName` |
| `$orderby` | Sorts, `asc` (default) or `desc`, several separated by commas | `displayName desc,number` |
| `$top` / `$skip` | At most N rows / skip N rows | `$top=50&$skip=100` |
| `$count=true` | Adds `@odata.count`, the total that matches the filter | |
| `$expand` | Includes a part's rows as an array (no options inside the parentheses) | `contacts` |

Any other option (`$format`, `$search`, `$apply`…) is a 400.

**`$filter`** supports:

| Expression | Example |
| --- | --- |
| `eq`, `ne`, `gt`, `ge`, `lt`, `le` | `amount ge 10000.5` |
| `and`, `or`, `not`, parentheses | `contains(displayName,'north') and not (city eq 'Madrid')` |
| `null` (only with `eq`, `ne`) | `email eq null` |
| `contains`, `startswith`, `endswith` (text) | `startswith(number,'NW-10')` |
| `in` | `stage in ('Won','Lost')` |
| Literals | text `'O''Brien'` (a quote is doubled), enum by name `'Customer'`, date `2027-01-15`, date and time `2026-12-19T12:00:00Z`, GUID `01a28e5d-…`, `true` |

Text comparisons are case-insensitive, as in the list. Each comparison has a property on one side and a literal on the
other: functions such as `length(…)` or comparing two properties are a 400.

**`$expand`** brings the rows of a part inside each row:

```bash
curl -s -G -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts" \
  --data-urlencode '$select=number,displayName' --data-urlencode '$expand=contacts' --data-urlencode '$top=1'
```

```json
{ "value": [ { "id": "01a28e5d-…", "number": "NW-1000", "displayName": "Northwind Group", "contacts": [ { "id": "…", "number": 1, "displayName": "Maria Garcia", … } ] } ] }
```

**Paging.** A response returns at most the page's `PageSize` rows (100 unless the API page says otherwise). When there are
more, it ends with `@odata.nextLink`: request that address **as is** until a response has no `nextLink`.

```json
{
  "value": [ … 100 rows … ],
  "@odata.nextLink": "https://erp.example.com/default/production/api/northwind/crm/v1.0/companies(01a28e5c-…)/contacts?%24select=displayName&$skiptoken=01a28e5f-2a2f-7b83-9a95-17e0e144cf33"
}
```

Without `$orderby` or `$skip` the rows come in `id` order and the link carries a `$skiptoken`: every page costs the same
and no row is skipped or repeated if others are inserted meanwhile. With `$orderby` or `$skip` the link uses `$skip`.
With `$top` bigger than a page (`$top=150`), the link carries the rest (`$skip=100&$top=50`).

**Reading only what changed.** Store the highest `lastModifiedDateTime` you read and ask next time for what changed
after it:

```bash
curl -s -G -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts" \
  --data-urlencode '$filter=lastModifiedDateTime gt 2026-12-19T12:00:00Z'
```

Deleted rows do not show up this way: use [webhooks](#9-be-notified-of-changes-webhooks) for that.

**ETag.** Reading **one row** returns `@odata.etag` in the body and the `ETag` header; rows inside a collection do not
carry it. You need it to change or delete that row.

```bash
curl -s -H "Authorization: Bearer $TOKEN" "$COMPANY/accounts(01a28e5d-691e-7de5-9455-5d6869b71079)?\$select=number,displayName"
```

```json
{ "@odata.context": "…/accounts(id,number,displayName)/$entity", "@odata.etag": "W/\"1009\"", "id": "01a28e5d-691e-7de5-9455-5d6869b71079", "number": "NW-1000", "displayName": "Northwind Group" }
```

## 5. Create, change and delete

Every body is JSON with `Content-Type: application/json` (otherwise 415). Each property is validated as on the page's
card, in the order of the API page, and then the table's triggers and number series run as when saving from the app.

**Create**: `POST` on the set. It answers **201** with the whole row (keys filled in by number series or
auto-increment included), its `@odata.etag` and the `Location` header with its address.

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

Properties you do not send keep the table's default value. A row of a part can also be created through its host, and
then the link is filled in for you:

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)/contacts" -d '{"displayName": "Marta Sanz"}'
```

**Change**: `PATCH` on the row, with only the properties that change and `If-Match` with the ETag you read. It answers
**200** with the whole row and its new `@odata.etag`.

```bash
curl -s -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -H 'If-Match: W/"1231"' \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)" -d '{"city": "Cadiz", "employees": 40}'
```

- Without `If-Match`: **428** `PreconditionRequired`.
- With an old ETag (someone changed the row after you read it): **412** `PreconditionFailed`. Read the row again, apply
  your change to what is there now and retry with the new ETag.
- `If-Match: *` overwrites whatever is there. Use it only when losing someone else's change does not matter.
- Changing a key field (`number`) renames the row after saving the rest, in the same transaction; if the table cannot be
  renamed it is a 400.

**Delete**: `DELETE` on the row with `If-Match`. It answers **204** with no body.

```bash
curl -s -X DELETE -H "Authorization: Bearer $TOKEN" -H 'If-Match: W/"1242"' \
  "$COMPANY/accounts(01a28e5e-6ed4-7579-a905-0a4d8347c06a)"
```

A set that does not allow an operation (`InsertAllowed`, `ModifyAllowed` or `DeleteAllowed = false` on the API page)
answers **405**: the Northwind `opportunities` cannot be deleted.

## 6. Create a row with its lines (deep insert)

The `POST` of a row can carry the rows of its parts, as arrays named after the part. Everything is saved in **one
transaction**: the row first (with its number already assigned), then each part's rows with the link filled in; if any
row fails, nothing is saved. The response (201) includes the parts.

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

To create rows of different sets together, or to change several rows in one transaction, use
[`$batch`](#8-several-operations-in-one-request-batch).

## 7. Call actions

An action the API page publishes (a `[PageAction]` with `[ServiceEnabled]`) is a **bound action** on one row: `POST`
to the row's address plus `/DotFoundry.{actionName}`. `$metadata` lists them as `<Action IsBound="true">`, with their
parameters. The action runs exactly as from the page: the client's permission, its `Enabled` condition and its own
transaction (if it fails, nothing it did is kept).

**Without parameters**: no body (or `{}`). It answers **204** with no body.

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" \
  "$COMPANY/opportunities(01a28e5d-6975-719c-83ad-5013c00e7e3f)/DotFoundry.markWon"
```

```text
HTTP/2 204
```

Read the row again if you need to see what the action changed (`stage` is now `Won` and `closed` is `true`).

**With parameters**: a JSON object with the parameters by name. In code they are the fields of the action's options
table (the row the page's dialog asks for), in camelCase:

```csharp
// The extension: markLost receives a LoseOptions row, so its parameter is closedOn.
[PageAction("Mark as lost", Permission = "Modify"), ServiceEnabled]
public void MarkLost(Opportunity opportunity, LoseOptions options) => …;
```

```bash
curl -s -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "$COMPANY/opportunities(01a28e5d-6998-730d-b719-c5ceb5edd088)/DotFoundry.markLost" \
  -d '{"closedOn": "2026-12-01"}'
```

- Every parameter is optional: those you do not send keep their default value (here, today).
- Each one is validated as in the page's dialog: `{"closedOn": "2030-01-01"}` answers 400 `ValidationFailed` with
  `"target": "closedOn"` and the action's own message ("The close date cannot be in the future.").
- A parameter the action does not have is a 400 (`'reason' is not a parameter of DotFoundry.markLost.`).

**Actions that return a value.** An action that opens an address in the app (`context.Hyperlink(url)`, such as the
link of an [embedded page](sdk/public-embedded-pages.md#embedded-pages)) answers **200** with that address instead of 204:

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

So: **204** means the action ran and returns nothing; **200** means it ran and `value` is its result. Any other status is
an error ([section 10](#10-errors)). Other details:

- Only `POST`: a `GET` on an action is a 405; an action that does not exist is a 404.
- A business error the action throws is a 400 `BadRequest` with its message; an action the client's roles cannot run is
  a 403.
- An action that asks the user a question (a confirmation, a choice) cannot be answered through the API: it is a 400
  with the question in the message (`DF0204`). The extension should check `GuiAllowed` or offer a parameter instead.

## 8. Several operations in one request: `$batch`

`POST {API}/$batch` runs up to **100** operations of the same API in one request, in the OData JSON format
(`Content-Type: application/json`; `multipart/mixed` is a 415). Each operation has an `id`, a `method` (`GET`, `POST`,
`PATCH`, `DELETE`), a `url` relative to the API (no leading `/`, or absolute), optional `headers` (such as `If-Match`)
and a `body`.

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

- **The batch always answers 200**: look at each operation's `status` and `body`, which are what the operation would
  have answered on its own (including its OData error).
- **Atomic groups**: consecutive operations with the same `atomicityGroup` run in one transaction; if one fails, none
  of the group is saved and all its responses carry that error. The header `Isolation: snapshot` makes the whole batch
  one group.
- **References**: `$1` at the start of a `url` is the row operation `1` created, also inside the same group (above, the
  contact is created under the new account).
- **`dependsOn`**: earlier operations or groups that must succeed; otherwise the operation is not run and answers
  **424** `FailedDependency`.
- **Errors outside a group** do not stop the batch. With `Prefer: odata.continue-on-error=false` it stops at the
  first one and the following operations are left out of the response.
- More than 100 operations is a 400 `BatchTooLarge`. Each operation is checked with the client's permissions and its own
  company, as on its own. A `$batch` counts as one request for the rate limit.

## 9. Be notified of changes (webhooks)

Instead of polling, a client can subscribe to a set of a company. The subscriptions address is fixed per
environment: `{HOST}/{tenant}/{environment}/api/v1.0/subscriptions`.

**1. Prepare the receiver.** It must answer two kinds of `POST`:

- The **handshake**: `POST {notificationUrl}?validationToken=…` with no body. Answer **200** with the token as is,
  as plain text, within 5 seconds.
- **Notifications**: check the signature, answer **2xx** within 10 seconds and do the work afterwards.

```js
// Node.js receiver (node receiver.mjs). SIGNING_SECRET is the signingSecret returned when subscribing.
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
    const body = Buffer.concat(chunks);                       // the body exactly as received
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

**2. Subscribe.** `resource` is `{publisher}/{group}/{version}/companies({id})/{set}` (with or without `/api/` in front);
only top-level sets. `clientState` is optional and comes back in every notification.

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

The **`signingSecret` is shown only in this response**: store it. If it is lost, delete the subscription and create
another. If the handshake fails, the answer is 400 with `"target": "notificationUrl"`.

**3. Receive notifications.** Every 30 seconds, if something changed, the receiver gets:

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

- `changeType` is `created`, `updated` or `deleted`. A notification says **which** row changed, never its data: read it
  with `GET {API}/{resource}` (a `deleted` row no longer exists).
- Several changes to one row are merged into one. With more than 1000 changes, a single `collection` element arrives with
  the set as `resource`: read again with `$filter=lastModifiedDateTime gt …`.
- Changes made anywhere count (the app, the API, jobs, extension code), only once committed.
- If the receiver does not answer 2xx, the platform retries with growing delays (30 s, 1 min, 2 min… up to 1 h); after
  36 hours of failures the subscription is disabled.

**4. Renew it.** A subscription lasts **3 days**. Renew it before then with a `PATCH` and its current ETag (read it again
with `GET`: it changes each time a notification is sent). The `PATCH` repeats the handshake, can change
`notificationUrl` and `clientState`, and reactivates a disabled subscription.

```bash
SUB="$HOST/default/production/api/v1.0/subscriptions('0a70456c6e9545a38798155f69c2de8b')"
ETAG=$(curl -s -H "Authorization: Bearer $TOKEN" "$SUB" | jq -r '."@odata.etag"')
curl -s -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -H "If-Match: $ETAG" \
  "$SUB" -d '{"clientState": "rotated"}'
```

**5. List and delete.** `GET …/subscriptions` lists the client's own subscriptions (never other clients'),
`GET …/subscriptions('{id}')` reads one and `DELETE` with `If-Match` removes it (204).

The receiver address must be `https://` with no user or password in it. Private, loopback and link-local addresses are
rejected unless the instance allows them (`DotFoundry__Api__Webhooks__AllowPrivateNetworks=true`,
[deployment](deployment.md#environment-variables)). A set published with `WebhooksAllowed = false` cannot be subscribed
to (400). At most 200 subscriptions per client and environment.

## 10. Errors

Every error except 401 and 429 has the OData shape:

```json
{ "error": { "code": "ValidationFailed", "message": "\"Alien\" is not a valid value for type (String: Prospect, Customer, Partner, Former).", "target": "type" } }
```

`code` is stable and meant for your code; `message` is for people; `target`, when present, is the property or parameter
at fault.

When the operation found several errors before giving up ([Errors and protected work](sdk/protected-work-errors.md#collecting-errors-instead-of-stopping)),
the response is a 400 `ValidationFailed` whose `message` says how many there are and quotes the first one, and `details`
lists all of them, each with its `code`, `message` and, for a property, `target`. Nothing was saved:

```json
{ "error": { "code": "ValidationFailed", "message": "2 errors were found and nothing was saved. The first one: Line 10000 has no project. (DF0560)",
  "details": [
    { "code": "ValidationFailed", "message": "Line 10000 has no project.", "target": "ProjectCode" },
    { "code": "ValidationFailed", "message": "Line 20000 has no hours.", "target": "Hours" } ] } }
```

| Status | `code` | When | What to do |
| --- | --- | --- | --- |
| 400 | `BadRequest` | Unknown property (`'colour' is not a property of account.`), invalid JSON, an unsupported query option or `$filter`, an id that is not a GUID, a duplicate key (`Account 'NW-1000' already exists.`), a business error from the table or the action, an action that asks the user a question (`DF0204`) | Fix the request; the message says what is wrong |
| 400 | `ValidationFailed` | A value fails the field's validation: wrong type, enum member that does not exist, text too long, a read-only property (`openPipeline is read-only.`), the table's or the action's own checks | Fix the property named in `target` |
| 400 | `BatchTooLarge` | A `$batch` with more than 100 operations | Split it |
| 401 | (no body) | No token, or it expired; the response carries `WWW-Authenticate: Bearer` | Get a new token |
| 403 | `Forbidden` | The client's roles cannot run the API page, the table operation or the action; the environment is not among the client's; the client belongs to another organization (`DF0357`) | Give the client a role with the right permission sets, or allow it the environment |
| 403 | (no body) | The token was issued before the client was deleted or changed (`DF0394`), or its credential was revoked or expired (`DF0556`), in the server log | Get a new token with a current secret |
| 403 | `SessionClosed` | An administrator closed the call while it was running ([Active sessions](environments.md#active-sessions)); what it had not saved was discarded (`DF0660`) | Ask before repeating it |
| 404 | `NotFound` | The environment, API, company, set, row or action does not exist (or the subscription belongs to another client) | Check the address against the service document and `$metadata` |
| 405 | `MethodNotAllowed` | The set does not allow inserting, changing or deleting; a method other than `POST` on an action; `PUT` or another method the API does not use (this one with no body) | Use the operations the API page allows |
| 412 | `PreconditionFailed` | The `If-Match` ETag is old: someone changed the row after you read it | Read the row again and retry with its new ETag |
| 415 | `UnsupportedMediaType` | A body that is not `application/json`; a `multipart/mixed` `$batch` | Send JSON with `Content-Type: application/json` |
| 424 | `FailedDependency` | Inside a `$batch`: an operation in `dependsOn` failed | Look at the operation it depends on |
| 428 | `PreconditionRequired` | `PATCH` or `DELETE` without `If-Match` | Send the row's ETag (or `*`) |
| 429 | `DF0387` | The client exceeded its requests per minute (`DotFoundry:Api:RequestsPerMinute`, 600 by default) | Wait the seconds in `Retry-After` and retry |
| 500 | `InternalError` | An unexpected error in the extension's code | Report it to whoever runs the instance; the message carries an id for the server log |

The API never answers **409**: a duplicate key is a 400 `BadRequest` and a concurrent change is a 412. A 429 response
is `{"error": {"code": "DF0387", "message": "Too many requests from this API client; try again later. (DF0387)"}}` with
the `Retry-After` header.

## A complete client in C#

The same steps with `HttpClient` and `System.Text.Json` (.NET 8 or later), without extra packages:

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

using var http = new HttpClient { BaseAddress = new Uri("https://erp.example.com/") };

// 1. Token (client_credentials). It lasts 10 minutes: request a new one when it expires.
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

// 2. The company id.
const string api = "default/production/api/northwind/crm/v1.0/";
var companies = await http.GetFromJsonAsync<JsonObject>(api + "companies");
var companyId = companies!["value"]!.AsArray().First(c => c!["name"]!.GetValue<string>() == "Main")!["id"]!.GetValue<string>();
var company = $"{api}companies({companyId})/";

// 3. Read every page of a filtered query.
var url = company + "accounts?$filter=" + Uri.EscapeDataString("type eq 'Customer'") + "&$select=number,displayName";
while (url is not null)
{
    var page = await http.GetFromJsonAsync<JsonObject>(url);
    foreach (var account in page!["value"]!.AsArray())
        Console.WriteLine($"{account!["number"]} {account["displayName"]}");
    url = page["@odata.nextLink"]?.GetValue<string>();
}

// 4. Create, then change with the ETag.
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

// 5. Bound action with a parameter (204 No Content).
var opportunities = await http.GetFromJsonAsync<JsonObject>(company + "opportunities?$filter=closed eq false&$top=1");
var opportunityId = opportunities!["value"]![0]!["id"];
var lost = await http.PostAsJsonAsync($"{company}opportunities({opportunityId})/DotFoundry.markLost", new { closedOn = "2026-12-01" });
lost.EnsureSuccessStatusCode();
```

In a real integration, register the `HttpClient` with `IHttpClientFactory`, cache the token until shortly before
`expires_in`, retry 429 after `Retry-After` and 412 after reading the row again.

## See also

- [API pages (OData v4)](sdk/api-pages.md): how an extension publishes an API page, its fields, parts
  and actions.
- [Queries](queries.md): a query published as an API page is read-only (`GET` only).
- [Security](security.md#api-clients): API clients, tokens and permissions.
- [MCP server](mcp.md): the same API pages as tools for agents, with the same API clients.
- [Error codes](errors.md): the `DF` catalog.
