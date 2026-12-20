# Admin center

**English** · [Español](es/admin-center.md)

The Admin center (2026-11-26) is a separate application inside the host, at `/admin`, where the platform is
administered: environments, organizations, their members, API clients, platform operations and, for platform staff,
the users of the whole platform. Each environment still has its own things (extensions, companies, environment users
and roles, jobs of its extensions) at its own address `/{organization}/{environment}/`.

## Who gets in and what they see

`IAdminCenterAccess.ScopeAsync` (runtime) gives the **scope** of whoever is acting (`AdminCenterScope`: a level and, if
they are an owner, their organizations). With security registered, `PlatformAdminCenterAccess` computes it:

| Level | Who | What they administer |
| --- | --- | --- |
| `Super` (super administrator) | Platform role `Administrator` (the first administrator, `DOTFOUNDRY_ADMIN_*`) | Everything |
| `Technician` (technician) | Platform role `Technician` | Everything, except changing or deleting super administrators and technicians (`DF0352`) |
| `Owner` (owner) | `Owner` member of an organization (`customer_member`) | Only their organizations (`DF0351` outside them) |
| `None` | Everyone else, API clients and visitors | Nothing: they do not see the center (`DF0350`) |

A system process (jobs, startup) is a super administrator. Without security (tests) `AllowAllAdminCenterAccess` gives
`Super`.

What each level can do:

- **Organizations** (`organizations`): only platform staff create and delete them; an owner sees theirs and changes
  their name and contact email, never the code, the external organization or the block. Its card shows its
  environments and its members. The code `admin` is reserved.
- **Environments** (`environments`): an owner creates, copies and deletes sandboxes of their organizations and creates
  productions; deleting a production is up to platform staff (`DF0355`).
- **Members** (`members`): who gets into each organization's environments and who is its owner. Adding a member with an
  email that has no user creates it (with the password on the card). An organization is never left without an owner
  (`DF0353`). With `Oidc` mode and the organizations claim, members come from the provider (source *External*) and are
  read-only here (`DF0354`). With external sign-in (`Oidc`) there are no passwords (`DF0364`): a
  new member is linked by their email the first time they sign in.
- **API clients** (`api-clients`): each one belongs to an organization and only gets into its environments (`DF0357`);
  one without an organization belongs to the whole platform and only staff create it.
- **Package galleries** (`package-feeds`): the NuGet galleries environments install extensions from
  ([galleries.md](galleries.md)). The shared ones (without an organization) belong to platform staff; an owner sees and
  administers those of their organizations, which only their environments see. The password or token is stored
  encrypted and is not shown.
- **Operations** (`operations`): platform jobs (create, copy and delete environments, validate packages...). An owner
  sees those of their organizations' environments.
- **Platform users** (`platform-users`): staff only. All people, their platform roles (`Administrator`, `Technician`)
  and their organizations. *External sign-in* says whether they are linked to a provider identity (`Oidc`); the
  **Unlink sign-in** action forgets it (it closes their sessions and the next sign-in links again by email, for example
  when changing provider).
- **Branding** (`branding`): staff only. Name, icon and theme colors of the whole instance, over the host configuration
  ([ui.md](ui.md#branding-from-the-admin-center)).

Extensions are installed **per environment**: they remain on each environment's *Extensions* page, which platform staff
and the owners of its organization open (`PlatformErrors.ManagesEnvironment`), just like *Extension gallery*, which
installs from the galleries configured here. An owner sees what is installed and the reports, but **uploading,
validating, installing, updating, uninstalling or deleting** a package is staff only (`Administrator`; `DF0120`, audit
S-01, 2026-12-03): an extension is code with full trust on the server. See
[security](security.md#extensions-trusted-code).

## Center pages and environment pages

Center pages carry `[AdminCenterPage]` (`DotFoundry.Runtime.Environments`) and only run in the control plane; the rest
run only in environments (`AdminCenter.Fits`, checked in `PrincipalPermissions.CanRun`). That way Ctrl+K shows what
belongs in each place. In the control plane, whoever enters the center has `SUPER` permissions, and it is the page
sources (`PlatformCustomerSource`, `PlatformEnvironmentSource`, `OrganizationMemberSource`...) that filter the rows and
reject what is outside their scope (`scope.Require(organization)`, `scope.RequireStaff()`).

| Page | Address | Assembly |
| --- | --- | --- |
| `PlatformEnvironmentList` / `PlatformEnvironmentCard` | `/admin/environments` (the center home) | Runtime |
| `PlatformCustomerList` / `PlatformCustomerCard` | `/admin/organizations` | Runtime |
| `PlatformBackgroundJobList` / `PlatformBackgroundJobCard` | `/admin/operations` | Runtime |
| `PlatformPackageFeedList` / `PlatformPackageFeedCard` | `/admin/package-feeds` | Runtime |
| `OrganizationMemberList` / `OrganizationMemberCard` (and the `OrganizationMemberPart` part on the organization card) | `/admin/members` | Security |
| `PlatformApiClientList` / `PlatformApiClientCard` | `/admin/api-clients` | Security |
| `CenterUserList` / `CenterUserCard` | `/admin/platform-users` | Security |
| `PlatformBrandingCard` | `/admin/branding` | Runtime |
| `PlatformDeveloperTokenList` (staff only; see [Publishing to a sandbox](developer-publish.md)) | `/admin/developer-tokens` | Runtime |
| `PlatformFileSettingsCard` (staff only) | `/admin/file-storage` | Runtime |
| `PlatformFileStoreList` / `PlatformFileStoreCard` with its `PlatformFileStoreSettingPart` (staff only) | `/admin/file-stores` | Runtime |
| `PlatformPrivateNetworkList` / `PlatformPrivateNetworkCard` (staff only) | `/admin/private-network` | Runtime |
| `PlatformInstanceEmailCard` (staff only; see [Instance email](email.md#instance-email)) | `/admin/instance-email` | Runtime |
| `PlatformSystemEmailTemplateList` / `PlatformSystemEmailTemplateCard` (staff only) | `/admin/system-email-templates` | Runtime |
| `PlatformInstanceEmailOutboxList` / `PlatformInstanceEmailOutboxCard` (staff only) | `/admin/instance-email-outbox` | Runtime |
| `PlatformSignInSettingsCard` (staff only; see [Sign-in settings](security.md#sign-in-settings)) | `/admin/sign-in-settings` | Security |
| `PlatformExtensionTelemetryList` / `PlatformExtensionTelemetryCard` with its `PlatformSentTelemetryEventPart` (staff only; see [Allowing a publisher](telemetry.md#allowing-a-publisher)) | `/admin/extension-telemetry` | Runtime |
| `PlatformQuotaPlanList` / `PlatformQuotaPlanCard` (only with quotas on) | `/admin/plans` | Runtime |
| `PlatformEnvironmentTierList` / `PlatformEnvironmentTierCard` (only with containers or quotas on) | `/admin/environment-tiers` | Runtime |

With [quotas](quotas.md) on, the organization card has a *Plan and usage* group (plan, storage used and limit, read-only);
only platform staff change the plan. With a [container provider](hosting.md), the environment card has a *Hosting* group
(in process or container, always on, container status) and staff get the *Move to its own container* and *Move to
the main instance* actions. With containers or quotas on, its *Size* group holds the tier; an owner can choose a tier up
to their plan's largest. For platform staff, its *Files* group chooses the environment's [file store](file-storage.md) and
shows its latest file migration, with the *Cancel file migration* and *Retry file migration* actions.

The old addresses inside an environment (`environments`, `platform-customers`, `platform-background-jobs`,
`api-clients`, `admin`) lead to their center page with a reload (`PageHost`, `PageRoutes.MovedTo`).

## The address and the shell

`EnvironmentAddress` recognizes the `/admin` prefix as the control plane (`EnvironmentAddress.AdminPrefix`,
`<base href="/admin/">`); opening it does not change the environment remembered in the cookie. `/admin` without a slash
redirects to `/admin/` and the home (`Pages/Home`) leads to `environments`.

`Routes.razor` renders the center with `Shell/AdminCenterLayout`: a Blueprint sidebar (`BbSidebar`) with the sections the
user can open (`TableService.CanOpen`), the environments they are a member of ("Open environment", with a reload to its
address) and their user menu with their level; at the top, the search (Ctrl+K) and dark mode. From an environment, the
user menu has "Admin center" and, in its environment list, "Manage environments", if the scope allows it.

## Roles per organization and per environment

**Platform** roles (`Administrator`, `Technician`, `Anonymous`; `SecurityDefaults.PlatformRoles`) stay in Identity
(`user_role`) and in the claims. The others are assigned **in an organization or in one of its environments**, in the
`dotfoundry_security.user_role_assignment` table (user, role, organization, environment or null for the whole
organization); a platform role is not assigned this way (`DF0356`). `RoleAssignments` (singleton) keeps them in memory and
`PrincipalPermissions` adds to the session's roles those that apply in the current environment (`RolesIn`).

A role and a permission set can belong to an organization (`CustomerCode` in `role` and `permission_set`): they are only
seen and assigned in it (`DF0351`). The shared ones (without an organization) are created and changed by platform staff.

The *Users* page of an environment shows the members of its organization; adding one makes them a member (and creates
them if they do not exist, except when organizations come from the identity provider) and removing one takes them out of the organization and its roles there.
Its roles part has "Applies to": *Environment* (this environment only) or *Organization* (all of the organization's).

### The owners' default SUPER

An owner receives the system role `Superuser` (with the `SUPER` set) in each environment of their organization: when
becoming owner, when a new environment is created (`SecurityLifecycleEvents`, an `IEnvironmentLifecycleEvents` that
`ControlPlaneService` calls) and, when organizations come from the identity provider, when signing in. It is recorded in `owner_default_grant`, so if someone
removes it inside the environment it does not come back on its own. Deleting an environment or an organization removes
its assignments, and the organization also its own roles and sets.

## Members: Local and External

Membership lives in the control plane, `dotfoundry_control.customer_member` (organization, user, role
`Member`/`Owner`, source `Local`/`External`), with the `OrganizationMembers` cache (runtime).
`OrganizationEnvironmentMembership` lets the members of its organization and platform staff into an environment; an API
client, only into those of its organization. A blocked organization only lets platform staff in.

- **Local** (default): members are added and removed in the admin center.
- **External**: in `Oidc` mode with the organizations claim, `ExternalUsers` copies the organizations from the token to
  `customer_member` with source `MemberSource.External` at every sign-in: it adds, changes the role (`owner` and `admin`
  are owners) and removes what the provider no longer grants. API clients remain local, under their organization.

## Errors (`DF0350`–`DF0359`)

Constants in `AdminCenterErrors` (runtime); details in [errors.md](errors.md#admin-center-df0350df0359).

## Tests

`AdminCenterAccessTests` (levels, membership, sources by scope, a production an owner does not delete) and
`AdminCenterRoleTests` (roles by scope, default SUPER that does not come back, platform roles and roles of another
organization); walkthrough `tests/e2e/admincenter.mjs`.
