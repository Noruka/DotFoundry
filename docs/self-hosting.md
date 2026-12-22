# Self-hosting

**English** · [Español](es/self-hosting.md)

DotFoundry is open source ([MPL-2.0](../LICENSE) license) and everyone runs their own instance:
a web application and a PostgreSQL 18 on their own server. This guide is for someone setting it up for the first time without
knowing the project. There is a separate guide for Coolify, [deployment.md](deployment.md), which also has the full table of
environment variables.

## What you need

- A Linux server with Docker and the `docker compose` plugin (v2). A rough starting point: 2 cores and 4 GB of memory;
  memory grows with active environments and installed extensions.
- A domain (`erp.example.com`) whose DNS points to the server, and ports 80 and 443 open to it. Caddy requests the
  certificate from Let's Encrypt through those ports.
- Email and password for the first administrator.

## Start in five steps

```bash
git clone https://github.com/Noruka/DotFoundry.git && cd DotFoundry
cp .env.example .env            # and fill it in: passwords, administrator and domain
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml logs -f web   # until "Application started"
```

1. **Clone** the repository (or download the released version you want to use).
2. **Fill in `.env`** from [`.env.example`](../.env.example): `POSTGRES_PASSWORD` (long and random,
   `openssl rand -base64 32`), `DOTFOUNDRY_ADMIN_EMAIL`, `DOTFOUNDRY_ADMIN_PASSWORD` (at least 12 characters) and
   `DOTFOUNDRY_DOMAIN` (the domain, without `https://`). `.env` is not committed to the repository.
3. **Start** with the main compose file and the Caddy one (`deploy/docker-compose.caddy.yml`). The first time it builds the
   image, which takes a few minutes. Three containers come up: `web` (the application on internal port 8080), `postgres` (no
   published ports) and `caddy` (80 and 443, with automatic TLS).
4. **Sign in** at `https://<your domain>` with the administrator. The first startup creates the `default` organization, its
   `production` environment and the `Main` company (see [environments.md](environments.md)). Turn on two-step verification in *My settings*
   (see [security.md](security.md#local-sign-in)).
5. **Install extensions**: the instance starts empty, with the administrator's home page. An extension is a `.nupkg`
   that is uploaded in *Extensions* (Ctrl+K) or installed from a NuGet gallery registered in the Admin center,
   `/admin/package-feeds` (see [galleries.md](galleries.md)). To try it out, the sample extensions in the
   [DotFoundry-samples](https://github.com/Noruka/DotFoundry-samples) repository are packed with `dotnet pack Acme.Customers -c Release`
   (see [samples.md](samples.md)).

To write your own extensions: `dotnet tool install --global DotFoundry.Tool` and `dotnet dotfoundry new` (see
[Create an extension](sdk/create-extension.md)).

## Using the published image

Every release also publishes the web host image to `ghcr.io/noruka/dotfoundry` (`:<version>` and `:latest`), so the
server does not need to build it. Add `deploy/docker-compose.image.yml` after the other compose files and choose the
version in `.env` with `DOTFOUNDRY_VERSION=0.6.0` (without it, `latest`, the newest stable release):

```bash
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml -f deploy/docker-compose.image.yml up -d
```

The compose files are still needed, so clone the repository (or download them from the tag of that version). Pin a version in
production: the instance then only changes version when you change `DOTFOUNDRY_VERSION`. `DOTFOUNDRY_IMAGE` points to
another registry with the same image, such as a Docker Hub mirror. The image is built by the release workflow and its
provenance is signed: `gh attestation verify oci://ghcr.io/noruka/dotfoundry:0.6.0 --repo Noruka/DotFoundry`.

## With another proxy (nginx, Traefik, your provider's)

If the server already has a proxy with TLS, do not use the Caddy compose file: publish the web host port only on the machine and
tell the application its public address. A `docker-compose.override.yml` next to the main one (Docker reads it automatically):

```yaml
services:
  web:
    ports:
      - "127.0.0.1:8080:8080"
    environment:
      DotFoundry__PublicUrl: https://erp.example.com
```

The proxy must:

- forward `X-Forwarded-For` and `X-Forwarded-Proto`. The application only accepts them from `DotFoundry:Proxy:KnownNetworks`,
  which by default are the machine itself and the private networks; if the proxy comes from another network, add it
  (`DotFoundry__Proxy__KnownNetworks__0=203.0.113.0/24`);
- let **WebSocket** through (`Upgrade`/`Connection`): the UI is Blazor Server and does not work without it;
- not cache anything from the application.

With nginx, for example:

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;   # map $http_upgrade $connection_upgrade { default upgrade; '' close; }
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 1h;
}
```

`DotFoundry__PublicUrl` is required in production: with it, the token issuer and the sign-in redirects
do not depend on the `Host` header (see [security.md](security.md), "Public address and proxies").

## Without Docker

The host is an ordinary ASP.NET Core application: `dotnet publish src/DotFoundry.Host.Web -c Release -o /opt/dotfoundry` with
the .NET 10 SDK, a PostgreSQL 18 whose user can create databases (each environment is a database) and the same
variables the compose file sets (`ConnectionStrings__dotfoundry`, `DOTFOUNDRY_KEYS_PATH`, `Storage__LocalPath`,
`DOTFOUNDRY_ADMIN_*`, `DotFoundry__PublicUrl`, `ASPNETCORE_URLS`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED`), for example in a
systemd service. The keys and files folders must survive upgrades.

## What to back up

| What | Where | Why |
| --- | --- | --- |
| Databases | `dotfoundry-postgres` volume | The control plane, security, Hangfire and one database per environment |
| Keys | `dotfoundry-keys` volume | Cookies, tokens and everything encrypted (`[Secret]`, gallery passwords). Without them nothing can be decrypted |
| Files | `dotfoundry-files` volume (or the S3 bucket) | Attachments, `[Media]` fields and Report Inbox reports |
| Configuration | `.env` | Passwords and domain |

Backup of the databases, with the instance running:

```bash
docker compose exec -T postgres pg_dumpall -U dotfoundry | gzip > dotfoundry-$(date +%F).sql.gz
```

Take it off the server together with a copy of the `dotfoundry-keys` and `dotfoundry-files` volumes. Restoring means
starting an empty PostgreSQL, loading the dump with `psql` and putting back the two volumes before starting `web`. More details
(environment recycle bin, backup before updating an extension) in [deployment.md](deployment.md#backups).

## Upgrading

```bash
git pull                     # or switch to the tag of the new version
docker compose -f docker-compose.yml -f deploy/docker-compose.caddy.yml up -d --build
```

With the published image, change `DOTFOUNDRY_VERSION` in `.env` (and update the compose files to that tag) and run
`docker compose ... -f deploy/docker-compose.image.yml pull web` followed by the same `up -d` without `--build`.

Make the backup first. At startup, the host applies the schema changes that only add or widen
(`SchemaSynchronizer`) and the security migrations; there are no migrations to run by hand. Installed extensions
are loaded again at startup; one that does not load (for example, because a dependency is missing) stays as
*Failed* with the reason in *Extensions*, without preventing the rest from starting. If the new version changes `DotFoundry.Sdk`,
first check that your extensions compile against it (`dotnet dotfoundry check`) and read the release notes before
skipping several versions.

## Decisions worth knowing

- **A single replica.** The per-IP limits, job locks and gallery memory live in the process: do not
  scale `web` to several replicas (see [security.md](security.md), "Single-instance limits").
- **Who uploads extensions.** Only the instance staff (`Administrator` role): an extension runs with full
  trust inside the process, and IL inspection is a safety net, not a boundary
  ([security.md](security.md)). Only install extensions from people you trust.
- **Database user.** The host moves itself on startup to a PostgreSQL role without superuser rights
  (`dotfoundry_app`) and each environment connects with its own role; nothing to configure
  ([deployment.md](deployment.md#database-user)).
- **Sign-in.** By default, local users (`DotFoundry__Identity__Mode=Local`). To sign in with Entra ID,
  Google, Keycloak or another OpenID Connect provider, `Oidc` (see [security.md](security.md)).
- **Files.** Stored in each environment's database by default (backed up with it). To keep them out of PostgreSQL,
  choose S3 (any compatible service) or a folder on a volume on the Admin center's *File storage* page, or a store an
  extension adds (see [file-storage.md](file-storage.md) and [deployment.md](deployment.md#files-database-local-disk-or-s3)).
  `Storage__LocalPath` only seeds the folder of that page on the first start.
- **Branding.** Name, icon and colors of the header and the browser tab come from `DotFoundry__Branding__*` (see
  [deployment.md](deployment.md#environment-variables) and [ui.md](ui.md)). Platform staff can also change them, and the
  theme colors, in the Admin center *Branding* page without redeploying
  ([ui.md](ui.md#branding-from-the-admin-center)).
- **Email for people.** Password reset and welcome links need the instance's own email account: set it up after the
  first start in the Admin center *Instance Email* page, and edit the emails' texts in *System Email Templates*
  ([email.md](email.md#instance-email)). Until then, only an administrator can set passwords.
- **Selling environments.** To run environments in their own container and limit what each organization uses, add
  `deploy/docker-compose.containers.yml` to the compose command and turn on quotas if you need them
  ([hosting.md](hosting.md), [quotas.md](quotas.md)). Both are off by default.

## License: what the MPL-2.0 asks of you

- You can use the instance for whatever you want, including commercial purposes, and charge for it.
- The **extensions** you write with `DotFoundry.Sdk` are your own files: they can be private and have whatever license you
  want. The template and the samples are MIT-0 so that the code they generate or you copy is yours without conditions.
- If you **modify DotFoundry files** and distribute the result (an image, a package, a binary), you must
  publish the source of those modified files under the same license. The simplest way is to propose the change to the
  project ([CONTRIBUTING.md](../CONTRIBUTING.md)).
- Keep the license notices and the third-party ones ([THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)).

This is a summary; what counts is the text of the [license](../LICENSE).
