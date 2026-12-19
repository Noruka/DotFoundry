# API pages

**English** · [Español](../es/sdk/api-pages.md)

An `ApiPage<T>` class with `[ApiPage]` publishes a table over OData v4 for integrations (BI, Power Automate, another ERP). Only
what `Build` declares is exposed, with the name it is given; a whole table is never exposed by default. This page is
about publishing one; to call it from an integration (token, reading, writing, actions, `$batch`, webhooks, errors), see
[Calling API pages](../api.md).

```csharp
[Page, ApiPage(Publisher = "northwind", Group = "crm", EntityName = "account", EntitySetName = "accounts")]
public class AccountApi : ApiPage<Account>
{
    protected override void Build(ApiBuilder<Account> api)
    {
        api.Field(a => a.No).Name("number");       // by default, the property name in camelCase
        api.Field(a => a.Name).Name("displayName");
        api.Field(a => a.Type);                    // enum: travels as the member name
        api.Field(a => a.OpenPipeline);            // calculated: read-only
        api.Field<AccountSupport, SupportTier>(s => s.SupportTier);   // field of a table extension
        api.Part<ContactApi>("contacts").Link<Contact>(c => c.AccountNo, a => a.No);
    }

    [PageAction("Mark as won", Permission = "Modify"), ServiceEnabled]
    public Task MarkWon(Account account, ActionContext<Account> context) => ...;
}
```

- **Address**: `/{tenant}/{environment}/api/{publisher}/{group}/{version}/companies({id})/{entitySetName}`. `tenant` is the
  code of the environment's customer and `environment` its name (`/default/production/api/northwind/crm/v1.0/...` in development);
  `companies` lists the environment's companies with their `id`. `Version` defaults to `v1.0` (or `vX.Y`, `beta`).
- **Key**: always `id`, the row's `SystemId`: `accounts(01a1...)`. It comes first and is read-only.
- **Reading**: `$filter` (comparisons, `and`/`or`/`not`, `null`, `contains`, `startswith`, `endswith`, `in`; text is
  case-insensitive, like the list), `$orderby`, `$select`, `$expand` of the parts (with no nested options), `$top`,
  `$skip` and `$count=true`. Each response returns at most `PageSize` rows (100 by default) and `@odata.nextLink` to
  continue. Without `$orderby` or `$skip`, the read goes in `id` order and the link continues with `$skiptoken=<last id>`
 : reading page 500 costs the same as the first one and no rows are skipped or repeated if others are inserted
  in the meantime. With `$orderby` or `$skip`, the link uses `$skip`. Each client has a limit of requests per minute
  (`DotFoundry:Api:RequestsPerMinute`, 600): beyond it, 429 with `Retry-After` (`DF0387`). `$metadata` gives the CSDL (namespace `DotFoundry`) and the route root, the service document.
- **Writing**: `POST` on the set (or on a row's navigation, `accounts({id})/contacts`, which fills in the links),
  `PATCH` and `DELETE` on `set({id})` with `If-Match` (the `@odata.etag` returned by the read, or `*`): without it, 428;
  if the row changed, 412. Each property is validated as on the card (`OnValidate`, the `OnAfterValidate` subscribers), in
  the page's order; then the hooks and the number series run just as when saving from the UI. An unknown or read-only
  property is a 400 error with the property in `target`. `InsertAllowed`, `ModifyAllowed` and
  `DeleteAllowed = false` respond 405. A `PATCH` that changes a key field [renames](relations.md#renaming-records) the
  row after saving the rest, in the same transaction; on a table that cannot be renamed it is a 400 error.
- **Deep insert**: the `POST` of a row can carry the rows of its parts as arrays named after the
  part (`{"displayName": "...", "contacts": [{...}, {...}]}`). Everything goes in one transaction: the row first (with its number series
  or auto-increment already set), then each part with the links filled in, including parts of parts; if one fails, nothing
  is left. The validation of each property sees what has already been written to it. The part needs `InsertAllowed`. The
  response (201) returns the row with the inserted parts. `TableService.InTransactionAsync` is what supports it.
- **Actions**: a `[PageAction]` method with `[ServiceEnabled]` that acts on a row is published as a bound action:
  `POST .../opportunities({id})/DotFoundry.markWon` (204). It runs as on the page: permission, `Enabled`, transaction.
  Its options ([Actions that ask for data](actions.md#actions-that-ask-for-data)) are its parameters, in camelCase and optional:
  `POST .../DotFoundry.markLost` with `{"closedOn": "2026-10-01"}`; each one is validated as in the dialog and those that do not
  arrive keep their default value. A parameter the action does not have is a 400. An action that calls
  `context.Hyperlink(url)` responds 200 with `{"value": "url"}` instead of 204 (that is how it returns the link of an
  [embedded page](public-embedded-pages.md#embedded-pages)).
- **Permissions**: the token belongs to an M2M client (`client_credentials`, [security](../security.md)); its roles decide. It
  needs to be able to run the API page (`Execute` in the permission set) and the table permissions for each operation;
  otherwise, 403 with `{"error":{"code":"Forbidden",...}}`.
- Compiler errors: `DF0086` (names, version, sets repeated in a route, invalid parts and actions).
- **`lastModifiedDateTime`**: every entity carries it, read-only and last, with the row's
  `SystemModifiedAt`; it lets you read only what changed (`$filter=lastModifiedDateTime gt ...`). If the
  page already publishes `SystemModifiedAt` (under that name or another), it is not repeated. No other field can be named that
  (`DF0086`).
- Sample: `tests/Fixtures/Northwind.Crm/Pages/` (`AccountApi.Page.cs`, `ContactApi.Page.cs`, `OpportunityApi.Page.cs`) (`accounts`, `contacts`, `opportunities` with `markWon` and `markLost`); walkthrough
  `tests/e2e/api.mjs`.

```bash
TOKEN=$(curl -s https://host/connect/token -d grant_type=client_credentials -d client_id=... -d client_secret=... -d scope=dotfoundry | jq -r .access_token)
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies"
curl -s -H "Authorization: Bearer $TOKEN" "https://host/default/production/api/northwind/crm/v1.0/companies(<id>)/accounts?\$filter=type eq 'Customer'&\$expand=contacts"
```

## Batches and webhooks

Every API also accepts `$batch` requests (up to 100 operations, with atomic groups) and change subscriptions
(webhooks) without declaring anything: see [Several operations in one request](../api.md#8-several-operations-in-one-request-batch)
and [Be notified of changes](../api.md#9-be-notified-of-changes-webhooks). On the publishing side:

- `[ApiPage(..., WebhooksAllowed = false)]` turns off subscriptions to a set; asking for one is a 400.
- Notifications cover every change saved to the table, from the UI, the API, a job or extension code, once the
  transaction commits. A change in a table extension is a change of the base row.
- Receivers on private networks are rejected unless the instance sets
  `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` ([deployment](../deployment.md#environment-variables)).
- The *API subscriptions* page (`Ctrl+K`, Administration) lists the environment's subscriptions with their status,
  attempts and last error; from there they can only be deleted, the client creates them.
