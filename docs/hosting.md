# Container per environment

**English** · [Español](es/hosting.md)

Optional (2026-12-08). By default every environment runs inside the one DotFoundry process, which is what a company
hosting its own instance needs. An instance that sells environments to other organizations (a SaaS) can instead run each
environment, or only some of them, in its **own container**: a busy or misbehaving environment then has its own CPU and
memory limits, can be stopped when nobody uses it and can be moved without touching the rest. Nothing changes for an
instance that does not configure it.

## How it works

The same image runs in two roles:

- **Main instance** (the usual process, also called the gateway): sign-in, the Admin center, provisioning, the
  environments that stay in process and a reverse proxy (YARP) for the others.
- **Environment container** (worker): the same image started with `DotFoundry__Hosting__Environment=<name>`. It loads only
  that environment, keeps its Hangfire jobs in that environment's database (schema `hangfire`) and runs every queue except
  `environments`, which belongs to the main instance.

Each environment has a **Hosting** field (`dotfoundry_control.environment.hosting`): `InProcess` (default) or `Container`.
Instances can mix both and move environments one by one.

```
browser ──► main instance ──┬─► /admin, /account, in-process environments (as always)
                            └─► /{organization}/{environment}/… of a container environment
                                   └─► http://dotfoundry-env-{environment}:8080 (YARP: pages, circuit, WebSockets, API, files)
```

A request to `/{organization}/{environment}/…` of a container environment:

1. Counts against the environment's requests per minute when [quotas](quotas.md) are on (429, `DF0423`).
2. Starts the container if it is stopped and waits until it answers `/alive` (`DotFoundry:Hosting:StartTimeout`, 90 s);
   if it does not, 503 with `Retry-After` (`DF0442`).
3. Is forwarded with `X-Forwarded-For/Proto/Host`; the container trusts them because it is on a private network.

The Blazor circuit is a WebSocket through the main instance, so an open tab keeps its environment awake.

### Sleeping and waking

Once a minute the main instance (`ContainerSleeper`):

- stops a container environment that is not **always on** after `IdleMinutes` without requests (30 by default; the plan's
  value when quotas are on) and with no request in progress;
- starts an always-on environment that is not running, and any environment with a ready job queue entry due in the next
  two minutes, so scheduled jobs run while nobody is using it.

**Always on** is a field of the environment; empty means production environments are always on and sandboxes sleep.

### Tiers

An **environment tier** (`dotfoundry_control.environment_tier`, Admin center *Environment tiers*) sets database connections
and parallel jobs and, in a container, CPU (cores) and memory (MB). An environment without a tier uses the instance
defaults. A container takes a new tier when it is recreated, which happens right after the change. In process, the
connection pool takes it the next time the environment is loaded.

### Moving an environment

Platform staff use **Move to its own container** and **Move to the main instance** on the environment card or list
(`DF0445` for anyone else or for an environment that is not active). The move is a job on the `environments` queue:

- To a container: the environment is unloaded from the main instance and its container starts with the next request.
- Back: the container is removed and the environment is loaded in process.

Open sessions reconnect. Creating and copying an environment can also choose its hosting; a container environment is
prepared in process (database, schema, first company) and then handed to its container. A copy starts without the
source's queued Hangfire jobs. Deleting an environment removes its container.

## Docker provider

The only provider for now (`DotFoundry:Hosting:Provider=Docker`), for Docker Compose and Coolify. The main instance talks
to the Docker Engine API, preferably through a socket proxy that only allows container operations
(`deploy/docker-compose.containers.yml` adds one). Each environment container:

- copies the **template container** (by default the main instance's own container, found by its host name): its image,
  environment variables, volumes (`dotfoundry-keys`, `dotfoundry-files`) and a network, but **not its labels**, so the
  public proxy (Traefik in Coolify, Caddy) never routes the domain to it, and not the Docker socket;
- does **not** get the secrets it does not need (2026-12-21): `DOTFOUNDRY_ADMIN_*`, `POSTGRES_*`, `PGPASSWORD`,
  `PGPASSFILE`, `PGSERVICEFILE`, the main instance's `DotFoundry__Hosting__*` and the prefixes listed in
  `DotFoundry__Hosting__Docker__WithheldVariables__0…`; its connection string is the platform role's (`<user>_app`, see
  [security](security.md#environment-isolation)), never the configured superuser's;
- mounts the Data Protection keys **read-only** and does not create keys: only the main instance writes them;
- never joins a network where the Docker API is reachable: it takes the first network of the template whose subnet does
  not hold the address of `DotFoundry__Hosting__Docker__Endpoint`, and refuses to start (`DF0634`) if there is none or
  if the configured network is one of them. Whoever reaches a socket proxy that allows `POST` on containers can start a
  privileged container and own the host, so `deploy/docker-compose.containers.yml` puts the proxy on a network of its
  own (`docker-api`, internal) that only the main instance joins;
- is named `dotfoundry-env-{environment}`, listens on port 8080 and is reached by that name on the shared network;
- gets `DotFoundry__Hosting__Environment`, `__Database`, `__ParallelJobs` and, with a tier, `DotFoundry__EnvironmentMaxPoolSize`,
  CPU (`NanoCpus`) and memory limits;
- is labelled with the image it was created from and is recreated when the main instance runs a newer image.

With `DotFoundry:Hosting:Docker:Image` the containers use a registry image instead (pulled if missing), such as the one the
release workflow publishes to `ghcr.io/<owner>/dotfoundry:<version>`.

## Configuration

| Variable | Default | Purpose |
| --- | --- | --- |
| `DotFoundry__Hosting__Provider` | `None` | `Docker` lets the main instance start environment containers |
| `DotFoundry__Hosting__NewEnvironments` | `InProcess` | Where new environments run unless the Admin center says otherwise |
| `DotFoundry__Hosting__IdleMinutes` | `30` | Minutes without requests before a container environment that is not always on is stopped |
| `DotFoundry__Hosting__StartTimeout` | `00:01:30` | How long a request waits for a container to start |
| `DotFoundry__Hosting__Docker__Endpoint` | `unix:///var/run/docker.sock` | Docker Engine API: the mounted socket or `http://docker-proxy:2375` |
| `DotFoundry__Hosting__Docker__Template` | (this container) | Container whose image, variables, volumes and network are copied |
| `DotFoundry__Hosting__Docker__Image` | (the template's) | Image of the environment containers |
| `DotFoundry__Hosting__Docker__Network` | (the template's first without the Docker API) | Network the environment containers join; refused if it reaches the Docker API (`DF0634`) |
| `DotFoundry__Hosting__Docker__WithheldVariables__0…` | (none) | Prefixes of more variables the environment containers do not copy (a secret only the main instance uses) |
| `DotFoundry__Hosting__Docker__ContainerPrefix`, `__Port` | `dotfoundry-env-`, `8080` | Container names and port |
| `DotFoundry__Hosting__Environment`, `__Database`, `__ParallelJobs` | (set by the main instance) | Make a process the container of one environment; never set them by hand on the main instance |

## Current limits

- **Shared control plane** (2026-12-08). An environment container still connects to the control database
  (`dotfoundry_control`, `dotfoundry_security`) as the platform role and reads the keys volume of the main instance, so
  cookies, API tokens, users and permissions work unchanged. That role can still reach every environment database (it is
  a member of every environment role): extension code reaches only its own through the environment's connection, but a
  compromised container process is not yet confined to its environment. Isolating it (an internal API and a short-lived signed principal instead
  of the control database, its own Data Protection keys) is the next step, together with the environment isolation work.
- One replica per environment container; [single-instance limits](security.md#single-instance-limits) apply to each one.
- Only Docker. Azure Container Apps and Kubernetes providers are planned as separate packages.
- A container environment pending email or webhook work, but no job queue entry, waits until the next request wakes it.

## Errors (`DF0440`–`DF0449`)

`HostingErrors` (`src/DotFoundry.Runtime/Hosting/HostingOptions.cs`); the list is in [errors.md](errors.md#container-per-environment-df0440df0449).

## Tests

`ContainerHostingTests`: the Docker provider's requests against an in-memory Docker API (template copy, labels, tier
limits, recreation after an upgrade, image pull), environments created in a container, moved and deleted, the worker that
loads only its environment, and waking for due jobs and sleeping when idle.
