# Debugging extensions

**English** · [Español](es/debugging.md)

What a developer needs to debug an extension against what runs in an environment (2026-12-08): symbols in every
assembly, a **symbol feed** per environment that serves exactly the packages installed there, and **debug sessions**
that record what extension code does in chosen executions and replay it in VS Code, or, in a sandbox, stop it live at
the breakpoints of an attached VS Code.

The platform never attaches a .NET debugger to a running environment: a breakpoint there would stop every thread of the
process, which serves every organization. Debugging is owned by the platform instead and scoped to one session: only
the executions a debug session targets are recorded, and nothing pauses except, in a sandbox, the executions of a live
session, each on its own thread. On an instance that runs on the developer's own machine, any .NET debugger can be used
as well (see [Debugging on your own instance](#debugging-on-your-own-instance)).

## Symbols in packages

- A package can be debugged when each of its assemblies has a **portable PDB**, either embedded in the assembly or as a
  `.pdb` next to it in `lib/<framework>/`. The template sets `<DebugType>embedded</DebugType>`; the platform packages do
  the same (`Directory.Build.props`, with Source Link to the commit).
- `ExtensionPackageReader` reads the `.pdb` files of the package and keeps only those whose id matches the one recorded
  in the assembly (`PackageSymbols.Matches`): a PDB built from other sources would point at the wrong lines.
  `PackageContents.WithoutSymbols` lists the assemblies with neither.
- `ExtensionLoadContext` loads each assembly together with its separate PDB (`Symbols`), so stack traces of extension
  errors carry file and line. Embedded PDBs need nothing else.
- Validation adds a line to the report: `OK  Symbols (PDB) for every assembly` or
  `WARN No symbols (PDB) for …` (`DF0430`). A package without symbols is still valid and can be installed.

## The symbol feed of an environment

A read-only NuGet v3 feed at `/{organization}/{environment}/_feed/v3/index.json` (`SymbolFeedEndpoints`,
`SymbolFeed`). It serves:

| Package | Version | Where it comes from |
| --- | --- | --- |
| Every extension package installed in the environment | The installed one | The stored `.nupkg`, byte for byte, PDBs included; only its structure if the extension hides its code (below) |
| `DotFoundry.Sdk`, `DotFoundry.Testing` | The instance's (`PlatformSdkVersion`) | A redirect to `DotFoundry:SymbolFeed:PlatformPackagesAddress` (nuget.org's flat container by default) |

- Only the flat container (`PackageBaseAddress/3.0.0`) is offered: `index.json` of a package lists its versions and
  `{id}.{version}.nupkg` downloads it. That is all `dotnet restore` needs; searching the feed is not supported.
- `/_feed/manifest.json` lists the same packages with their kind, whether they have symbols and whether they show their code, plus the instance
  version and the feed address. `dotnet dotfoundry symbols` reads it.
- Every request needs an **M2M API client**: its token (`Authorization: Bearer`) or, because NuGet only sends a user
  name and password, HTTP Basic with its client id and secret (`SecurityDefaults.ClientBasicScheme`, accepted only by
  the feed). The client's environment restrictions apply as in the API. Without credentials the feed answers 401 with a
  `Basic` challenge.
- The client must also be allowed to open the **Symbol packages** page in that environment (a page permission in one
  of its roles' permission sets); otherwise 403 with `DF0431`. Clients with the Administrator role can.
- Requests count toward the client's API rate limit (`DotFoundry:Api:RequestsPerMinute`).

### Hiding an extension's code

An extension that people may build on but should not read declares it in its `App.cs`:

```csharp
[assembly: Extension("contoso.pricing", ShowMyCode = false)]
```

`ShowMyCode` is `true` by default: the feed serves the package as it was installed. With `false` (2026-12-19):

- The feed serves a **reference package** (`ReferencePackage`) built from the installed one when it is downloaded: every
  assembly keeps its types, members, signatures, attributes and resources, every method body becomes `throw null`, it
  carries no PDB (neither embedded nor next to it, so no embedded sources either) and it is marked
  `[ReferenceAssembly]`, so the runtime refuses to run it. `.pdb`, `.cs`, `src/` and the package signature are left out.
  A project that depends on the extension restores and compiles against it as usual.
- The real assemblies never leave the server: the environment keeps running the installed package.
- The page, the manifest and `dotnet dotfoundry symbols` show it as *code hidden* and without symbols.
- The extension is **not instrumented** for debug sessions, even in a sandbox: a session would show its lines and local
  values. Its own developers debug it from a build with `ShowMyCode = true` or from their own environment.
- It is a property of the extension version: a later version can change it.

### Symbol packages page

*Symbol packages* (Ctrl+K, Administration) lists what the feed serves: package, version, kind (Extension or Platform),
name, whether it has symbols and whether it shows its code. *Feed address* shows the feed URL of the environment (with the instance's public
address when `DotFoundry:PublicUrl` is set) and the command to connect a project to it.

### Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `DotFoundry:SymbolFeed:Enabled` | `true` | `false`: the feed answers 404 in every environment |
| `DotFoundry:SymbolFeed:PlatformPackagesAddress` | `https://api.nuget.org/v3-flatcontainer/` | Flat container the platform packages are downloaded from |

## Connecting a project: `dotnet dotfoundry symbols`

```bash
export DOTFOUNDRY_CLIENT_ID=<client id>
export DOTFOUNDRY_CLIENT_SECRET=<secret>
dotnet dotfoundry symbols https://erp.example.com/contoso/production
dotnet restore
```

The command (`tools/DotFoundry.Cli/SymbolsCommand.cs`):

1. Reads the environment's manifest with the client's credentials and prints each package with its version and
   whether it has symbols.
2. Adds the source `dotfoundry-<organization>-<environment>` (`--source-name` changes it) to the project's
   `nuget.config` (`--project`, the current folder by default), creating the file with nuget.org if there is none and
   replacing the source if it was already there. The credentials are the client id and
   `%DOTFOUNDRY_CLIENT_SECRET%`: NuGet reads the secret from the variable, it is never written to the file.
3. Warns when a project file references a `DotFoundry.Sdk` version other than the environment's.

Then the project can reference any installed extension (`<PackageReference Include="contoso.sales" Version="1.4.0" />`)
and restore the exact version and symbols that run in the environment. Errors are `DF0349`.

## Debug sessions

A debug session records, for the executions it targets, every line of extension code they run with the values in scope,
the exceptions thrown in or through extension code, and optionally the SQL they send. When the session closes, the
recording is saved as an encrypted **snapshot** that its owner downloads and replays in VS Code.

### Instrumented packages

- When an environment is instrumented, `ExtensionLoadContext` rewrites each package assembly with Mono.Cecil
  (`PackageInstrumenter`) before loading it: before every sequence point of the PDB it inserts
  `if (DebugProbe.Armed) DebugProbe.Hit(method, point, values)`, where the values are `this`, the parameters and the
  locals in scope at that line. Branches and exception handlers are retargeted so the code behaves as the original.
  Pointers, ref structs and pinned locals are not captured.
- `DebugProbe.Armed` is a static flag, on only while some debug session is open in the process; otherwise a probe
  costs one field read. The instrumented assembly gets its own portable PDB, so stack traces keep their lines.
- An assembly without symbols, or one the instrumenter cannot rewrite, is loaded as it is and logged with `DF0435`;
  its code runs but is not recorded.
- **A sandbox is always instrumented. A production environment only in debug mode** (*Debug Setup*, *Turn on debug
  mode*), which lasts `DebugModeHours` (24 by default) and then turns itself off. Turning it on or off reloads the
  environment's extensions, like a reinstall; open pages ask to reload. Without debug mode a production environment
  refuses debug sessions with `DF0434`.

### What a session records

Each session has a **target**, chosen with the action that opens it:

| Target | Opened from | Records |
| --- | --- | --- |
| Next session | *Debug sessions*, *Debug my next session*; *Active sessions*, *Debug this user's next session* | The next browser tab the user opens in the environment |
| Open session | *Active sessions*, *Debug this session* | A browser tab already open, from its next action on |
| Next API requests | *Debug next API requests* | The next N requests of an API client (or of the user) |
| Requests with the header | *Debug requests with a header* | Only the requests that carry the session's `DotFoundry-Debug` header |
| Next job run | *Debug next job run* | The next N runs of a job or of a job queue entry (by id) |

- Every action, request and job run is tagged with its **origin** (`ExecutionOrigin`: browser tab, API request or job
  run, with its user and client), which `SessionRegistry` lists while it lasts. When extension code starts running
  (`ExtensionExecution`) and a session is armed, `DebugSessions.Match` decides whether that origin belongs to an open
  session; nested executions inherit the decision. A record saved or deleted from a page or the API and a field validated
  without data access run table code outside an execution; `DebugWatch` matches them the same way, so their table hooks
  and validation rules are recorded as an execution too.
- A job queue entry enqueued by a recorded execution keeps the session (`job_queue_entry.debug_session_id`), so its run
  is recorded too while the session is open.
- The `DotFoundry-Debug` header is a random token shown only to the session's owner. A request is matched only when the
  token is right and the caller is the owner or the client named in the session; otherwise it is ignored and logged
  with `DF0437`.
- Snappoints (`File.cs:42`, separated by commas) limit the recording to those lines; empty records every line.
- A session closes when its owner closes it, when it has recorded what it was asked for (its requests or runs, or the
  browser tab it followed closed), or after `MaxSessionMinutes`. A session left open when the process stopped is
  marked *Lost* the next time sessions are opened.
- A browser tab being recorded shows a warning (*This session is being debugged*).

### Values

`DebugValueWriter` writes each value as text with its type, and expands objects up to `ValueDepth` levels and
`ValueItems` items: only extension types, table rows, compiler-generated types (closures, async state) and collections
are expanded; other types are written with their `ToString`. Fields marked `[Secret]` and members whose name looks like
a password, secret or token are written as `***`. With *Record Table Values* off in *Debug Setup*, table rows only show
their type and key. Rows of a table the session's opener cannot read also only show their type and key, even when the
target user can read them: debugging someone else never shows more data than the opener could see (a super user sees
everything). SQL commands are recorded when the session asks for it, always with parameter values masked.

### Snapshots

- When the session closes, `DebugSessions` writes the `.dfsnap`, encrypts it with Data Protection (purpose
  `DotFoundry.Debugging.Snapshot.v1`) and stores it in `debug_snapshot` in the environment's database.
- Only the user who opened the session can download it (*Download snapshot*), otherwise `DF0436`. Snapshots are deleted
  after `SnapshotRetentionDays` (7) by the recurring job `dotfoundry:debug-snapshots`; the session row stays.
- A recording stops adding lines at `MaxEvents` events or `MaxSnapshotBytes` and is marked truncated; exceptions and
  the end of each execution are still recorded.

### Who can debug

- Opening a session for one's own next browser tab, own API requests or header requests needs permission to open the
  *Debug sessions* page; debugging other users' tabs, API clients or jobs also needs *Active sessions* and permission
  to modify *Debug Setup*. Otherwise `DF0433`.
- A user whose tab starts being recorded gets a notification once, with who is recording and until when.
- Platform staff who are not members of the organization can only debug its environments after an owner allows it in
  *Debug Setup* (*Allow platform staff for 24 hours*, *Withdraw platform staff*).
- At most `MaxSessionsPerEnvironment` sessions are open per environment (`DF0438`).

### Pages

*Debug sessions*, *Active sessions* and *Debug Setup* are in Ctrl+K (Administration). *Debug sessions* lists the
sessions of the environment with their target, status, executions, recorded lines and snapshot; its card shows the
debug header to the owner, and *Attach debugger* what a debugger needs to attach to a live session. *Active sessions*
also [closes sessions](environments.md#active-sessions).

### Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `DotFoundry:Debugging:Enabled` | `true` | `false`: no session can be opened and nothing is instrumented (`DF0432`) |
| `DotFoundry:Debugging:MaxSessionMinutes` | `30` | Longest a session stays open |
| `DotFoundry:Debugging:MaxSessionsPerEnvironment` | `5` | Open sessions per environment |
| `DotFoundry:Debugging:DebugModeHours` | `24` | How long a production environment stays in debug mode |
| `DotFoundry:Debugging:SnapshotRetentionDays` | `7` | Days a snapshot is kept |
| `DotFoundry:Debugging:MaxEvents` | `20000` | Events recorded before the snapshot is truncated |
| `DotFoundry:Debugging:MaxSnapshotBytes` | `67108864` | Size of the events before the snapshot is truncated |
| `DotFoundry:Debugging:ValueDepth` | `3` | Levels an object is expanded |
| `DotFoundry:Debugging:ValueItems` | `64` | Items recorded per collection |
| `DotFoundry:Debugging:ValueTextLength` | `4096` | Characters recorded per value |
| `DotFoundry:Debugging:LiveStopsPerEnvironment` | `2` | Executions stopped at the same time in an environment |
| `DotFoundry:Debugging:LiveStopsPerInstance` | `10` | Executions stopped at the same time in the process |
| `DotFoundry:Debugging:LiveAutoContinueMinutes` | `10` | Minutes after which a stop continues by itself |

## The snapshot format (`.dfsnap`)

A zip with three entries:

- `manifest.json`: `format` (1), `platformVersion`, `environment`, `environmentType`, `session` (id, description,
  target, owner, opened, closed, status), `executions`, `events`, `truncated`, `failure` and `assemblies` (name,
  version, extension, MVID and PDB id of each assembly that ran).
- `methods.json`: `methods`, each with `id`, `assembly`, `type`, `name` and its `points` (index, document, line,
  column, end line and end column).
- `events.jsonl`: one JSON object per line, in order, each with `seq`, `ms` (since the session opened), `kind` and
  `exec` (the execution number):
  - `start`: `origin` (`ui`, `api`, `job`), `session`, `user`, `entry` (page, `METHOD path` or job).
  - `hit`: `method`, `point`, `line`, `file`, `depth`, `frames` (type, method, file and line of each extension frame,
    innermost first) and `values` (`{"n": name, "t": type, "v": text, "c": [children]}`).
  - `exception`: `type`, `message`, `frames`.
  - `sql`: `command`, `parameters` (names only), `duration` in milliseconds.
  - `end`.

## Replaying a snapshot: `dotnet dotfoundry debug`

- `dotnet dotfoundry debug <file.dfsnap>` prints a summary: each execution with its origin, recorded lines, exceptions
  and SQL. Errors are `DF0439`.
- `dotnet dotfoundry debug --dap` is a Debug Adapter Protocol server over standard input and output
  (`tools/DotFoundry.Cli/Debugging/ReplayAdapter.cs`). Each execution is a thread and each recorded line a stop with
  its stack and variables. Continue goes to the next breakpoint or exception; step over, into and out follow the
  recorded call depth; step back and reverse continue walk backwards. SQL appears in the debug console. Evaluating only
  reads recorded variables (`total`, `customer.Name`); nothing runs.
- Source files are found at the recorded path or, when the package was built elsewhere, under `sourceRoot` by the
  longest matching path suffix.
- The VS Code extension in `tools/vscode-dotfoundry` registers the `dotfoundry` debug type and starts the adapter:

```json
{
  "type": "dotfoundry",
  "request": "launch",
  "name": "Replay DotFoundry snapshot",
  "snapshot": "${command:dotfoundry.pickSnapshot}",
  "sourceRoot": "${workspaceFolder}",
  "stopOnEntry": true
}
```

## Live debugging in a sandbox

In a sandbox, a debug session can also be **live**: an attached debugger sets breakpoints and the session's executions
stop there, each on its own thread, while the rest of the environment goes on. Only the user, request or job run the
session targets waits; other users of the sandbox are not affected.

- Opening a session with **Live (sandbox)** on (in *Debug my next session*, *Debug next API requests*, *Debug requests
  with a header* or *Debug next job run*) is refused outside a sandbox with `DF0450`. A live session records every line
  (snappoints do not apply) and still saves its snapshot when it closes.
- The message that opens it, and *Attach debugger* later, show its owner the environment (`tenant/environment`), the
  session id and its token. The debugger connects to the WebSocket `/{tenant}/{environment}/_debug/{session}` with the
  token in the `DotFoundry-Debug` header (`LiveDebugEndpoints`); a wrong environment, session or token, a session that
  is not live or a second debugger are refused with `DF0452`. With a container per environment the gateway forwards
  the WebSocket to it.
- `LiveDebugger` decides at each recorded line whether to stop: a breakpoint (file name and line), a step (over: same
  or lower depth; into: next line; out: lower depth), a pause request, or an exception when the debugger asked for
  them. A stopped execution blocks its thread on the probe until the debugger continues or steps.
- Limits: at most `LiveStopsPerEnvironment` stopped executions per environment and `LiveStopsPerInstance` per
  process; beyond that a line runs on and `DF0451` is logged. A stop continues by itself after
  `LiveAutoContinueMinutes`. Detaching, closing the session or its expiry resume every stopped execution.
- The debugger only reads: the values recorded at the stop, with no value editing, jump to line or expression
  evaluation. The browser tab being debugged shows the usual warning.

### Attaching VS Code

`dotnet dotfoundry debug --dap` also accepts an `attach` request (`ReplayAdapter.Live.cs`): it connects to the session,
sends the breakpoints and the exception filter (*Exceptions in extension code*), shows each running execution as a
thread and each stop with its stack and variables. Step back and reverse continue are only available in a replay. The
token is read from `token` or from the `DOTFOUNDRY_DEBUG_TOKEN` environment variable. With `sessionFile`, the address,
environment, session and token come from the file that `dotnet dotfoundry publish --debug` writes
(`obj/dotfoundry/debug-session.json`), which is what F5 of a project made by `dotnet dotfoundry new` uses (see
[Publishing to a sandbox from the editor](developer-publish.md#f5-in-vs-code)); the other properties override it.

```json
{
  "type": "dotfoundry",
  "request": "attach",
  "name": "Attach to DotFoundry sandbox",
  "address": "https://erp.example.com",
  "environment": "tenant/sandbox",
  "session": "00000000-0000-0000-0000-000000000000",
  "sourceRoot": "${workspaceFolder}"
}
```

### Visual Studio and Rider (planned)

Not implemented yet. Both IDEs can reuse the same adapter, `dotnet dotfoundry debug --dap`, for snapshot replay and
live sessions in any sandbox, remote ones included:

- **Visual Studio**: a VSIX that registers the adapter with Visual Studio's Debug Adapter Host (a `.pkgdef` engine
  entry) and a launch profile for F5. Visual Studio stops and resumes all threads together, so the adapter needs a mode
  where continuing resumes every stopped execution; Visual Studio has no step back or reverse continue.
- **Rider**: a plugin with a Debug Adapter Protocol client that mirrors Rider's own C# line breakpoints to the adapter
  and starts `publish --debug` before attaching.

Until then, Visual Studio and Rider debug extensions on an instance of one's own (next section).

## Debugging on your own instance

When the instance runs on the developer's machine (the host started from this repository, see
[Development](development.md)), nobody else uses the process, so Visual Studio, Rider or VS Code with the C# Dev Kit can
debug it like any ASP.NET Core application: breakpoints in the extension's own project, conditions, expression
evaluation, editing values and the whole stack. A breakpoint stops the whole host, which is why this is only for an
instance of one's own and never for a shared one.

- `ExtensionLoadContext` loads each assembly of an installed package from memory together with its PDB
  (`LoadFromStream(assembly, symbols)`), so the debugger gets the symbols without any file on disk. The PDB of an
  instrumented assembly is rewritten with it, so the lines stay the same.
- Breakpoints bind when the package loads: at startup, and again each time a new version is installed or the package
  is reloaded while the debugger stays attached.
- The PDB records the paths of the source files where the package was built. Built on the same machine, the debugger
  opens the project's files directly; a package built in CI (`ContinuousIntegrationBuild`) has `/_/` paths and needs
  Source Link or a source mapping in the IDE.
- A package built in `Release` is optimized: with **Just My Code** on, Visual Studio and Rider treat it as external code
  and its breakpoints never bind. Build the package in `Debug` for debugging, or turn Just My Code off.

### Visual Studio

1. Open `DotFoundry.slnx` and add the extension's project to the solution (or open it in a second window).
2. Start `DotFoundry.Host.Web` with **F5** (profile `https`). To use a host that is already running instead, use
   **Debug > Attach to Process** (Ctrl+Alt+P) on the `dotnet` process running `DotFoundry.Host.Web.dll` with code type
   *Managed (.NET Core, .NET 5+)*; **Reattach to Process** (Shift+Alt+P) repeats it after a restart.
3. Install the package in a sandbox (*Extensions* page, or `dotnet dotfoundry publish`) and set breakpoints in the
   extension's files.

### Rider

1. Open `DotFoundry.slnx` and attach the extension's project to the solution (*Add > Existing Project*).
2. Debug the `DotFoundry.Host.Web: https` run configuration, or use **Run > Attach to Process** on the running host.
3. Install the package in a sandbox and set breakpoints in the extension's files.

The development loop is publish and reattach: keep the debugger attached, run `dotnet dotfoundry publish` (or install
the new package) after each change, and the breakpoints bind on the new version as it loads; after restarting the host,
**Reattach to Process** in Visual Studio or **Run > Reattach to Process** in Rider attaches again in one step.

Packages loaded before the debugger attaches may not bind with every debugger; starting the host from the debugger, or
reinstalling the package after attaching, always works.

## Decisions (2026-12-08)

- A sandbox is always instrumented; a production environment only in debug mode, for 24 hours.
- Snapshots are allowed in production environments.
- The replay targets VS Code first.
- SQL recording is optional per session, with parameter values masked.
- Platform staff debug an organization's environments only after an owner allows it.
- Packages without symbols install with a warning (`DF0430`) and are not recorded.
- An extension can hide its code (`ShowMyCode = false`, 2026-12-19): the feed serves its reference package and it is
  never recorded.
- The feed serves the SDK and the test kit.
- No expression evaluation: only recorded values can be read.
- Live debugging only in sandboxes, at most 2 stopped executions per environment and 10 per instance, each continuing
  by itself after 10 minutes; the debugger only reads.
- Snapshots are stored encrypted in the environment's database (`debug_snapshot`), not in the file store; permissions
  to debug are the permissions to open the *Debug sessions* and *Active sessions* pages rather than new permission
  types.
- On an instance of one's own, any .NET debugger can debug the host (2026-12-19): nothing is shared, so stopping the
  process harms no one.
