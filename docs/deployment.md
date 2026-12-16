# Deployment on Coolify and environment variables

**English** · [Español](es/deployment.md)

The repository ships a `Dockerfile` (web host) and a `docker-compose.yml` (web host + PostgreSQL 18) that work as is on
Coolify. The web host listens on HTTP on port 8080; Coolify's proxy provides TLS and the domain. To run an instance on
your own server without Coolify (Docker Compose with Caddy, another proxy or without Docker), the guide is
[self-hosting.md](self-hosting.md); the environment variables below apply to both.

## Steps on Coolify

1. **New resource → Docker Compose** on this GitHub repository, branch `master`, file `docker-compose.yml`.
2. **Environment variables**: define `POSTGRES_PASSWORD` (the password of the PostgreSQL user `dotfoundry`) and the first administrator, `DOTFOUNDRY_ADMIN_EMAIL` and `DOTFOUNDRY_ADMIN_PASSWORD` (optionally `DOTFOUNDRY_ADMIN_NAME`). The compose refuses to start without them. The administrator is created on first startup if no user with that email exists; afterwards the variables are ignored (you can leave them).
3. **Domain**: the instance's, for example `https://erp.example.com`. The compose carries `SERVICE_FQDN_WEB_8080`, so Coolify offers the domain field of the `web` service and routes traffic to port 8080 of the container; if you type it by hand, include the port (`https://erp.example.com:8080`). Coolify requests TLS from Let's Encrypt, so ports 80 and 443 of the server must reach Coolify's proxy.
4. **Deploy**. On first startup the host creates in the `dotfoundry` database the control plane (`dotfoundry_control`), security and the Hangfire tables, plus the database of the default environment, `dotfoundry_env_default_production`, with its schemas and tables (`SchemaSynchronizer`); there are no migrations to run by hand. Every environment created later from the *Environments* page is another database on the same PostgreSQL (the container's `dotfoundry` user is a superuser, so it can create them); all of them live in the `dotfoundry-postgres` volume. See `docs/environments.md`.

The `postgres` service publishes no port: only the web host sees it, through the compose's internal network. Its data lives in the `dotfoundry-postgres` volume, the session keys and token certificates in `dotfoundry-keys` and the files (attachments and `[Media]` fields) in `dotfoundry-files`; Coolify keeps all three across deployments.

## Environment variables

The only thing you need to define in Coolify (can be pasted into its *Developer mode*):

```
POSTGRES_PASSWORD=put-a-long-password-here
DOTFOUNDRY_ADMIN_EMAIL=you@example.com
DOTFOUNDRY_ADMIN_PASSWORD=another-long-password
DOTFOUNDRY_ADMIN_NAME=Administrator
```

The rest is already set by `docker-compose.yml` and the `Dockerfile`; set them in Coolify only to change their value:

| Variable | Value in the compose | Purpose |
| --- | --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` | ASP.NET Core environment |
| `ASPNETCORE_HTTPS_PORT` | `443` | Public https port to redirect an http request to |
| `ASPNETCORE_URLS` | `http://+:8080` | Where the container listens (Dockerfile) |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | Read `X-Forwarded-*` from the proxy (Dockerfile) |
| `ConnectionStrings__dotfoundry` | `Host=postgres;Port=5432;Database=dotfoundry;Username=dotfoundry;Password=${POSTGRES_PASSWORD}` | Database of the control plane (`dotfoundry_control`), security (`dotfoundry_security`) and Hangfire; environments are other databases on the same server (`dotfoundry_env_*`), with this same string changing `Database` and the user for the environment's own role; the host itself connects as `dotfoundry_app` ([Database user](#database-user)) |
| `DOTFOUNDRY_KEYS_PATH` | `/app/keys` (volume `dotfoundry-keys`) | Data Protection keys (cookies, antiforgery) and OpenIddict certificates; without a volume they were lost on every deployment and sessions expired |
| `DOTFOUNDRY_ADMIN_EMAIL`, `DOTFOUNDRY_ADMIN_PASSWORD`, `DOTFOUNDRY_ADMIN_NAME` | (you set them in Coolify) | First administrator (role `Administrator`), see `docs/security.md`. With the `Oidc` mode the email is enough: it is linked when signing in through the provider |
| `POSTGRES_DB`, `POSTGRES_USER` | `dotfoundry`, `dotfoundry` | Database and superuser the PostgreSQL container creates; the host moves itself to `dotfoundry_app` on startup |
| `DotFoundry__PublicUrl` | (the compose sets `SERVICE_URL_WEB`, the resource's address in Coolify; not `SERVICE_URL_WEB_8080`, which carries the internal port) | Public address of the instance (`https://erp.example.com`). With it every request is treated as arriving at that address, whatever the `Host` header says: the token issuer, the API links and the sign-in callbacks cannot be forged. Empty (development), the request's address. Misspelled, the host does not start (`DF0393`). See `docs/security.md`, "Public address and proxies" |
| `DotFoundry__Proxy__KnownNetworks__0` (and `__1`...) | (no value: `127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7`) | CIDR networks from which `X-Forwarded-For` and `X-Forwarded-Proto` are accepted (Coolify's or Docker's proxy). A request from another network cannot change the visitor's IP or the scheme |
| `DotFoundry__Api__RequestsPerMinute` | `600` | Requests per minute to the OData API for each M2M client (or each IP without a token). When exceeded, 429 with `Retry-After` (`DF0387`) |
| `DOTFOUNDRY_ADMIN_SUBJECT` | (empty) | With the `Oidc` mode: the first administrator's `sub` at the provider. With it, linking is by identifier and not by email; without it, the email only links if the provider marks it as verified (see `docs/security.md`, "Staff and email") |
| `DotFoundry__SnapshotRetentionDays`, `DotFoundry__EnvironmentMaxPoolSize` | `7`, `20` | Days the database of a deleted environment and the production backup taken before updating an extension are kept; maximum connections per environment when `ConnectionStrings__dotfoundry` does not set `Maximum Pool Size` (active environments × this number must fit in PostgreSQL's `max_connections`, 100 by default). See `docs/environments.md`, "Recycle bin and backups" |
| `DotFoundry__PublicPages__OpensPerMinute`, `DotFoundry__PublicPages__SubmissionsPerWindow`, `DotFoundry__PublicPages__SubmissionWindowMinutes` | `60`, `5`, `10` | Per-IP limits of public pages: opens per minute and form submissions per window (see `docs/security.md`). In development, 50 submissions |
| `DotFoundry__Culture` | `en-US` | Language and region for whoever has not chosen their own in "My settings" and whose browser requests no language with a translation (`es-ES`, `en-GB`...; see `docs/languages.md`) |
| `DotFoundry__Embedding__AllowedOrigins__0` (and `__1`...) | (none: only the application itself) | Origins that can put embedded pages in an iframe (`https://intranet.example.com`); they go in `frame-ancestors`. See `docs/extensions.md`, "Embedded pages" |
| `DotFoundry__Branding__AppName`, `DotFoundry__Branding__Subtitle`, `DotFoundry__Branding__Icon` | `DotFoundry`, "Platform" translated, `anvil` | Name, line under the name (empty, not rendered) and Lucide icon of the header, the sign-in screen and the browser title. Platform staff can override them in the Admin center *Branding* page. See `docs/ui.md`, "Theme and branding" |
| `DotFoundry__Branding__Favicon`, `DotFoundry__Branding__AppleTouchIcon`, `DotFoundry__Branding__IconBackground`, `DotFoundry__Branding__IconForeground` | empty, empty, `#b45000`, `#fcfaf7` | Tab icon: your own file (and the iOS one) or, when empty, the brand icon drawn with those colors. See `docs/ui.md`, "Theme and branding" |
| `DotFoundry__TimeZone` | (no value: UTC) | IANA time zone (`Europe/Madrid`) used to cut days, weeks and months in period charts when neither the user (*My settings* or their browser) nor the environment (environment card) has one; see `docs/extensions.md`, "Time zone". The image includes the .NET zone database (ICU) |
| `Storage__Provider` | `Local` | Where files go: `Local` (folder `Storage__LocalPath`, volume `dotfoundry-files` at `/app/files`) or `S3` (an S3-compatible service). See "Files" below |
| `Storage__S3__ServiceUrl`, `Storage__S3__Region`, `Storage__S3__Bucket`, `Storage__S3__AccessKey`, `Storage__S3__SecretKey` | (empty; region `us-east-1`) | The S3 service with `Storage__Provider=S3`. Without `ServiceUrl`, AWS by region |
| `Storage__S3__ForcePathStyle`, `Storage__S3__Prefix`, `Storage__S3__PresignedDownloads`, `Storage__S3__DownloadLinkMinutes` | `true`, empty, `true`, `5` | `service/bucket` addresses (MinIO and most compatible services), common prefix in the bucket, download through a signed link and its duration |
| `Storage__MaxFileSize`, `Storage__OrphanGraceHours` | `2147483648` (2 GB), `24` | Maximum size of an upload (the upload is buffered in a temporary file first, so leave room in the container's temporary folder); hours the daily cleanup spares an unreferenced file |
| `DotFoundry__Api__Webhooks__AllowPrivateNetworks` | (no value: `false`) | `true` lets an API subscription notify a private address or the machine itself (an ERP on the internal network). By default they are rejected so a client cannot use the platform against the internal network (see `docs/security.md`) |
| `DotFoundry__Data__LockTimeout` | `00:00:10` | How long a transaction waits for another to release a locked row; after that, the user sees that another session is changing the record |
| `DotFoundry__Outbound__Timeout`, `__MaxResponseBytes` | `00:00:30`, `10485760` | Outbound calls from extensions (`IOutboundHttp`, see `docs/security.md`): maximum time and maximum response size |
| `DotFoundry__Email__Interval`, `__BatchSize`, `__MaxAttachmentBytes`, `__StuckAfter`, `__Timeout` | `00:01:00`, `50`, `26214400`, `00:10:00`, `00:01:00` | Outgoing email sending (see `docs/email.md`): how often it checks the outbox, emails per pass, maximum attachment size, when a hung send goes back to the queue and the timeout of each connection; `__GraphLogin`/`__GraphApi` for another Microsoft cloud |
| `DotFoundry__JobQueue__Interval`, `__BatchSize`, `__LogRetentionDays`, `__StuckGrace` | `00:01:00`, `50`, `30`, `00:05:00` | Job queue (see `docs/job-queue.md`): how often the dispatcher checks it, entries per pass, log days and the margin before an in-process entry is considered dead |
| `DotFoundry__Outbound__AllowPrivateNetworks` | (no value: `false`) | `true` lets an extension call a private address or the machine itself; as with webhooks, the operator's decision |
| `DotFoundry__Extensions__Unrestricted` | (no value: `false`) | `true` lets packages use APIs outside the extension allow-list (files, reflection…): the findings become warnings and the host logs `DF0412`. Platform internals stay closed (see `docs/security.md`) |
| `DotFoundry__Extensions__AllowedApis__0`, `__1`… | (none) | Extra allow-list entries: `namespace:…`, `type:…` or `member:Type.Member`; an unreadable one stops the host (`DF0411`) |
| `DotFoundry__Extensions__RegexTimeout` | `00:00:02` | Default timeout of regular expressions without their own |
| `DotFoundry__Api__Webhooks__AllowHttp` | (no value: `false`; `true` in development) | Accept `http://` receivers in addition to `https://` |
| `DotFoundry__Api__Webhooks__Interval`, `__Lifetime`, `__DisableAfter` | `00:00:30`, `3.00:00:00`, `1.12:00:00` | How often notifications are sent, how long a subscription lasts without renewal and after how long failing it is disabled |
| `DotFoundry__Api__Webhooks__HandshakeTimeout`, `__NotificationTimeout`, `__MaxChanges`, `__Parallelism` | `00:00:05`, `00:00:10`, `1000`, `4` | Timeout of the *handshake* and of each notification, changes per notification before sending a `collection`, concurrent notifications per environment |
| `DotFoundry__PackageFeeds__AllowPrivateNetworks`, `__AllowHttp` | (no value: `false`; `true` in development) | Accept extension galleries on private networks or `http://`. `AllowPrivateNetworks` is also needed if Internet egress goes through an internal proxy. Galleries are registered in `/admin/package-feeds`, not here; see `docs/galleries.md` |
| `DotFoundry__PackageFeeds__CacheLifetime`, `__MaxSearchResults`, `__Timeout`, `__UpdateCheckHourUtc` | `00:10:00`, `300`, `00:00:30`, `5` | Cache of what was read from a gallery, search results examined, timeout of each response and UTC hour of the daily update check |
| `DotFoundry__SymbolFeed__Enabled`, `__PlatformPackagesAddress` | `true`, `https://api.nuget.org/v3-flatcontainer/` | Each environment's symbol feed (`/{organization}/{environment}/_feed`) and where the platform packages it lists are downloaded from; see `docs/debugging.md` |
| `DotFoundry__Debugging__Enabled`, `__MaxSessionMinutes`, `__MaxSessionsPerEnvironment`, `__DebugModeHours`, `__SnapshotRetentionDays` | `true`, `30`, `5`, `24`, `7` | Debug sessions: whether they can be opened (and packages instrumented), their length and number per environment, how long a production environment stays in debug mode and how long snapshots are kept. Recording limits (`__MaxEvents`, `__MaxSnapshotBytes`, `__ValueDepth`, `__ValueItems`, `__ValueTextLength`) in `docs/debugging.md` |
| `DotFoundry__Identity__Mode` | (no value: `Local`) | `Oidc` signs in with any OpenID Connect provider (Entra ID, Google, Keycloak...); `Local`, everything in the platform. See `docs/security.md` |
| `DotFoundry__Identity__Oidc__Authority`, `DotFoundry__Identity__Oidc__ClientId` | (empty) | With `Oidc` mode: the provider's issuer (`https://...`) and the client id of the web application. Without them the host does not start (`DF0360`). At the provider, the callback is `https://<domain>/signin-oidc` and the sign-out `https://<domain>/signout-callback-oidc` |
| `DotFoundry__Identity__Oidc__ClientSecret` | (empty) | With `Oidc` mode: the web application's secret, as a Coolify secret variable. Empty, public client with PKCE |
| `DotFoundry__Identity__Oidc__DisplayName`, `__NewUsers`, `__AllowedEmailDomains__0`, `__TrustEmail`, `__SignOutAtProvider`, `__Scopes__0`, `__Claims__Subject`, `__Claims__Email`, `__Claims__Name`, `__Claims__Organizations` | `Single sign-on`, `Existing`, (all), `false`, `true`, `openid profile email`, `sub`, `email`, `name`, (empty) | With `Oidc` mode: provider name on screen, who gets in the first time, allowed domains, verified email without `email_verified`, also sign out at the provider, scopes, claims read and the organizations claim. See `docs/security.md`, "External identity: any OpenID Connect provider" |
| `DotFoundry__Hosting__Provider`, `__NewEnvironments`, `__IdleMinutes`, `__Docker__*` | `None`, `InProcess`, `30` | Optional container per environment (`deploy/docker-compose.containers.yml` sets them with a Docker socket proxy). See [hosting.md](hosting.md) |
| `DotFoundry__Quotas__Enabled`, `__DefaultPlan`, `__GraceDays`, `__MeasureEveryMinutes` | `false`, empty, `7`, `60` | Optional organization quotas: plans in the Admin center, environment counts, storage, tiers and requests per minute. See [quotas.md](quotas.md) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | (no value) | Optional: OpenTelemetry collector for traces and metrics |
| `SERVICE_FQDN_WEB_8080` | (filled in by Coolify) | Domain of the `web` service (`erp.example.com`). Outside Coolify it does nothing |
| `DOTFOUNDRY_DOMAIN` | (only with `deploy/docker-compose.caddy.yml`) | Domain Caddy serves with its certificate; it also sets `DotFoundry__PublicUrl`. See [self-hosting.md](self-hosting.md) |

## Database user

The compose's `dotfoundry` user is the PostgreSQL image's superuser, and a superuser would bypass each environment's role
([security](security.md#environment-isolation)). The host never works with it: on every start it moves itself to its
own role `dotfoundry_app` (no superuser rights, `CREATEDB` and `CREATEROLE`, the same `POSTGRES_PASSWORD`), hands it
the control plane and the environment databases and connects with it from then on. A new instance and one created
before this change behave the same, with no variable or command to add. `pg_dumpall` backups keep using the superuser
from inside the container (`-U dotfoundry`). If the move fails, the host still starts and the Admin center shows
`DF0125` with the reason.

## What changes compared with the development environment

- The connection string arrives through the `ConnectionStrings__dotfoundry` variable (the compose already builds it with the `dotfoundry` user and the `dotfoundry` database); in development Aspire or `appsettings.Development.json` sets it.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (in the Dockerfile) makes the app read `X-Forwarded-Proto` and `X-Forwarded-For` from Coolify's proxy, so the HTTPS redirect and HSTS work behind it, and the limits of public pages and the API count by the visitor's IP and not the proxy's. They are only accepted from the networks in `DotFoundry__Proxy__KnownNetworks` (by default, the machine and private networks, never the Internet).
- Sign-in is OpenID Connect against the host itself (see `docs/security.md`): the token issuer and the callback addresses come from `DotFoundry__PublicUrl` (the compose fills it with the Coolify resource's address); without it, from the request's `Host` and `X-Forwarded-Proto`, and a forged `Host` would change the issuer. Always define the public address in production. The code exchange goes from the host to itself through Kestrel's local address (`http://+:8080` in the image), without going out to the proxy; nothing else needs to be opened.
- The app's addresses carry the customer and the environment (`https://erp.example.com/default/production/customers`); the root domain redirects to the last environment used. The proxy needs no rules of its own: the same host serves everything.
- API webhooks: in development (`appsettings.Development.json`) `http://` receivers and receivers on the machine itself (`AllowPrivateNetworks`) are accepted, and notifications go out every 5 seconds; in production, only public `https://` and every 30 seconds, unless the `DotFoundry__Api__Webhooks__*` variables are changed.
- `/alive` always responds (liveness check without touching the database). `/health` exists in all environments and only returns the status (`Healthy`, `Degraded`, `Unhealthy`), without details: it checks the control plane database and stays `Degraded` if some active environment could not be loaded (the reason is in the Admin center, *Environments*).
- Every response carries the security headers (content policy, `X-Content-Type-Options`, `Referrer-Policy`...; see `docs/security.md`, "Security headers"). If the proxy adds its own, make sure they do not duplicate them with different values.
- The instance is **a single replica**: per-IP limits, job locks and the gallery cache live in the process. Do not scale the `web` service to several replicas (see `docs/security.md`, "Single-instance limits").
- The whole application requires a session (`/account/login`); the Hangfire dashboard (`/jobs`, "Open dashboard" in "Platform background jobs") also requires the `Administrator` role and outside development it is read-only (queues and jobs are visible, they cannot be requeued or deleted). Previously it only accepted local requests, and behind Coolify's proxy none is: it returned 401 and the tab stayed blank.
- Background reports run on the same Hangfire server (queue `reports`) and store their file in the platform storage (database, disk or S3, like attachments). The PDF font (Inter) is inside the `DotFoundry.Reporting` assembly: the image needs no installed fonts. There are no new variables.
- Security data (users, roles, permission sets, OpenIddict clients) goes in the `dotfoundry_security` schema of the same database; its migrations are applied automatically on startup.

## Backups

- **PostgreSQL**: schedule a `pg_dump` (or `pg_dumpall`, which includes all environment databases), for example with
  Coolify's database backups, and store it off the server (with the default file store it includes the files). Along
  with it, the `dotfoundry-files` volume (only with `Storage__Provider=Local`) and `dotfoundry-keys` (without the keys, `[Secret]` fields and gallery secrets cannot be decrypted).
- **Environment recycle bin**: deleting an environment does not delete its database; it renames it as recycle bin and
  keeps it for `DotFoundry__SnapshotRetentionDays` days (7). See `docs/environments.md`, "Recycle bin and backups".
- **Before updating an extension in production** the platform copies the environment's database (same retention). The
  copy takes as much space as the database: leave room on the PostgreSQL disk.

## Files: database, local disk or S3

Attachments and `[Media]` fields (see [extensions.md](extensions.md#files-attachments-and-media-fields)) keep a row in
`dotfoundry.stored_file` (name, type, size, hash) and store their bytes in the store chosen with `Storage__Provider`.
Each object's key carries the environment prefix (`env/<environment database>/files/<id>`):

- **Database** (default): the bytes go into the environment's own PostgreSQL database, in `dotfoundry.storage_object`
  and `dotfoundry.storage_chunk` (pieces of 1 MB, so no file is ever held whole in memory). Nothing else to set up or
  back up: a database backup includes the files, and copying, backing up, sending to the recycle bin or restoring an
  environment carries its files with it. The files count towards the size of the database (and of its backups and
  copies), so leave room on the PostgreSQL disk.
- **Local**: the container's `/app/files` folder, in the `dotfoundry-files` volume. The volume must be included in
  backups along with `dotfoundry-postgres`.
- **S3**: any compatible service (AWS S3, MinIO, Cloudflare R2, Backblaze B2, Wasabi). In Coolify:
  `Storage__Provider=S3`, `Storage__S3__ServiceUrl` (for example `https://s3.eu-west-1.amazonaws.com` or the public URL
  of a MinIO created as another Coolify resource), `Storage__S3__Bucket` (already created), `Storage__S3__AccessKey` and
  `Storage__S3__SecretKey`. The download redirects the browser to a signed link valid for `DownloadLinkMinutes` minutes,
  so the service URL must be reachable from outside; if it is only reachable from the internal network (a MinIO in the
  same compose without a domain), set `Storage__S3__PresignedDownloads=false` and the application will send the content.

With `Local` or `S3`, copying an environment from the *Environments* page also copies its prefix (on S3, with
`CopyObject` in the service itself) and deleting it moves the prefix to the recycle bin. A daily cleanup (Hangfire
recurring job `dotfoundry:storage-cleanup`, 03:00 UTC) deletes, with any provider, objects without a row and files no
row references anymore.

**Changing the provider.** Switching from `Local` to `Database` needs no manual step: at startup, files found in
`Storage__LocalPath` (`/app/files`) under a loaded environment's prefix are moved into that environment's database and
deleted from the folder (files of environments that are not loaded stay there; the move is retried on every start).
Once the folder is empty the `dotfoundry-files` volume can be removed. Switching from `S3`, or from `Local` to `S3`,
does not move existing files: copy them with the same key (for example with `mc mirror`) before changing the variable.
An installation that set `Storage__Provider=Local` explicitly keeps it until the variable is changed or removed.

## Environments in their own container on Coolify

Optional ([hosting.md](hosting.md)). Coolify reads a single compose file: copy the `docker-proxy` service and the `web`
variables of `deploy/docker-compose.containers.yml` into the resource's compose (or point the resource to a file that has
both) and redeploy. The `dotfoundry-env-*` containers join the resource's network but Coolify does not manage them: they
are recreated on their own when a deployment brings a new image, and if you delete the resource you remove them by hand
(`docker rm -f $(docker ps -aq --filter label=dotfoundry.environment)`).

## Building the image by hand

```bash
docker compose build
POSTGRES_PASSWORD=changeme docker compose up
```

The image is built with `dotnet publish src/DotFoundry.Host.Web -c Release`; only the web host goes into it, without extensions. Extensions (those from [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) or those created with the template) are uploaded once deployed from the *Extensions* page (Ctrl+K) or installed from a NuGet gallery ([galleries.md](galleries.md)). With a plain `docker compose up` the host publishes no port: on your own server use the Caddy compose or a `docker-compose.override.yml` (see [self-hosting.md](self-hosting.md)).
