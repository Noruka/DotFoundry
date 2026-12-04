# Security

## Reporting a vulnerability

Do not open a public issue. Report it privately through GitHub:
[report a vulnerability](https://github.com/Noruka/DotFoundry/security/advisories/new) (the repository's **Security**
tab, **Report a vulnerability**). Include the version or commit, how to reproduce it and its impact.

What to expect:

- An acknowledgement within 7 days, and a first assessment (accepted or declined, with the reason) within 14 days.
- A fix in the latest version as soon as it is ready, normally within 90 days of the report. The advisory is published
  with the release that fixes it, crediting the reporter unless they prefer otherwise.
- Please keep the details private until the advisory is published.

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
