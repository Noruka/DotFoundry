# Security: users, M2M clients and permissions

**English** · [Español](es/security.md)

The platform has its own authentication and permissions through permission sets. Everything lives in the `src/DotFoundry.Security` project and in the `dotfoundry_security` schema of the same PostgreSQL database.

## What there is

| Piece | What it does |
| --- | --- |
| Local users (ASP.NET Core Identity) | Email, password of at least 12 characters and **user code** (`ADMIN`, `EVA`, see below). Ten failed attempts lock the account for five minutes, and twenty from the same IP address in 15 minutes throttle it (`DF0390`). A password set by an administrator is changed at the first sign-in, and each person can turn on two-step verification (see "Local sign-in"). |
| External identity (optional) | `DotFoundry:Identity:Mode`: `Local` (default, own passwords) or `Oidc` (any OpenID Connect provider: Entra ID, Google, Keycloak...). With `Oidc` there are no local passwords and each person has a shadow user with their local roles. See "External identity". |
| OpenIddict | OpenID Connect server (2026-10-15). The web app is its own public client `dotfoundry-web` and signs in with **authorization code and PKCE (S256)**; API clients are **machine to machine** (`client_credentials` with a secret). Tokens are **signed JWTs (RS256)**, not encrypted; discovery at `/.well-known/openid-configuration` and public keys at `/.well-known/jwks`. |
| Permission sets | Per table: read, insert, modify, delete. Per page: execute. The `*` row is the wildcard. `SUPER` can do everything and is a system set; `LOGIN` (system) is held by every signed-in person without being assigned: open "My settings", read and change their own settings, read the profiles to choose one and see again the page notices they hid. The sets an extension declares in code (`[PermissionSet]`, see [Permission sets in code](sdk/permissions.md)) are also system sets: they are created and updated when the extension is installed. The platform declares `PAGE INSPECTION` this way (2026-11-13): read the metadata tables and open their pages (*Table Information*, *Fields*, *Page Information*, *Enum Information*, *Extension Information*…) and page inspection (`Ctrl+Alt+F1`), for a consultant or support without giving them `SUPER`. |
| Roles | They group permission sets and are assigned to users and clients. `Administrator` is a system role and carries `SUPER`. |
| Screens (`Administrator` only) | Ordinary pages of the `dotfoundry.security` system extension (2026-10-15), in Ctrl+K under "Administration": **Users**, **Roles**, **Permission sets** (with **Objects**, the installed tables and pages) and **API clients**. See "Security pages". |
| `/jobs` jobs dashboard | Requires the `Administrator` role (without a session it redirects to sign-in); outside development it is still read-only. |

## Security pages

Since 2026-10-15 the security screens are pages declared like those of an extension
(`src/DotFoundry.Security/Platform`): the assembly carries `[assembly: Extension("dotfoundry.security")]`, `AddDotFoundrySecurity` adds
it to `PlatformOptions.SystemExtensions` and the platform loads it in every environment. Its tables are virtual
([Virtual and metadata tables](sdk/virtual-tables.md#virtual-tables-and-sources)) over Identity and OpenIddict, with sources in
the `…Sources.cs` files next to them that give access to platform staff and to the owners of the environment's organization
(`SecurityHere`; except "My settings", which belongs to each user). The pages for members, platform users and API clients
are in the [Admin center](admin-center.md) (2026-11-26):

| Page | Virtual table | What is done |
| --- | --- | --- |
| **Users** / user card | `dotfoundry_security.user` (no key: its `SystemId` is the user id) | The members of the environment's organization plus anyone else who has entered the environment (platform staff), with a *Member* column. Adding one makes them a member (and creates them when the email is entered if they do not exist, except when organizations come from the identity provider); name, code, password (write-only), lock, profile, language and region; roles part with "Applies to" (*Environment* or *Organization*). Removing one takes them out of the organization, not out of the platform (someone who is not a member only leaves the list until they enter again). |
| **Roles** / role card | `role`, `role_permission_set` | Name, description and organization (empty: shared); permission sets part. `Administrator`, `Technician`, `Superuser` and `Anonymous` are system roles: they cannot be renamed or deleted. |
| **Permission sets** / card | `permission_set`, `permission_entry` | Code and name; lines per table, page or report with the object chosen from **Objects** (`object`, what is installed in the environment) or `*`. The dropdown only offers objects of the line's type and the line shows the object's caption, not its technical name (`schema.table` or full type name), which is still what is stored. System sets are read-only. |
| **API clients** / card (center) | `api_client`, `api_client_role`, `api_client_credential` | The client is created when its name is entered and shows its first secret that one time; "New credential"; organization and allowed environments; roles and credentials parts (rename, "Revoke"); *Expiring soon* view. |
| **Members** / card (center) | `organization_member` | Organization, email, name, role (*Member*/*Owner*), source (*Local*/*External*) and the first password of a new user (none with external identity). |
| **Platform users** / card (center, staff only) | `platform_user`, `platform_user_role` | All people, their organizations and their platform roles (`Administrator`, `Technician`). |
| **My settings** | `user_settings` (`SetupTable`) | Profile (in an environment), language, region and time zone of whoever opens it; "Apply" reloads the page with the language and region. |
| **My passkeys** | `my_passkey` | The passkeys of whoever opens it: name (changed with "Edit list"), when it was added and whether it is synced; delete removes one; "Add a passkey" (see "Passkeys"). |

## First administrator

At startup, `SecurityBootstrap` applies the security schema migrations, ensures `SUPER` and `Administrator` exist and creates the first administrator if these variables provide it and no user with that email exists yet:

```
DOTFOUNDRY_ADMIN_EMAIL=admin@example.com
DOTFOUNDRY_ADMIN_PASSWORD=a-long-password
DOTFOUNDRY_ADMIN_NAME=Display name   # optional
```

In development they are set by `appsettings.Development.json` (`admin@dotfoundry.local` / `Admin12345678`). Without them and without users the host starts anyway and leaves a warning in the log: nobody can sign in until they are defined.

With external sign-in (`Oidc` mode, 2026-11-26) the email is enough: the administrator is created without a password
and is linked the first time that person signs in through the provider with that verified email. If you later go back to
`Local` mode and the administrator has no password, startup sets the one from `DOTFOUNDRY_ADMIN_PASSWORD` (this is the way
out if the provider stops working).

## Where permissions are enforced

- `TableService` checks before each operation (`ListAsync`, `FindAsync`, `CountAsync` → read; `SaveAsync` → insert or modify; `DeleteAsync` → delete) and throws `PermissionDeniedException`, which the UI shows as a business error. Without registered security (tests, tools) everything is allowed (`AllowAllPermissions`); the API, webhooks, the symbol feed, the MCP server and package management instead deny everything when they find no permissions (`DenyAllPermissions`), and a host with security refuses to start if a later registration replaces the current user, the permissions, the page action authorizer or the Admin center access (`DF0630`, `SecurityRegistrationCheck`).
- `PageHost` does not render a page the user cannot open (`TableService.CanOpen`: execute it and, if its table has a source, the source grants access); Ctrl+K and the home page only list those they can. `ListView` hides "New" without insert permission and disables "Delete" without delete permission; `CardView` does the same with "Save" and "Delete".
- A signed-in person acts with their roles plus the `LOGIN` set (`PermissionCache.ForSignedIn`); `SecurityBootstrap` creates it and rewrites it at startup.
- An M2M client acts only with the roles assigned to it (without `LOGIN`): its token carries the role claims and `/api/me` says which tables it can read.
- A visitor without a session (who only reaches public pages, `[Page(Access = PageAccess.Public)]`) acts with the **Anonymous** system role, which `SecurityBootstrap` creates without sets: until the administrator assigns one on the role card (**Roles** page), no public page opens. Each extension declares the set its public page needs (the samples: `NW-HELPDESK-PUBLIC` inserts tickets, `NW-BOOKINGS-PUBLIC` reads services). Insert does not grant read: the visitor submits a ticket but does not see any, and a relation whose table they cannot read is entered as text (the foreign key checks it on save). The rest of the app still requires a session.

The effective permissions of a combination of roles are computed once and kept in memory (`PermissionCache`); any change to a set or a role invalidates them. A change to a user's roles renews their security stamp: their cookie is re-evaluated on the next validation (every five minutes at most) and the session continues with the new roles. An already open Blazor circuit is checked against the database every minute (`RevalidatingIdentityStateProvider`, 2026-12-03, audit S-03): a deleted or locked user, or one whose stamp changed, loses the session without waiting for a reload, and the circuit's permissions are recomputed when a set or a role changes (`PermissionCache.Version`). Without identity, `ICurrentUser` is anonymous: only platform scopes (`EnvironmentRuntime.CreateScope`, `ScopeIdentity.IsSystem`) act as the system.

## Permissions in code

Since 2026-12-03 (item 1.1 of the review) extension code does not bypass permissions: an action, a subscriber,
a job or a table hook reads and writes with the permissions of **whoever acts** plus the **indirect** ones it declares. Before,
`TableService` checked and `IDataContext` did not, so a "read-only" button could write to any table.

- **Frames.** When calling extension code the platform opens a frame (`DotFoundry.Data/CodeFrame`):
  `PageActionRunner` per action, `EventDispatcher` per subscriber, `ExtensionJobRunner` per job and `EntityHooksInterceptor`
  per table hook (`OnInsert`, `OnModify`, `OnDelete`; its indirect permissions are the table's). A nested frame replaces
  the outer one (what counts is the code that performs the operation) and inherits from it who acts. Install and upgrade steps
  open a system frame: whatever they trigger can do everything.
- **Reads.** `IDataContext.Query<T>()` (and `FindAsync`, `GetAsync`, `SetupAsync`, which rely on it) requires read on the table
  immediately, with `PermissionDeniedException`. A [declarative query](queries.md#permissions) requires read on each of its
  source tables (direct or indirect on each table); outside code, `PrincipalPermissions.Can` does the same and never
  gives a query more than read.
- **Writes.** What is pending in the `ChangeTracker` (added → insert, changed → modify, deleted → delete) is checked
  when the frame closes, when a nested one opens (with the outer one) and in `IDataContext.SaveChangesAsync`. An approved change is not
  judged again in the same unit of work. What is pending before the first frame was done by the platform, which already checked
  (`TableService` checks before saving and opens a frame for the hooks and subscribers of the save).
- **Exceptions.** `SUPER` and system processes are not checked. Platform tables (`dotfoundry.*` extensions:
  series, files, change log...) are protected by the service that uses them. A companion table uses the
  permissions of its base table. Without registered security (tests) there are no frames.

**Indirect permissions.** As when posting a document, code sometimes has to write where the user cannot write
by hand (a ledger entry, a CRM activity). Two things are needed: the code declares it with
`[IndirectPermission<T>(permissions)]` (on the method or its class, on the table for its hooks) and one of the
user's sets grants that permission as **indirect** (*Indirect* column of the set line; in code,
`PermissionSetBuilder.Indirect<T>(…)`; `indirect_permissions` column of `permission_set_entry`). The declaration alone grants
nothing, so the administrator stays in charge; the indirect permission alone is not valid outside that code either (neither from the
page nor from the API). Direct permissions also count as indirect. `IPermissions.Indirect(type)` gives the indirect permissions of whoever
acts and `IPermissions.Effective(type)` what the currently running code can do. An `[IndirectPermission]` on something that is not
an installed table, or without permissions, is `DF0124`. Sample: the helpdesk's `TicketEvents` reads accounts and SLA policies for the
public form visitor, who can only insert tickets (`NW-HELPDESK-PUBLIC` carries those reads as indirect).

## Outbound calls from extensions

An extension does not create its own `HttpClient` (validation rejects it, `DF0121`): it asks for `IOutboundHttp` (2026-12-03, item
3.4 of the review) or `IHttpClientFactory`, and can call any public host without declaring it (2026-12-16: the list of
declared hosts, `[assembly: OutboundHost]` and its `DF0127`, was removed). The client returned by `CreateClient()`
(`DotFoundry.Runtime/Http/OutboundHttpService`) only goes out over HTTPS, without a user or password in the address and
without cookies, and it rejects private, *loopback*, link-local and cloud metadata addresses, also if the name resolves to
one (the same defense as webhooks). The check runs on every connection, so it also covers the redirects it follows (at most
five, never from HTTPS to HTTP); that is why `new HttpClient()` stays forbidden: its own handler would skip the check and
reach the server's internal network, the database or another environment. It also ignores `HTTPS_PROXY`/`HTTP_PROXY`: through a proxy the connection would go to the proxy's address and the check would not see the real destination (the same for webhooks and package feeds). It limits time and response size and logs each
call in the log (host, path, status, duration). What is rejected is `OutboundRequestDeniedException` (`DF0126`). Settings in
`DotFoundry:Outbound` ([deployment](deployment.md)). The secrets it uses (an API key) go in a `[Secret]` field of its
setup table, encrypted with Data Protection.

**Private network allow-list** (2026-12-16). To reach a service on the internal network (a MinIO or a NAS for a
[file store](file-storage.md), an internal API), platform staff list it on the Admin center's *Private network* page
(`/admin/private-network`, control plane table `private_network_rule`): an IP address, a CIDR range or a host name
(`*.example.internal` for its subdomains), for every environment or for one. A connection to a private address goes ahead
only if the host name is listed or every private address it resolves to is inside a listed address or range; loopback
and link-local addresses (the cloud metadata service) are never allowed, and an entry that includes them is rejected
(`DF0516`). An environment with entries gets its own connection pool, so a connection opened for it is never reused by
another environment. Every process reads the list again within 30 seconds (`PrivateNetworkRules`).

## Public pages: limits

A public page has no user to hold accountable, so it is limited by IP address (`PublicPageOptions`, section `DotFoundry:PublicPages`): 60 opens per minute (ASP.NET Core policy `dotfoundry-public`, responds 429) and 5 form submissions every 10 minutes (every attempt counts, including a rejected one). Inside the circuit there is no `HttpContext`: `App.razor` passes the IP of the request that opened it (`VisitorAddress`). The form goes through Blazor's interactive circuit, which is already bound to the page that opened it, instead of a POST with an antiforgery token.

## How an extension asks about permissions

`IPermissions` (in `DotFoundry.Sdk`, namespace `DotFoundry.Security`) is resolved by injection in any scope and is the extension point for business code and page actions:

```csharp
public sealed class ArchiveCustomers(IPermissions permissions)
{
    public void Run()
    {
        permissions.Require<Customer>(TablePermission.Modify | TablePermission.Delete);   // throws PermissionDeniedException
        if (permissions.CanRun(typeof(CustomerCard))) { /* open the card */ }
    }
}
```

`ICurrentUser` (in `DotFoundry.Extensions`) says who acts: `UserId` (user or client), `DisplayName`, `Principal` (claims) and `Roles`. A Hangfire job acts as the system user, with all permissions (except a background report, which acts as whoever requested it).

### Page actions

An action declares the permission it needs in its attribute (`[PageAction(Permission = "…")]`). `ActionPermissions.IsAllowed(permissions, page, permission)` translates that text into RBAC permissions; several are separated by commas and all are required:

- `Read`, `Insert`, `Modify`, `Delete`: that permission on the page's table.
- `acme_customers.customer:Modify` (or `Read|Delete`): permissions on another table, by its physical name.
- `page:Acme.Customers.CustomerCard`: execute another page.

Without a declared permission (2026-12-03, audit S-02), an action in the *Process* area requires `Modify` on the page's table and the others (*Navigation*, *Reports*, *Related*) `Read` (`PageActionMetadata.EffectivePermission`); a *Process* action that only reads declares `Permission = "Read"`. `PermissionActionAuthorizer` (in `DotFoundry.Security/Services`) is the runtime's `IPageActionAuthorizer` when security is registered: `AddDotFoundrySecurity` puts it in place of `AllowAllActions`, so the UI does not render and the runtime does not run an action that `ActionPermissions.IsAllowed` rejects. The sample uses it in `CustomerList.Block` (`Permission = "Modify"`): a read-only user does not see the button.

### Reports

Running a report is its own entry in a permission set (*Report* type, full class name or `*`);
in code, `Report<T>()` or `AllReports()` of the `PermissionSetBuilder`. `IPermissions.CanRunReport` checks it
(Ctrl+K, reports area, request and `IReportRunner`) and the data is read with the permissions of whoever runs it. A background
report runs in a Hangfire job **as the user who requested it**, not as the system: `UserImpersonation`
creates their principal with Identity and leaves it in `ScopeIdentity`; a deleted or locked user leaves the request as failed.
`LOGIN` gives everyone the *Report Inbox*. See [reports](reports.md#permissions).

### Change log

The change log is an ordinary table for permissions: reading `dotfoundry.change_log_entry` gives the *Change Log
Entries* list and the FactBox of the pages that show it. The system sets are `CHANGELOG-VIEW` (read it) and
`CHANGELOG-ADMIN` (also *Change Log Setup*: retention and "Delete old entries"). Nobody can insert, change or delete
an entry from the application (the table hooks prevent it, also for SUPER); old entries are only removed by
retention. A field that a page renders as a password is recorded masked (`***`). See
[Change log](sdk/change-log.md).

### Outgoing email

Enqueuing an email (`IEmail`) does not require table permissions: the outbox belongs to the platform, like number series. The pages do:
`EMAIL-VIEW` reads the outbox and its attachments and can retry and cancel; `EMAIL-ADMIN` also manages mailboxes and
*Email Setup*. The SMTP password and the Graph client secret are `[Secret]` fields (encrypted, never sent back to the
card). An email's HTML is sanitized on enqueue. See [Outgoing email](email.md).

### Job queue

The `JOBQUEUE` system set grants everything on entries, their parameters and categories, and read on the log, which
only the platform writes. An entry runs **as whoever set it to ready** (or enqueued it with `IJobScheduler`), with their
permissions and the indirect ones the job declares; those created by installation run as the system. If that user no longer
exists or cannot sign in, the run fails and the entry must be set to ready again. See [Job queue](job-queue.md).

### Active sessions

The `SESSIONS` system set opens *Active sessions* and closes them: seeing the list needs Read on *Active Session* and
closing needs Delete. See [Active sessions](environments.md#active-sessions).

### Calculated fields, relations, parts and widgets

- A FlowField requires **read on the source table**: without that permission `TableService` leaves it uncalculated (its default value) and rejects sorting or filtering by it with `PermissionDeniedException` (`TableService.CanCalculate`).
- A relation (`[TableRelation]`) requires read on the related table to offer the dropdown: without that permission the card edits the field as text and the foreign key checks the value on save (`TableService.CanLookup`).
- A part (`Part<T>()`, `FactBox<T>()`) is rendered only if whoever acts can execute its page and read its table (`PageParts.Allowed`); "New" in a part requires insert and "Delete" requires delete, as in any list.
- A Role Center widget is rendered and offered in "Add widget" only if its table can be read (`WidgetDataService.CanShow`); its data goes through the same checks as `TableService`; clicking a widget only opens pages that can be executed, and a link to a page without execute permission does not appear (`WidgetNavigation`, `LinksWidgetView`).
- Each user's profile (home Role Center) is assigned by the administrator on their card (**Users** page, "Profile" field); the user can change it from the home page or in "My settings".
- **Who appears on the Users page.** The first time someone opens an environment (`MainLayout`), `EnvironmentUsers`
  writes their row in `dotfoundry.environment_user`, whoever they are: a member of the organization or platform staff
  (`Administrator`, `Technician`) who enters every environment. The **Users** page lists the members plus those rows, so
  staff can be given a profile there too. The row grants nothing: who can enter and what they can do still come from
  membership and roles.

## API clients

On the **API clients** page a client is created by entering its name on the new card, and roles are given to it in its part. All are machine to machine: the card shows the `client_id` and the secret of its first credential **only once**, right when it is created (only the hash is stored); "New credential" adds another secret ([Credentials and rotation](#credentials-and-rotation)). Getting a token and using it:

```bash
curl -s https://erp.example.com/connect/token \
  -d grant_type=client_credentials -d client_id=integration-xxxx -d client_secret=... -d scope=dotfoundry
curl -s https://erp.example.com/api/me -H "Authorization: Bearer <access_token>"
```

The token is a JWT signed with RS256 (`kid` header from the keys at `/.well-known/jwks`, issuer the public address with a trailing `/`) and carries as claims the client id (`dotfoundry:client_id`), its name, its roles, the credential whose secret got it (`dotfoundry:credential_id`) and, if restricted, its environments; the scope is `dotfoundry`. It lasts ten minutes and carries the client's concurrency stamp (`dotfoundry:client_stamp`): deleting the client or changing its roles or environments invalidates already issued tokens within at most 30 seconds (403, `DF0394`; `ActiveApiClients`, audit S-13), and so does revoking its credential (403, `DF0556`). Each client has a limit of `DotFoundry:Api:RequestsPerMinute` requests per minute (600; 429 with `Retry-After`, `DF0387`). An M2M client can only use `client_credentials`: requesting `/connect/authorize` with it returns 400.

**A client's organization** (2026-11-26). API clients are in the Admin center and each one belongs to an organization (`dotfoundry:organization` property of the OpenIddict application, `dotfoundry:organization` claim of the token): it only enters that organization's environments (`ApiService`, `DF0357`) and only platform staff and its owners see it. Without an organization it belongs to the whole platform and only staff create it.

**A client's environments.** On the client card, *Environments* limits which environments (`organization/environment`) its token reaches; empty, all those of its organization. It is stored in the OpenIddict application properties (`dotfoundry:environments`) and the token carries it as `dotfoundry:environment` claims; `ApiService` responds 403 if the `/{tenant}/{environment}/api/...` route is not one of them. This way a test client does not touch production even if it has the same roles. The protected API endpoints require the `SecurityDefaults.ApiPolicy` policy (OpenIddict token); `/api/me` is the template, and the OData API pages (`/{tenant}/{environment}/api/...`, [API pages](sdk/api-pages.md)) use it: the client needs roles with permission to execute the API page and the table permissions for each operation. The [MCP server](mcp.md) of each environment (`/{tenant}/{environment}/mcp`) uses the same policy and the same checks: an agent connects with an API client's token and can do what the client can.

**Subscriptions (webhooks).** Only an M2M client can subscribe ([Calling API pages](api.md#9-be-notified-of-changes-webhooks)); each subscription belongs to its `dotfoundry:client_id` and only that client sees, renews or deletes it (the others respond 404). Creating one requires being able to execute the API page and read its table; a notification only says which row changed, never its data, so the client re-reads it with its token and its permissions. At most 200 per client and environment. Defense against SSRF: the receiver is `https://` (`http://` only in development or with `DotFoundry__Api__Webhooks__AllowHttp=true`), without credentials in the URL; a private, *loopback*, link-local (including cloud metadata, `169.254.169.254`), carrier-grade NAT or multicast address is rejected on creation if it is literal and on connect if the name resolves to one (the `HttpClient` resolves and checks in its `ConnectCallback`, so a later DNS change does not get through either); redirects are not followed. `DotFoundry__Api__Webhooks__AllowPrivateNetworks=true` allows it for an ERP on the same network (2026-11-13). Each notification is signed (2026-12-03, audit S-08): `X-DotFoundry-Timestamp` (Unix seconds) and `X-DotFoundry-Signature` = `v1=` and the hexadecimal HMAC-SHA256 of `{timestamp}.{body}` with the `signingSecret` returned when the subscription is created (only then; it is stored encrypted). The receiver recomputes the signature over the body as is, compares it in constant time and discards notifications older than five minutes. An IPv6 address that carries an IPv4 inside (Teredo, NAT64 `64:ff9b::/96`, 6to4 `2002::/16`) is judged by the IPv4.

**Extension galleries.** NuGet galleries ([galleries.md](galleries.md)) are configured by platform staff (the shared ones) or by the owner of an organization (their own). Their password or token is encrypted with Data Protection, never returns to the UI and is only sent to the gallery's index server. The same defense against SSRF as webhooks: `https://`, no credentials in the URL and no private networks unless `DotFoundry__PackageFeeds__AllowPrivateNetworks=true`. Installing from a gallery means running its code on the server: the public one can only be enabled by platform staff and every installation goes through validation and through whoever administers the environment.

**Symbol feed.** Each environment's symbol feed ([debugging.md](debugging.md)) serves the installed extension packages to M2M clients. It is the only endpoint that also takes HTTP Basic with the client id and secret (`SecurityDefaults.ClientBasicScheme`, policy `SecurityDefaults.SymbolFeedPolicy`), because NuGet cannot send a token; the identity is the one the client's token would carry, so its environments, organization and stamp apply. A wrong secret is logged and answered 401. Besides the environment, the client needs a role that can open the *Symbol packages* page (`DF0431`): the feed hands out extension code, which may be private. An extension that declares `ShowMyCode = false` is served only as a reference package (signatures without method bodies or symbols), so not even an allowed client gets its code.

**Debug sessions.** Debugging never attaches a debugger to the process; a debug session records only the executions it targets ([debugging.md](debugging.md)). Opening one needs permission to open *Debug sessions*, and recording other users, API clients or jobs needs *Active sessions* (`DF0433`). Platform staff who are not members of an organization need an owner's consent in *Debug Setup*, which lasts 24 hours. The `DotFoundry-Debug` header is a random token compared in constant time and only accepted from the session's owner or client (`DF0437`). Snapshots can hold business data: they are encrypted with Data Protection, only their owner downloads them (`DF0436`), they are deleted after 7 days, secrets and secret-looking members are masked, SQL parameter values are never recorded and *Record Table Values* can limit table rows to their key. A production environment is only instrumented in debug mode, which turns itself off after 24 hours. Live debugging, which stops executions at a debugger's breakpoints, is only available in sandboxes (`DF0450`): the debugger attaches with the session's token over a WebSocket that asks for no other sign-in, only reads recorded values, and at most 2 executions per environment and 10 per instance stop at once, each continuing by itself after 10 minutes (`DF0451`, `DF0452`).


### Credentials and rotation

A client has up to **10 active credentials** (`api_client_credential` in the security schema): each is one secret with
its own name, expiry and revocation, so a secret is replaced without downtime: "New credential", deploy the new secret,
then "Revoke" the old one.

- **New credential** (client list and card) asks how long it lasts (90 days, 6 months, 1 year or 2 years, up to the
  maximum in [Sign-in settings](#sign-in-settings), 2 years by default) and shows the secret once in a dialog. The other
  credentials keep working. The client's first credential, created with it, lasts a year (or the maximum, if shorter).
  An eleventh active credential or a longer lifetime gives `DF0557`.
- **Credentials** part of the card: name (editable), status (*Active*, *Expiring Soon*, *Expired*, *Revoked*), expiry,
  last use (to the minute), who created it and when, and revocation. **Revoke** stops the secret at once and the tokens
  it got within 30 seconds (403, `DF0556`).
- **Checking a secret.** The OpenIddict application manager (`DotFoundryApplicationManager`) checks the `client_secret`
  against the client's active credentials, with the same hash OpenIddict uses, instead of the application's single
  secret; the symbol feed's HTTP Basic access (`ClientBasicAuthenticationHandler`) does the same. A secret of a revoked
  or expired credential gets `invalid_client` and the reason goes to the log (`DF0556`).
- **Expiry notice.** Every day at 06:00 UTC a job emails the credentials that expire within 14 days, once each, with the
  *API credential expiring* template of the [instance email](email.md#instance-email): to the owners of the client's
  organization, or to the platform administrators for a platform client. The *API clients* list has the *Active
  credentials* and *Expiring soon* columns and an *Expiring soon* view.
- **Upgrading.** The `ApiClientCredentials` migration turns each client's existing secret into a credential named
  *Initial* without expiry, with the same hash: no client stops working. Tokens issued before the upgrade carry no
  credential and only last their ten minutes.

## External identity: any OpenID Connect provider

With `DotFoundry__Identity__Mode=Oidc` (2026-11-26) the web app signs in at any OpenID Connect provider configured
only with the `DotFoundry:Identity:Oidc` section (`OidcIdentityOptions`), without compiling anything. The provider only says who
the person is: roles, permission sets, organizations and members stay in the platform and are managed in the
[Admin center](admin-center.md), as in `Local` mode, unless organizations come from a claim (below). The API is still
only for M2M clients of the platform's own OpenIddict. `PrincipalPermissions` leaves without permissions anyone who does
not belong to the environment's organization (`IEnvironmentMembership`, `DF0330`), in every mode.

| Key (`DotFoundry:Identity:…`) | Default | What for |
| --- | --- | --- |
| `Mode` | `Local` | `Oidc` turns on this mode |
| `Oidc:Authority` | (required) | The provider's issuer; its configuration is read from `/.well-known/openid-configuration`. `https://` except in development |
| `Oidc:ClientId` | (required) | The web application registered with the provider |
| `Oidc:ClientSecret` | empty | Its secret: user-secrets locally, a secret variable in Coolify. Empty, a public client (always with PKCE S256) |
| `Oidc:Scopes` | `openid profile email` | The scopes requested; `openid` is always included |
| `Oidc:DisplayName` | `Single sign-on` | The provider's name on the sign-in screen ("Sign in with …") and in messages |
| `Oidc:NewUsers` | `Existing` | `Existing`: only those who already have a user can sign in (linked by their verified email). `Create`: also the rest, with a user without roles |
| `Oidc:AllowedEmailDomains` | empty | If it has values, only emails from those domains can sign in (`example.com`) |
| `Oidc:TrustEmail` | `false` | Treats the email as verified even if the provider does not send `email_verified` (Entra ID does not send it). Never valid for linking a staff member (`Administrator`, `Technician`): see "Staff and email" |
| `Oidc:SignOutAtProvider` | `true` | Signing out also ends the provider session if it publishes `end_session_endpoint` (Google does not publish it) |
| `Oidc:Claims:Subject`, `Email`, `EmailVerified`, `Name` | `sub`, `email`, `email_verified`, `name` | The `id_token` claims that are read. In Entra ID, `oid` and `preferred_username` |
| `Oidc:Claims:Organizations` | empty | The claim with the person's organizations (see below). Empty, they are managed in the Admin center |

Without `Authority` or `ClientId` the host does not start (`DF0360`). If the provider does not respond, the host starts anyway
(`TolerantProviderConfiguration` returns an empty configuration and retries) and signing in leads to the sign-in
screen with `DF0361`. The redirect address registered with the provider is `https://<domain>/signin-oidc` and the sign-out
one is `https://<domain>/signout-callback-oidc`.

**How sign-in works.** `OidcSignIn` (in `DotFoundry.Security`) reconfigures the same usual `DotFoundry.Oidc` scheme with the
authority, the client id and the secret, code with PKCE and a normal exchange against the provider's `token_endpoint` (without
`LoopbackTokenClient`). Claims come from the `id_token` (`userinfo` is not requested): in Keycloak, the mapper must have
"Add to ID token". On return, `ExternalUsers.LinkAsync` looks up the shadow user by `AppUser.ExternalSubject`; if there is none, it
links it to the user with that verified email; if there is none either, it creates it without roles only with `NewUsers=Create`. An email
already linked to another `sub`, or belonging to an existing user but unverified, is not linked (`DF0363`); without a user, outside the
domains or locked, it is not linked either (`DF0362`). The session is the shadow's Identity cookie, so the security stamp,
the roles and `AppClaimsPrincipalFactory` do not change. The display name is refreshed on each sign-in.

**Sign-in screen.** With external sign-in `/account/login` does not ask for a password: it shows "Sign in with
…" and, if signing in failed (`?failed=DF0361`…), the reason and "Try again". A page without a session goes straight to the provider.
*Switch account* sends `prompt=select_account`.

**Second factor at the provider.** The provider handles passwords and second factors. With *Require a Second Factor at
the Provider* on in [Sign-in settings](#sign-in-settings), a sign-in whose `id_token` has no accepted `amr` value
(by default `mfa`, `otp`, `hwk`, `swk` or `fido`) is refused before linking the user, and the sign-in screen says so
(`DF0558`). Most providers send `amr` (Entra ID, Keycloak, Okta…); Google does not, so do not turn it on with Google.

**Organizations by claim.** With `Claims:Organizations` (for example `groups`), each value of the claim is `id` or `id|role`:
`id` is the organization's external id (`Customer.ExternalOrganizationId`, a GUID like Entra's `tid`) or its code, and
`role` is `owner`, `admin` (owner) or `member`. Anything that does not match an organization is ignored. On each sign-in they are
copied as members with *External* source (`MemberSource.External`): they are added, change role
and are removed according to what the provider says, and a new owner receives their default `Superuser`. A change in the
provider arrives at the next sign-in. Members, names, locks and sign-ups are then not changed in the platform
(`DF0354`); without the claim, they are.

**Passwords.** With `Oidc` the user and member cards do not show the password and the server rejects it
(`DF0364`). *Platform users* shows *External sign-in* (linked) and the **Unlink sign-in** action (platform staff
only): it forgets the `sub` and closes the sessions, to link again by email, for example when changing provider.

**Mode flags.** `PlatformIdentityOptions` distinguishes `ExternalSignIn` (`Oidc`: no passwords, *Switch account*, sign
out at the provider) and `ExternalOrganizations` (`Oidc` with the claim: read-only members). Environment membership is
always that of the organization's members (`OrganizationEnvironmentMembership`).

Examples (in Coolify, the same keys as `DotFoundry__Identity__Oidc__…`):

```json
// Entra ID, a single tenant
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://login.microsoftonline.com/<tenant-id>/v2.0", "ClientId": "<application-id>",
  "DisplayName": "Microsoft", "TrustEmail": true, "Claims": { "Subject": "oid", "Email": "preferred_username" } } } }

// Google, company accounts only
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://accounts.google.com", "ClientId": "<id>.apps.googleusercontent.com",
  "DisplayName": "Google", "AllowedEmailDomains": [ "example.com" ] } } }

// Keycloak, with organizations in an "organizations" claim (multivalued user attribute mapper, in the ID token)
"DotFoundry": { "Identity": { "Mode": "Oidc", "Oidc": {
  "Authority": "https://keycloak.example.com/realms/dotfoundry", "ClientId": "dotfoundry-web",
  "DisplayName": "Keycloak", "NewUsers": "Create", "Claims": { "Organizations": "organizations" } } } }
```

Entra ID with multiple tenants (`/common`), several providers at once and provider tokens in the API are left for
later. The walkthrough `tests/e2e/oidc.mjs` tests it against a fake provider (`tests/e2e/oidc-provider.mjs`).

## Keys and certificates

The Data Protection keys (session cookie, antiforgery, sign-in tickets) and the self-signed certificates OpenIddict uses to sign and encrypt tokens are stored in the `DOTFOUNDRY_KEYS_PATH` folder (`/app/keys`, `dotfoundry-keys` volume in the compose file). Without that variable (development) Data Protection uses its user folder and OpenIddict uses development certificates.

## Schema and migrations

The `dotfoundry_security` schema is not an extension schema: it is a classic `DbContext` with migrations in `src/DotFoundry.Security/Model/Migrations`, which `SecurityBootstrap` applies at startup. To change the model:

```bash
dotnet tool install -g dotnet-ef
dotnet ef migrations add NameOfTheChange --project src/DotFoundry.Security --output-dir Model/Migrations
```

## How sign-in works internally

The web app signs in through OpenID Connect against its own server (`FirstPartyClient`, public client `dotfoundry-web` that `SecurityBootstrap` creates or updates at startup: implicit consent, code + mandatory PKCE, scopes `openid profile email roles`, redirect addresses from the same origin as the request, so it works with any domain behind the proxy):

1. A page without a session (`RedirectToLogin`) or an unvalidated cookie sends to `/account/challenge?returnUrl=…`, which issues the challenge of the `DotFoundry.Oidc` scheme toward `/connect/authorize`.
2. Without a sign-in session (`.DotFoundry.Sso` cookie), `/connect/authorize` sends to `/account/login?returnUrl=<the authorization request>`. With `prompt=none` it responds `login_required`.
3. The sign-in screen is an interactive component and cannot write cookies: it checks the password with `SignInManager`, asks `LoginTickets` for an encrypted single-use ticket (one minute) and navigates with a full reload to `/account/signin?ticket=…`, which issues the `.DotFoundry.Sso` cookie (14 sliding days if "Keep me signed in" was checked, session-only otherwise) and returns to the authorization.
4. With the `.DotFoundry.Sso` cookie and the user's security stamp equal to the cookie's, `/connect/authorize` issues the code. A change of password, roles or user code changes the stamp and forces signing in again.
5. `/signin-oidc` exchanges the code (`LoopbackTokenClient`, a call to Kestrel's local address with the public `Host` so the issuer matches), validates the `id_token` with the server keys and creates the Identity cookie with the usual claims (`AppClaimsPrincipalFactory`: name, roles, user code).

Signing out (`/account/signout` or `/connect/logout`) deletes both cookies. `/connect/userinfo` returns the user's data according to the token's scopes. The Blazor circuit still uses the Identity cookie (`ICurrentUser` reads it), as before.

## User code

Each user has a short, unique code (`AppUser.UserCode`: uppercase letters, digits, `.`, `_`, `-`, up to 50). If it is not entered when creating the user (**Users** page), it is proposed from the email (`eva@…` → `EVA`, and `EVA2` if it already exists); earlier users receive one at startup (`UserService.EnsureCodesAsync`). It goes in the cookie as the `dotfoundry:user_code` claim and in the `id_token` as `preferred_username`; `ICurrentUser.UserCode` gives it to extensions (null for an M2M client or a process).

An extension links its records to users with `[UserCode]` on a text field (a helpdesk agent, an account's salesperson) and filters "mine" with `%me` ([Fields and validation](sdk/fields.md#user-fields-usercode-and-me)). The platform resolves it with `IUserDirectory` (in `DotFoundry.Sdk`, implemented by `UserDirectory`): the card lookup searches users by code, name or email and validation stores the code in uppercase or rejects one that does not exist.

## Environments and Admin center

Users, roles, permission sets and M2M clients live in the control plane (`dotfoundry` database, `dotfoundry_security` schema): they belong to the platform, not to each environment, so the same account can enter several environments. Since 2026-11-26 a person only enters the environments of the organizations they are a member of (`OrganizationEnvironmentMembership`; platform staff, all of them), and their roles, except platform roles (`Administrator`, `Technician`), are assigned per organization or per environment (`user_role_assignment`, `RoleAssignments`). The `AdminCenter` migration adds `user_role_assignment`, `owner_default_grant` and the organization of roles and sets. `PlatformAdminCenterAccess` replaces the runtime's `AllowAllAdminCenterAccess` and the `AdministratorPolicy` policy (`/jobs` dashboard) accepts `Administrator` and `Technician`. All the details are in [Admin center](admin-center.md).

## User language and region

`AppUser.Language` and `AppUser.Region` (`UserCulture` migration) store what the user chooses in "My settings" (`UserSettingsCard`, address `my-settings`).
On sign-in (`/account/signin`) and when they are saved (`/account/culture`, with a session) `UserCultures.Apply` writes the
culture cookie; without preferences it deletes it and the browser decides. See [Languages and regional formats](languages.md).

`AppUser.TimeZone` (`UserTimeZone` migration, 2026-11-13) stores the time zone the user chooses in "My settings"
(lookup on the `dotfoundry.time_zone` virtual table, which the `LOGIN` set allows reading); without it the browser's applies.
It decides where days, weeks and months start in charts by period (see [Time zone](sdk/role-centers.md#time-zone)).

## File preview

The PDF and image viewer (2026-11-13, `Shared/FilePreview`) requests `/{tenant}/{environment}/files/{id}?inline=1`, which requires
a session and permission to read the file's table, like the download. `FileStorage.DownloadAsync(id, inline)` only grants inline
viewing to PDFs and bitmap images (`FilePreviews`): everything else, SVG and HTML included, goes out with `Content-Disposition:
attachment` even if inline is requested, so that an uploaded file does not run anything on our domain. Every download carries
`X-Content-Type-Options: nosniff` and `Cross-Origin-Resource-Policy: same-origin`, and the inline view,
`Content-Security-Policy: frame-ancestors 'self'` (only the application itself frames it). A download that is not shown
inline goes out as `application/octet-stream`, whatever type the uploader gave, with `Content-Security-Policy: sandbox;
default-src 'none'`: an uploaded script or page can never be loaded by a page of the instance (`<script src>`) nor run if
opened (the same for files an action returns). The PDF is shown in an `iframe` pointing to that address: it is the approved exception to "Blueprint only"
(2026-10-18). With S3 and signed links, the redirect carries `inline` in the signed header.

## Embedded pages

A `[Page(Access = PageAccess.Embedded)]` page opens without a session at `/{tenant}/{environment}/embed/{page}?t=…`
(2026-11-13). The token is created by `EmbedLinks` (DotFoundry.UI, the SDK's `IEmbedLinks`) only for an API client (claim
`dotfoundry:client_id`) and is an `EmbedTicket` encrypted and signed with a time-limited Data Protection protector (purpose
`DotFoundry.Embed.v1`): environment (database), company, page, record or filters, client and roles, one hour at most. A
tampered, expired or other-environment token opens nothing.

When it is redeemed, `EmbeddedPageHost` sets the ticket's company and the client's identity in `EmbeddedPrincipal` (scoped, authentication
type `DotFoundryEmbed`): `PrincipalCurrentUser` returns it and `PrincipalPermissions` computes the permissions of the client's
roles but **only allows reading** (no insert, modify, delete or `IsSuper`). No cookie is used, so it
works in an iframe on another site even if the browser blocks third-party cookies; while the circuit stays open the page
remains visible even if the link expires.

A link opens **once** (the ticket carries an id; `EmbedRedemptions` remembers it until it expires and logs a second
opening with `DF0635`), so one copied from a browser history or a log opens nothing. The ticket also carries the client's
concurrency stamp: the link opens only if the client is unchanged, and the open page checks it every minute, so
deleting the client, regenerating its secret or changing its roles or environments closes the embedded pages it opened.

Headers (`UseDotFoundryEmbedding`): `Content-Security-Policy: frame-ancestors 'self'` plus the origins in
`DotFoundry:Embedding:AllowedOrigins`, without `X-Frame-Options` (antiforgery protection sets it), `Referrer-Policy:
no-referrer` so that the token does not leak in the `Referer`, and `Cache-Control: no-store`. The `embed` address does not write the
environment or company cookies.

## Local sign-in

In `Local` mode (2026-12-03, audit S-04) the platform is treated as production even when it is a self-hosted instance:

- **Passwords of at least 12 characters** (`RequiredLength`), with no further composition rules.
- **Change on first access.** A password set by an administrator (when creating the user or on their card) carries the `dotfoundry:must_change_password` claim: on sign-in, the screen asks for a new one, different from that one, before issuing the cookie (`DF0392`). The first administrator from the environment variables does not carry it.
- **Limit per IP address** (`LoginThrottle`): 20 failed attempts in 15 minutes from the same address throttle it (`DF0390`), in addition to the account lock after ten. Wrong passwords do not lock an account with two-step verification (a password alone does not sign in to it), so whoever knows an email cannot keep its owner out; wrong codes still do. The address is the browser's only if it comes from a trusted proxy (see "Public address and proxies").
- **Two-step verification (TOTP).** In *My settings*, *Security* group: "Set up two-step verification" shows the QR code (and the key) for Microsoft Authenticator, Google Authenticator or any TOTP app; "Turn on two-step verification" asks for a code to check it and shows ten recovery codes (each one valid once); "New recovery codes" replaces them and "Turn off…" removes it. When it is on, the sign-in screen asks for the code after the password (`DF0391`; a wrong code counts as a failed attempt). The QR issuer is the app name in effect (`DotFoundry:Branding:AppName` or the one set in the Admin center *Branding*).
- **Required for staff.** With *Require Two-Step Verification for Staff* on in [Sign-in settings](#sign-in-settings), an administrator or technician without it is shown the QR code and the key on the sign-in screen right after the password, and enters the first code to turn it on; the recovery codes follow and then the sign-in goes on. A passkey sign-in already counts as two factors.

With `Oidc` the provider does all of this.

## Passkeys

In `Local` mode each person can sign in with a **passkey** (WebAuthn, ASP.NET Core Identity's own support) instead of the
password and the two-step code:

- **Adding one.** *My settings* shows how many there are and "My passkeys" opens the list; "Add a passkey" goes to
  `/account/passkeys/new`, where the browser creates it (on the device, a security key or a password manager) after a
  name is typed. At most 10 per account and names of up to 100 characters (`DF0555`). The person gets a "passkey added"
  email if the [instance email](email.md#instance-email) is set up.
- **Signing in.** "Sign in with a passkey" on the sign-in screen asks the browser for any passkey of this site; no email
  is typed. A passkey counts as **both factors**: the browser always asks to unlock it (fingerprint, face or PIN:
  user verification `required`), so the two-step code is not asked. A locked account, a passkey of another site or
  account, or a cancelled request is rejected (`DF0554`) and counts against the per-address limit (`DF0390`).
- **Address.** The browser binds each passkey to the site's domain. The server checks the browser's origin against the
  address the screen was opened at (with `DotFoundry:PublicUrl`, the public one), exactly, and refuses frames of another
  site. Changing the instance's domain leaves the existing passkeys unusable: people sign in with their password and add
  new ones.
- **Turned off.** With *Allow Passkeys* off in [Sign-in settings](#sign-in-settings), the sign-in screen does not offer
  them and they are not accepted (`DF0555`); the stored passkeys are kept for when they are turned on again.
- **Lost device.** "Remove all passkeys" on the user card (*Users*, *Platform users*) removes them and ends the person's
  sessions; the password keeps working.

With `Oidc` there are no passkeys here: the provider decides how people sign in. The Blazor screens have no HTTP request,
so `AccountPasskeys` checks the ceremony in the circuit against the screen's address and keeps the challenge in its memory,
used once; `wwwroot/js/passkeys.js` is the browser side. The passkeys are stored in `dotfoundry_security.user_passkey`
(Identity schema version 3, `Passkeys` migration).

## Forgotten passwords and welcome links

In `Local` mode, once the [instance email](email.md#instance-email) is set up and `DotFoundry:PublicUrl` is set:

- **"Forgot your password?"** on the sign-in screen opens `/account/forgot-password`. Whatever address is typed, the
  answer is the same, so the screen does not tell who has an account. If the address belongs to a user who is not
  blocked, they get a link to `/account/reset-password` that works **once** and for **30 minutes** (by default; see
  [Sign-in settings](#sign-in-settings)). Requests are limited
  to 5 per address and 20 per IP address an hour (`DF0553`, logged only).
- **Choosing the new password** lifts a temporary lockout, confirms the email address, clears the "must change password"
  mark and ends every open session (the security stamp changes, which is also what makes the link single-use). The
  person then signs in as usual, with two-step verification if they have it, and gets a "password changed" email. An
  expired or used link says so (`DF0552`).
- **Welcome link.** A user created without a password (*Users*, *Platform users*, organization members) gets a link to
  choose one, valid for **24 hours** (by default). Without the instance email the user is still created; an administrator can set a
  password or send the link later.
- **"Send password reset link"** on the user card (*Users* and *Platform users*) sends the same link on an
  administrator's request, instead of typing a temporary password.

The templates of these emails are edited in the Admin center (*System Email Templates*). With `Oidc` none of this
applies: the provider manages passwords.

## Sign-in settings

*Sign-in Settings* in the Admin center (`/admin/sign-in-settings`, platform staff only) gathers how people sign in to
the instance. The values live in one row of `dotfoundry_security.sign_in_settings` and every node reads them with a
30-second cache (`SignInSettingsService`), so a change reaches the whole cluster within that time.

| Setting | Default | What it does |
| --- | --- | --- |
| Allow Password Reset | on | Offers "Forgot your password?" ([Forgotten passwords](#forgotten-passwords-and-welcome-links)). An administrator can still send a link from the user card |
| Reset Link Valid (Minutes) | 30 | Lifetime of a reset link, from 5 to 240 minutes |
| Welcome Link Valid (Hours) | 24 | Lifetime of a welcome link, from 1 to 168 hours |
| Allow Passkeys | on | Adding and signing in with [passkeys](#passkeys) |
| Require Two-Step Verification for Staff | off | Administrators and technicians set it up at sign-in ([Local sign-in](#local-sign-in)) |
| Require a Second Factor at the Provider | off | With `Oidc`: refuses tokens without an accepted `amr` value (`DF0558`) |
| Accepted Methods (amr) | `mfa, otp, hwk, swk, fido` | The `amr` values that count as a second factor |
| Max. API Credential Lifetime (Days) | 730 | The longest a new [API client credential](#credentials-and-rotation) can last, up to 1825 |

With `Local` the card shows the password and passkey groups; with `Oidc`, the external provider group; the API clients
group always. Until staff save the card, the defaults apply. Link lifetimes are checked against the time each link was
created, so shortening them also shortens links already sent.

## Staff and email

With an external provider, a person is linked the first time by their verified email. For platform staff
(`Administrator` and `Technician` roles) an email that only the configuration accepts (`Oidc:TrustEmail`) is not enough: the
provider itself must send `email_verified` (audit S-15, 2026-12-03), because with a provider that does not verify
emails anyone who put that email on their account would sign in as an administrator. Otherwise sign-in fails with `DF0363`.
With Entra ID (which does not send `email_verified`) the first administrator is linked by their identifier with
`DOTFOUNDRY_ADMIN_SUBJECT` (the `oid`, or the claim configured as `Subject`); the rest of the staff are given the role after
their first sign-in as a regular user.

## Public address and proxies

`DotFoundry:PublicUrl` (`DotFoundry__PublicUrl`, 2026-12-03, audit S-05) is the address through which the
platform is reached (`https://erp.contoso.com`). With it, the scheme, host and base path of each request are those, not the
ones the `Host` header says; the token issuer and the return addresses come from it. An address that is not
an absolute http(s) one prevents startup (`DF0393`). Without it, the request's address is used (development).

`X-Forwarded-*` headers are only accepted from the proxies in `DotFoundry:Proxy:KnownNetworks` (by default the private
and *loopback* networks, which cover Coolify and Docker): from any other origin they are ignored, so nobody can spoof their IP to
get around the attempt limit. In production, while the list is the default, the server log warns at startup (`DF0636`):
anything else on a private network (another container, a machine of the office network) could pose as any address. Set
it to the reverse proxy's own network (`DotFoundry__Proxy__KnownNetworks__0=10.0.1.0/24`).

## Security headers

`UseDotFoundrySecurityHeaders` (audit S-09) adds a content policy to every response: scripts only from the site
itself (`script-src 'self'`, without `unsafe-inline` or `unsafe-eval`), styles from the site and inline (Blueprint needs them),
images and fonts from the site, `data:` and `blob:`, frames from the site and `blob:` (the PDF preview), `object-src 'none'`,
`base-uri` and `form-action 'self'` and `frame-ancestors 'self'` (or the one for embedded pages). Also `nosniff`,
`Referrer-Policy: strict-origin-when-cross-origin` and a `Permissions-Policy` that turns off camera, microphone and location. The
Hangfire dashboard (`/jobs`) does not carry it (it uses inline scripts). That is why the application has no inline handlers: the
Blazor reconnection buttons are in `wwwroot/js/reconnect.js`. And that is why the web app asks OpenIddict for the code in the address (`response_mode=query`) and not with `form_post`, whose page
submits itself with an inline script the policy would block.

## Other protections

- **Sign-out.** `/connect/logout` only ends the session if it carries that session's `id_token_hint` (audit S-10): a link from another site signs nobody out.
- **Environment and company switch.** `/session/select` requires a session and only accepts an environment the user is a member of; the return address is always within the application (neither `//` nor `/\`) (audit S-11).
- **Filters in the address.** A list only accepts in the query the fields the page shows or filters (columns, filter fields, key and relations): a parameter with another field is ignored, so the address cannot be used to filter by what the page does not let you see (audit S-06; `PageRoutes.FiltersFrom`). There are no per-company or per-row permissions: the companies of an environment belong to the same organization.
- **Secret fields.** `[Secret]` on a text field stores it encrypted with Data Protection (`dfs1:…`), renders it as a password, and keeps it out of the change log, Excel and the API (audit S-07; see [data.md](data.md#secret-fields)). The page inspector shows it masked too.
- **Files without a row.** A file that is not linked to any record (what an action or an extension's code uploads) can only be downloaded by whoever uploaded it or by someone who can do everything (audit S-16).
- **Rejected credentials** (`CredentialThrottle`). Before authentication runs, an address with more than 50 rejected credentials in 15 minutes (a 401 on any request that carries an `Authorization` or `DotFoundry-Debug` header, or a refused `/connect/token`) gets 429 with `Retry-After` (`DF0631`; the host's own calls from a loopback address never count): client secrets, symbol feed passwords, API tokens and developer sign-in codes cannot be guessed at full speed, and each wrong secret no longer costs a full hash for free.
- **Jobs with identity.** A job that an extension enqueues runs as the user who enqueued it (also an M2M client) and with their permissions; if the user no longer exists, it does not run. It is enqueued when the transaction commits.

## Extensions: trusted code

An extension is .NET code that runs in-process with the platform's permissions; there is no sandbox. That is why
(2026-12-03: extensions are written and uploaded by the team's own staff):

- Only platform staff (`Administrator`) upload, validate, install, update, uninstall or delete packages, also from galleries (`DF0120`). Whoever runs a self-hosted instance is its staff.
- `dotnet dotfoundry publish` (2026-12-19) only reaches sandboxes and acts as a staff member who approved it in the browser: a hashed developer token per computer and sandbox that lasts 8 hours, only works with the key of the computer it was issued to (`DF0632`), is announced by email to every super administrator and is revocable on *Developer tokens* (`DF0520`, `DF0521`). When the instance starts environment containers, it only publishes to sandboxes in their own container (`DF0633`). See [Publishing to a sandbox from the editor](developer-publish.md).
- Validation reads the package assemblies **without loading them** (`AssemblyInspector`) and only accepts the .NET APIs of an allow-list: no internal assemblies (`DotFoundry.*` except the SDK, EF Core, Npgsql, ASP.NET Core, Hangfire, OpenIddict), files, processes, environment variables, sockets, assembly loading, code emission, reflection that invokes or native code (`DF0121`), and no calls to types or members that do not exist in what is installed (`DF0122`). See [Extension API allow-list](#extension-api-allow-list). It is a safety net for the team's own mistakes, not a boundary against malicious code.
- Extension code cannot ask the container for internal platform services (`DF0123`).
- Each environment reaches PostgreSQL with its own role, and packages never run in the control plane: see [Environment isolation](#environment-isolation).

## Environment isolation

Since 2026-12-08 an environment's code cannot reach another environment's data, nor the control plane, through the
database (`EnvironmentDatabaseRoles`, `src/DotFoundry.Runtime/Environments/`):

- **One PostgreSQL role per environment**, with the same name as its database (`dotfoundry_env_<customer>_<environment>`)
  and the comment `dotfoundry:environment`. It owns its database and everything in it, cannot sign in to any other
  database and has no `SUPERUSER`, `CREATEDB` or `CREATEROLE`. The environment's connection pool uses that role, never
  the platform's connection. `CONNECT` and `TEMPORARY` are revoked from `PUBLIC` on every database the platform
  manages: the control plane, each environment, the recycle bin and the backups.
- **The password** is 32 random bytes, generated when the role is created and stored in
  `dotfoundry_control.environment.database_password` protected with Data Protection (decision D1). If the keys are lost,
  the next start generates a new one and changes it in PostgreSQL instead of failing. Rotating it is setting the column to
  empty and restarting.
- **Migration**: on every start `EnvironmentRegistry` creates the role of each environment that lacks one, gives it the
  ownership of every schema, table, sequence, routine and type of its database and revokes `PUBLIC`. An existing instance
  is migrated on its first start with this version, with no step by hand. If that fails, the environment still starts
  with the platform's connection and the *Environments* list of the Admin center shows the warning with the reason
  (`DF0129`).
- **Deleted environments**: their role is left without sign-in (`NOLOGIN`) while the database is in the recycle bin and
  is dropped with it. Copies (`create database … template …`) get the role of the new environment.
- **The platform never works as a superuser**: a superuser ignores the roles. If the configured user is one (the
  compose's `dotfoundry` is the image's superuser), on startup, before anything else connects, the host creates or
  updates its own role `<user>_app` (`NOSUPERUSER CREATEDB CREATEROLE`, with a password derived from the superuser's with HKDF-SHA256: the same on every start, stored nowhere, and it does not give the superuser's back), gives it the control plane
  database and what the superuser owned in it and in the environment databases it still owned, makes it a member (with
  `ADMIN`) of every environment role and connects with it from then on (`EnvironmentDatabaseRoles.ApplicationRoleAsync`).
  It runs on every start and needs no step by hand ([deployment](deployment.md#database-user)). If it cannot, the host
  starts as a superuser, logs `DF0125` with the reason and shows it in the Admin center (decision D3). A user that is not
  a superuser is used as it is and needs `CREATEDB` and `CREATEROLE`.
- **The control plane takes no packages** (`DF0128`): uploading or installing a package in the `admin`
  runtime is refused, and a package registered there is not loaded. Extension code only runs inside an environment.
- **Packages cannot pass for the platform**: an assembly in a package whose name is reserved (`System`, `System.*`,
  `Microsoft.*`, `mscorlib`, `netstandard`, `DotFoundry`, `DotFoundry.*` or any library the host provides, such as
  `Npgsql`) is refused by validation instead of being taken as the package's own code, because at runtime the host's
  real assembly would answer in its place. The ids starting with `dotfoundry.` belong to the platform (its code skips
  permission checks by id), and a package that uses one is refused (`DF0121`).
- **Translations per environment**: the texts of a package's `Translations/*.json` are only used as a fallback by the
  packages of the same environment; the host's texts are shared by all ([languages](languages.md)).

## Extension API allow-list

Since 2026-12-08 validation checks the .NET APIs a package uses against an **allow-list** instead of a list of forbidden
APIs: whatever is not listed is refused (`DF0121`), so a new .NET API is closed until someone opens it. The rules are in
`ExtensionApiRules` (`src/DotFoundry.Runtime/Extensions/`) and the same file is compiled into the analyzer and the
`dotnet dotfoundry check` tool, so the three say the same thing.

- **Granularity** (decision D1): exact namespaces (`System.Collections.Generic`, not `System.Collections.*`), then
  denied types inside an allowed namespace (`System.Threading.Thread`, `System.Console`, `System.AppDomain`, the
  reflection invokers `MethodInvoker` and `ConstructorInvoker`…), namespaces
  where only some types are allowed (`System.IO`: streams, readers, writers and `Path`; `System.Net`; parts of
  `System.Runtime.InteropServices`) and denied members of allowed types (`Type.GetType(string)`, `Assembly.Load*`,
  `Activator.CreateInstance(Type)`, `MethodInfo.Invoke`, `Expression.Compile`, `StreamReader(string)`,
  `XmlReader.Create(string)`, `XDocument.Load(string)`, `X509Certificate2` file loaders…). The generic
  `Activator.CreateInstance<T>()` and `new T()` are allowed.
- **Identity, not names**: a type counts as .NET or the SDK because the reference resolves to an assembly the host
  provides (`System.*`, `netstandard`, `DotFoundry.Sdk`, the `Microsoft.Extensions` abstractions for dependency
  injection, logging and `IHttpClientFactory`), never because of the namespace a package declares. A package cannot
  bring an assembly with one of those names ([Environment isolation](#environment-isolation)).
- **Threads** (decision D3): `Task`, `Task.Run`, `Parallel` and `Task.WhenAll` are allowed; `Thread`, `ThreadPool`,
  `Timer`, `PeriodicTimer` and `ExecutionContext.SuppressFlow` are not (work that outlives the request goes to the job
  queue).
- **Regular expressions** (decision D4): `Regex` is allowed and every expression without its own timeout gets the
  instance default, `DotFoundry:Extensions:RegexTimeout` (2 seconds), so a pattern cannot block the process.
- **Unsafe code**: `Unsafe`, `MemoryMarshal` and pointers are refused in the extension's code. The IL of each method is
  read so that the helpers the compiler generates (`<PrivateImplementationDetails>`, inline arrays, collection
  expressions) may still use `Unsafe`. P/Invoke, unverifiable code and `IgnoresAccessChecksTo` are refused.
- **HTTP**: an extension can use `IHttpClientFactory` and typed clients (`services.AddHttpClient<T>()` in its
  `IExtensionStartup`). Whatever handlers it configures, the primary handler of every client is the platform's outbound
  channel, with the same rules as `IOutboundHttp` ([Outbound calls](#outbound-calls-from-extensions)). `new HttpClient()`
  stays refused.
- **While writing code**: the `DF0121` analyzer of `DotFoundry.Sdk.Analyzers` warns in the editor about the same APIs,
  only in the project that declares `[assembly: Extension]` (its test project may use files or reflection), and
  `dotnet dotfoundry check` also inspects the libraries the extension brings with it.

### Libraries the package brings: consent

A package may bring third-party libraries (its NuGet dependencies). They are inspected with the same rules. When the
only findings are in those libraries, the package is not *Invalid* but **Needs consent** (`DF0410`): the validation
report lists each library with its SHA-256 and what it uses, and platform staff can accept them all with
**Consent to libraries** (2026-12-05):

- Consent is for that **package version**: the record (`extension_package.library_consent`) keeps each assembly, its
  SHA-256 and the accepted findings, plus who consented and when. A new version asks again, and a library whose bytes
  change is not covered.
- After consenting the package is validated again; a gallery package with automatic installation is then installed.
- The extension's own assembly (the one with `[assembly: Extension]`) is never consentable, nor is a library that
  references platform internals or has a reserved name.
- Consent is stored with the package, in the environment where it was uploaded.

### Instance settings

| Setting | Default | What it does |
| --- | --- | --- |
| `DotFoundry:Extensions:Unrestricted` | `false` | `true` turns the allow-list findings into warnings (logged as `DF0412` on startup and written in the validation report): packages may use files, reflection and the rest. References to platform internals, reserved assembly names and broken references (`DF0122`) are still refused, and each environment keeps its own database role |
| `DotFoundry:Extensions:AllowedApis` | (empty) | Extra entries for the allow-list: `namespace:System.IO.Pipelines`, `type:System.IO.File`, `member:System.Type.GetType`. An entry that cannot be read stops the host with `DF0411` |
| `DotFoundry:Extensions:RegexTimeout` | `00:00:02` | Default timeout of every regular expression in the process (D4) |

As environment variables: `DotFoundry__Extensions__Unrestricted`, `DotFoundry__Extensions__AllowedApis__0`, `__1`…,
`DotFoundry__Extensions__RegexTimeout` ([deployment](deployment.md#environment-variables)).

The SDK services that replace what the allow-list closes (date formulas, CSV and fixed-width files, Excel import,
secrets, isolated storage, FTP/SFTP, and SDK wrappers around third-party libraries) come in later pull requests
(decision D5).

## Single-instance limits

DotFoundry is designed for a single process per database (audit S-12, finding 10 of the hardening report): the
catalog of loaded extensions, the per-IP attempt limit, those of public pages and the API, the sign-in
tickets, the active sessions and the change log queue live in process memory. Two replicas behind a load balancer do not
notify each other: installing on one does not change the other and each one counts its own limits. A deployment cuts open
sessions (they reconnect on their own). Scaling horizontally would require notifying model changes between processes and moving those
counters to a shared store. [Container per environment](hosting.md) does not change this: it splits environments
across processes (one per environment container), each one a single instance of its own.
