# Licensing, organizations and Dynasoft Hub

**English** · [Español](es/licensing.md)

This document covers the licenses **of the extensions** sold through Dynasoft Hub, an optional integration. The license
of the DotFoundry code (MPL-2.0) is in [`LICENSE`](../LICENSE), and what it asks of whoever runs an instance is in
[self-hosting](self-hosting.md#license-what-the-mpl-20-asks-of-you).

DotFoundry is the host, and each extension that is sold is a Hub product of its own. The Hub is the
base where products register, if they want to, to use Dynasoft licensing. Dynasoft issues the license and
checks it (2026-11-24). The approved plan is in the project document
"DotFoundry with Dynasoft Hub".

The framework **does not depend on the Hub** (2026-11-24): without it, authentication is local with OpenIddict and everything
lives in the platform, which is the open-source version. The core only knows about licenses, organizations and seats in
the abstract. Everything that talks to the Hub is in the `src/DotFoundry.Hub` project, the only one that references the
`Dynasoft.Hub.Sdk.*` SDK (`ArchitectureTests` checks it).

## Identity modes

`DotFoundry__Identity__Mode` (section `DotFoundry:Identity`, `PlatformIdentityOptions` in `DotFoundry.Security`) picks the mode:

| Mode | People | Licenses | What loads |
| --- | --- | --- | --- |
| `Local` (default) | Local ASP.NET Core Identity users; the web signs in against its own OpenIddict | None: every extension is free (`LicenseStatus.NotRequired`) | Only the core |
| `Hub` | Sign-in at the Hub; each person has a local "shadow" user with their roles and permission sets | Issued and checked by the Hub | `DotFoundry.Hub` (`AddDotFoundryHub`, `MapDotFoundryHub`) |
| `Oidc` (2026-11-26) | Sign-in at any OpenID Connect provider with shadow users, like the Hub; local or claim-based organizations ([security](security.md#external-identity-any-openid-connect-provider)) | None, as in `Local` | Only the core (`OidcSignIn` in `DotFoundry.Security`) |

The host compiles `DotFoundry.Hub` unless built with `-p:DotFoundryHub=false` (`dotnet build -p:DotFoundryHub=false`). In that case the image does not
include the Hub SDK and the `Hub` mode does nothing. In the `Local` and `Oidc` modes, `[Extension(LicenseProduct = …)]` is ignored.

## Extension products and licenses

A sellable extension declares its Hub product. The product does not have to match the extension id:

```csharp
[assembly: Extension("northwind.helpdesk", Name = "Helpdesk", LicenseProduct = "helpdesk")]
```

Without `LicenseProduct`, the extension is free. The platform's base product is
configured in `DotFoundry:Licensing:BaseProduct`.

The license of an extension in the session's environment is that of its product in the last check
(`IEntitlements.Of(id)`, `ExtensionLicense`). Its statuses (`LicenseStatus`):

| Status | Usable | When |
| --- | --- | --- |
| `NotRequired` | Yes | The extension declares no product, or there is no licensing |
| `Active`, `Trial`, `Free` | Yes, until `ValidUntil` | The Hub says so. A sandbox starts `Free` for 90 days and a production environment `Trial` for 30 days; after that, paid |
| `Pending` | No | The Hub has not decided yet (no subscription or pending activation) |
| `Expired`, `Blocked` | No | The trial ended or the subscription was deactivated |
| `Unlicensed` | No | The product is not in the response, or more than `OfflineDays` (15) days passed without a successful check (`ExtensionLicense.Offline`) |

The platform decides on its own with the last stored response (`EnvironmentLicenseSnapshot.StatusOf`), without asking
the licensor. A usable status expires when `ValidUntil` passes, and stops being valid after `OfflineDays` without a check.

### What is enforced automatically

`PrincipalPermissions` intersects the permissions of the roles with the license of the extension that owns the table, page or
report. The extension is looked up in the environment model's metadata.

- **Without a usable license**, the extension becomes read-only: its pages open and its data can be read, but nothing is
  inserted, modified or deleted, and its actions do not run (`PermissionActionAuthorizer`). The data is kept.
- **Without a seat**, if the plan is sold per seat (`DotFoundry:Licensing:SeatsFeature`, `seats-required` by default), the
  person sees nothing of the extension, as if they had no permission.
- **A system process** (platform jobs, sync, copy company, the grace period) bypasses
  licensing.

The message of a denied permission states the reason with its code (`LicensingErrors.Explain`: `DF0331`, `DF0334`, `DF0335`).

### What an extension asks

For anything that depends on a module, a feature or a plan limit, the extension receives `IEntitlements` through
injection:

```csharp
public sealed class EscalateTicket(IEntitlements entitlements, IUsageEvents usage)
{
    public async Task RunAsync(Ticket ticket)
    {
        var license = entitlements.Of("northwind.helpdesk");
        if (!license.HasModule("sla")) throw new PlatformException(T("SLA escalation is not included in your plan."));
        if (license.GetLimit("tickets") is { } limit && ticket.MonthCount >= limit) throw new PlatformException(T("…"));
        await usage.SendAsync("helpdesk.ticket.escalated", new Dictionary<string, object?> { ["tickets"] = 1 }, id: ticket.No);
    }
}
```

`IUsageEvents` measures consumption: without a licensor it only logs (`LoggedUsageEvents`). With the Hub it goes to its PostgreSQL queue
(`HubUsageEvents`, the SDK's `UsePostgreSqlOutbox`) with the customer's organization (`organizationId`, the one that matches the
event with the subscription), the environment, the customer, whether it is a sandbox and the company added, and it survives a restart.

Rules for a usage event (2026-11-26, Hub guide), the same with or without the Hub (`UsageEventTypes`, `DF0337`):

- The **type** uses lowercase letters, digits, `.`, `_` and `-`, up to 200 characters, and **starts with the product** of an
  extension in the environment (or the base product) and a dot: `helpdesk.ticket.escalated`. It is the same type that declares the
  product's consumption in the Hub catalog; if it does not match, the event is stored but does not count.
- Send **facts** (a ticket escalated, a document sent), not billable quantities: the Hub computes consumption.
- Always pass the **`id`**: a retry with the same id is a duplicate, not a second consumption. Without an id, every send counts.

System extensions and platform pages have no product: they are always free.

## Daily check (heartbeat)

`LicenseHeartbeat` (`DotFoundry.Runtime/Licensing`) sends each customer environment to the licensor (`ILicenseChecker`). It is a
daily heartbeat:

- **When**: every day at `DotFoundry:Licensing:CheckHourUtc` (4 UTC by default, job `dotfoundry:license-check` in the
  `environments` queue). Also when installing or uninstalling an extension (`ExtensionPackageService`), when creating or copying an
  environment (`EnvironmentProvisioner`) and with the *Check licenses now* action of the *Environments* page.
- **What it sends**: the environment, its customer and organization, whether it is a sandbox, the number of companies and the installed
  extensions that are not system extensions (`appId`, name, publisher, version and product).
- **Where it stores the response**: in `dotfoundry_control.environment_license` (`EnvironmentLicense`): products in JSON, signed
  token, organization, time of the last successful check and last error.
- **If it fails**: the environment keeps the last valid response. A transient failure is retried on the next pass and
  a rejection is logged with `DF0332`.

`LicensingState` (singleton) keeps in memory what was read from the control plane (licenses per environment and each
customer's organization) and is invalidated on save.

With no licensor registered (`ILicenseChecker`), none of this does anything and everything is free.

### Per-installation license of the Hub

The Hub recognizes the heartbeat with an `Identification` license of the base product:

- **Event type**: `{base product}.environment`, for example `dotfoundry.environment` (2026-11-26: it carries the
  product prefix, as the guide asks; before it was `netplatform.environment`). `DotFoundry:Hub:EnvironmentEventType` changes it.
- **Fixed value**: `$.apps[*].appId`.
- **Classifier**: `$.sandbox` (sandbox free for 90 days, production on trial for 30 days and then paid).

The event id is `environment:yyyymmdd`, so two checks on the same day do not count twice.

## Base license and grace period

Without a valid base license, the environment is kept for **30 days** and then deleted (2026-11-24;
`DotFoundry:Licensing:GraceDays`). During the grace period work goes on normally, with a notice at the top of every page
(`MainLayout`: "This environment has no valid license"). The email to the organization's owners and administrators
is sent by the Hub, not the platform.

Only a status signed by the licensor opens the grace period: `Expired` or `Blocked` of the base product (`LicenseHeartbeat.GraceUntil`).
Neither `Pending`, nor a communication failure, nor the product missing from the response deletes an environment. The grace period is
stored in `dotfoundry_control.environment.license_grace_until` (`DF0336` in the log when it opens), closes on its own when the
license becomes valid again, and the `dotfoundry:license-grace` job (one hour after the heartbeat) deletes the environments whose date has passed
with `ControlPlaneService.RequestDeleteAsync`.

## Organizations, people and seats

- **Organization = platform customer.** `dotfoundry_control.customer` has `external_organization_id` (the id of the
  organization in the Hub, unique) and `blocked`. A customer created by the Hub has the organization's GUID as its code.
  Both fields are shown on the *Organizations* and *Organization* pages of the [Admin center](admin-center.md).
- **Members** (2026-11-26): the Hub rules. `HubUsers` copies each person's organizations to
  `dotfoundry_control.customer_member` with origin *External* at sign-in and with the `user.accepted` notification (it adds, changes the
  role and removes what no longer applies); a Hub `owner` or `admin` is an owner of the organization in the Admin
  center and gets its default `Superuser` in its environments. In Hub mode there is no local sign-in.
- **Membership** (`IEnvironmentMembership`): with external identity, a person only works in the environments of the
  customers of their organizations (`ClaimEnvironmentMembership` in `DotFoundry.Security`). Without membership, their permissions in
  that environment are none (`DF0330`) and the environment does not appear in the picker. Platform administrators and
  local M2M clients always pass (they are limited by their list of environments). A blocked customer only lets
  platform administrators in.
- **Seats** (`ISeatLicenses`): `ClaimSeatLicenses` looks at the person's claims. M2M clients, processes and
  visitors without a session take no seat.
- **Claims** (`LicensingClaims`): `dotfoundry:org` = `organization|role` (`owner`, `admin` or `member`) and `dotfoundry:license` =
  `organization|product`. `AppClaimsPrincipalFactory` sets them from `AppUser.ExternalOrganizations` and
  `AppUser.ExternalLicenses`, and they are renewed with the security stamp (every 5 minutes).
- **Permissions**: permission sets and roles stay in DotFoundry, assigned per organization or per environment
  ([Admin center](admin-center.md#roles-per-organization-and-per-environment)). The Hub's organization roles
  decide who is an owner (administers the organization here and in the Hub), not the permissions inside the environment,
  except for the owner's default `Superuser`, which can be removed.

## Hub integration (`DotFoundry.Hub`)

The integration follows the Hub's generic guide (SDK `Dynasoft.Hub.Sdk.*` 2026.11.26.3, 2026-11-26). DotFoundry is a host:
the installation uses the service account of its **base product**, and each sellable extension is another Hub product that
arrives in the response of the environment check.

### Capabilities

| # | Guide capability | In DotFoundry |
| --- | --- | --- |
| C1 | User authentication | Yes. The web (Blazor Server) signs in with OpenID Connect against the Hub as a web application with a secret, and the API accepts Hub tokens with the project audience |
| C2 | Organization and membership | Yes. The organizations and each person's role are read from the Hub (`GET api/v1/organizations/context`) at sign-in and with every API token |
| C3 | Manifest | No. See "Hub gaps" |
| C4 | Hub permissions | No: permissions stay in DotFoundry (permission sets and roles). Only who owns an organization comes from the Hub |
| C5 | Licenses | Yes, per installation (each environment's heartbeat) and per holder (seats from the `licenses` claim) |
| C6 | Consumption | Yes (`IUsageEvents`) |
| C7 | Management from the product | Registered (`AddDynasoftHubManagement`), not used yet |
| C8 | Webhooks | Yes (`/hub/webhooks`) |
| C9 | Provisioning | No: environments are created by the platform (`EnvironmentProvisioner`) |
| C10 | URL resolution | Used by the SDK to find the Hub; the platform calls no other services |

### Pieces

`AddDotFoundryHub(builder)`, after `AddDotFoundrySecurity`, registers the following if the mode is `Hub`:

| Piece | What it does |
| --- | --- |
| SDK | `AddDynasoftHubClient` with `Hub:ProductKey` (without it, `DotFoundry:Licensing:BaseProduct` or `dotfoundry`), `AddDynasoftHubLicensing`, `AddDynasoftHubManagement`, `AddDynasoftHubWebhooks` and `AddDynasoftHubEvents`. If `DotFoundry:Licensing:BaseProduct` is empty, the base product is that same key |
| `HubLicenseChecker` | The `ILicenseChecker`: `IHubLicensing.CheckInstallationAsync` with the environment event; translates `HubProductStatus` to `LicenseStatus` (`Unknown` is `Unlicensed`) |
| `HubWebClient` | The web's client id, requested from the Hub by application name (`DotFoundry:Hub:WebApplication`, `IHubApplications.GetClientIdAsync`) the first time it is needed, and the project audience scope (`urn:zitadel:iam:org:project:id:{project}:aud`) |
| `HubSignIn` | Reconfigures the web's OIDC scheme (`SecurityDefaults.OidcScheme`): the provider configuration comes from the SDK's `HubOidcConfigurationManager`, and the client id and the audience scope are set on each request. On return it reads the organizations from the Hub and creates the shadow user's Identity cookie. If the Hub does not respond or the application does not exist, sign-in returns 503 |
| `HubOrganizations` | A person's memberships (`IHubClient.GetOrganizationContextAsync`, 30 s in memory). If the Hub does not respond, the token's organizations are used |
| `HubUsers` | Shadow users: links by `sub` (`AppUser.ExternalSubject`, unique). The first time it links by verified email to an existing user or creates one without roles. Renews organizations and seats at every sign-in |
| Hub tokens in the API | JWT scheme `DotFoundry.Hub` alongside the local M2M clients, with the SDK configuration and the project audience (or `Hub:Api:Audience`). The organization arrives in `X-Hub-Organization` (`Hub:Api:OrganizationHeader`) or in the `org` claim; it has to be a platform customer (`DF0333`) and the person a member according to the Hub (`DF0330`). The token becomes its shadow user with only that organization. `ApiPolicy` accepts a `dotfoundry:client_id` or `dotfoundry:org` claim |
| `HubWebhookHandler` | Notifications at `DotFoundry:Hub:WebhooksPath` (`/hub/webhooks`, signed with `Hub:Webhooks:Secret`). `user.accepted` adds the organization to the shadow user; `seat.released` removes the seat; `license.changed` rechecks the customer's environments; `subscription.changed` also creates the customer if it is a subscription to the base product. An unknown organization does not fail |
| `HubUsageEvents` | `IUsageEvents` over `IHubEvents` with the SDK's PostgreSQL queue |

If Discovery or the Hub do not respond at startup, the host starts anyway: the SDK logs it and retries every 30 seconds
(`HubConnection`), and until then signing in with the Hub is not possible.

### Sign-in, accounts and sign-out

- The web application is of the **web with secret** type (Blazor Server), so it is not declared from the SDK
  (`Hub:Applications` is for PKCE applications): it is registered by hand in *Catalog → Products → {base product} →
  Applications* with the name in `DotFoundry:Hub:WebApplication` (`DotFoundry Web`), the redirect URI
  `https://{domain}/signin-oidc` and the sign-out URI `https://{domain}/signout-callback-oidc`.
- **Switch account** (user menu, only with the Hub): `/account/challenge?prompt=select_account` shows the Hub's account
  picker. `/account/challenge` only accepts `select_account` and `login` as `prompt`.
- **Sign out** closes the local session and the Hub session (`end_session`), which closes every account saved in the browser.

### Secrets

No secret goes in `appsettings`. In development, with the host's user-secrets (`UserSecretsId` `dotfoundry-host-web`):

```bash
cd src/DotFoundry.Host.Web
dotnet user-secrets set "DotFoundry:Identity:Mode" "Hub"
dotnet user-secrets set "Hub:ProductKey" "dotfoundry"
dotnet user-secrets set "Hub:Credential:ClientId" "<service account client id>"
dotnet user-secrets set "Hub:Credential:ClientSecret" "<service account secret>"
dotnet user-secrets set "Hub:Webhooks:Secret" "<product webhook secret>"
dotnet user-secrets set "DotFoundry:Hub:ClientSecret" "<DotFoundry Web application secret>"
```

Deployment stays on Coolify (2026-11-26: the guide's rule of deploying only on Azure does not apply to
DotFoundry). The same keys go as application variables, with the secret ones marked as secret:
`DotFoundry__Identity__Mode`, `Hub__ProductKey`, `Hub__Credential__ClientId`, `Hub__Credential__ClientSecret`,
`Hub__Webhooks__Secret` and `DotFoundry__Hub__ClientSecret` (see [deployment](deployment.md)).

### SDK packages

All `Dynasoft.Hub.Sdk.*` packages at the same version (`DynasoftHubSdkVersion` in `Directory.Packages.props`, currently
2026.11.26.3). The Azure DevOps `dynasoft-products` feed requires credentials and the image is built on Coolify without them,
so the `.nupkg` files stay in `packages/hub` (source `dynasoft-hub` in `NuGet.Config`, limited to `Dynasoft.Hub.Sdk.*`),
packed from `src/Sdk` of the Hub's `hub/migracion` branch at the published version. To update them: `dotnet pack`
each package with `-p:Version=<version>`, copy the `.nupkg` files and change `DynasoftHubSdkVersion`. The SDK depends on
ASP.NET Core and EF Core 10.0.15, so the platform uses that version.

## Hub gaps (2026-11-26)

What the Hub is missing for DotFoundry. It is not simulated in the platform: it is noted here and reported.

| Gap | Effect on DotFoundry | Meanwhile |
| --- | --- | --- |
| A service account is tied to **a single product**, and the SDK publishes one manifest per application (`ForProduct`) | The installation cannot publish the manifest (permissions, licenses, consumption, modules) of each sellable extension, which are different products | No manifest (C3): the licenses, modules and consumption of each product are defined by hand on its catalog card |
| API clients per organization (customer M2M, proposal `IHubApiClients`) | A customer cannot create its API credentials in the Hub | API clients stay local, under their organization, in the [Admin center](admin-center.md) |
| The `licenses` claim and `GetHolderLicenseAsync` only exist for holders **with a seat** | A product without seats (consumption only) gives no modules or features in the token | Modules and features come from the environment check, not the token |
| Web applications with a secret are not declared from the SDK | The `DotFoundry Web` application is registered by hand, and its secret is stored by hand | Manual registration; the platform does request the client id by name |
| The `dynasoft-products` feed requires credentials | The Coolify image cannot restore from the feed | `.nupkg` files in `packages/hub` |
| There is no profile API | `user.accepted` does not include the email; the name and email come from the token | Token data (`sub`, `email`, `name`) |
| `subscription.changed` does not say which environment a subscription is for | A customer with several subscriptions to the base product cannot be told apart by `SubscriptionId` | All of the customer's environments are rechecked |
| `Tenancy:Provisioner = Simulated` and no self-provisioning | The Hub does not create environments in DotFoundry | The platform creates them (C9 unused) |
| The grace period email to owners and administrators | The Hub has to send it | Notice in the environment header |
| The signature of the `licenses` claim is not verified separately | The validated token is trusted | |

## Configuration

| Key | Default | What it is |
| --- | --- | --- |
| `DotFoundry:Identity:Mode` | `Local` | `Local` or `Hub` |
| `DotFoundry:Licensing:BaseProduct` | empty | Base product of the platform (opens the grace period) |
| `DotFoundry:Licensing:GraceDays` | `30` | Grace days without a base license |
| `DotFoundry:Licensing:SeatsFeature` | `seats-required` | Feature that makes a plan sold per seat |
| `DotFoundry:Licensing:CheckHourUtc` | `4` | UTC hour of the daily heartbeat |
| `Hub:ProductKey` | `DotFoundry:Licensing:BaseProduct` or `dotfoundry` | Key of the base product in the Hub catalog |
| `Hub:Credential:ClientId`, `Hub:Credential:ClientSecret` | empty | Service account of the base product (the secret, in user-secrets or a secret variable) |
| `Hub:Webhooks:Secret` | empty | Secret for the notification signature |
| `Hub:Api:OrganizationHeader`, `Hub:Api:Audience` | `X-Hub-Organization`, empty (the Hub project) | Header with the chosen organization and audience of Hub tokens in the API (SDK) |
| `Hub:HubUrl`, `Hub:Authority`, `Hub:ProjectId`, `Hub:DiscoveryUrl` | empty | Only to point to another Hub (the Hub's local AppHost): without them, Discovery |
| `DotFoundry:Hub:WebApplication` | `DotFoundry Web` | Name of the web application in the Hub, where its client id comes from |
| `DotFoundry:Hub:ClientSecret` | empty | Secret of the web application |
| `DotFoundry:Hub:Scopes` | `openid profile email` | Web scopes, plus the project audience scope |
| `DotFoundry:Hub:EnvironmentEventType` | `{base product}.environment` | Event type of the heartbeat |
| `DotFoundry:Hub:WebhooksPath` | `/hub/webhooks` | Path of the notifications |

As environment variables, with a double underscore: `DotFoundry__Identity__Mode=Hub`, `Hub__ProductKey=…` (see
[deployment](deployment.md)).

## Pages

- *Extension licenses* (`extension-licenses`, `Platform/LicensePages.cs`): one row per extension in the environment with its
  product, status, date, whether the viewer takes a seat, and its modules.
- *Environments*: *License* (status of the base product) and *Deleted on* (end of the grace period) columns, a *Licensing* group on the
  card and the *Check licenses now* action.
- *Organizations* (Admin center): *External organization* and *Blocked*, which only platform staff can change.

## Tests

- `LicensingTests`: statuses, control plane JSON, grace period, permissions with license and seat, claims and
  messages with codes.
- `HubTests`: the heartbeat with the SDK's `FakeHubLicensing` and its type with the base product, status translation, the
  token's seats, Hub memberships, the rules for a usage event type, and that Hub mode starts with only
  `Hub:ProductKey` and the credential even if Discovery does not respond (cases from the Hub guide). They are only compiled with the Hub.
- `ArchitectureTests`: only `DotFoundry.Hub` references the SDK, and only the host references `DotFoundry.Hub`, conditionally.
