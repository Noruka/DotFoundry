# Security

## Reporting a vulnerability

Do not open a public issue. Use GitHub's private reporting: the repository's **Security** tab, **Report a
vulnerability**. Include the version or commit, how to reproduce it and its impact. We will answer as soon as we can and
let you know when a fix is published.

## Supported versions

Only the latest published version and the `master` branch receive security fixes.

## Scope

- The platform (`src/`), the tools (`tools/`), the template and the deployment configuration (`Dockerfile`,
  `docker-compose.yml`, `deploy/`) are in scope.
- Extensions run with full trust inside the process and only the instance's staff can upload them: a malicious extension
  installed by an administrator being able to do harm is the intended model, not a vulnerability. The IL inspection
  during validation is a safety net. See [docs/seguridad.md](docs/seguridad.md).
- How to harden an instance (public address, proxies, two-step verification, backups) is described in
  [docs/autoalojamiento.md](docs/autoalojamiento.md) and [docs/seguridad.md](docs/seguridad.md).
