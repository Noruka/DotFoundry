# Publishing to a sandbox from the editor

**English** · [Español](es/developer-publish.md)

The development loop of an extension (2026-12-19): **`dotnet dotfoundry publish`** checks the extension, builds the
package, uploads it to a sandbox and installs it in one step, and VS Code runs it with **F5**, optionally stopping at the
breakpoints of a live debug session. The first time, the developer signs in through the browser with their usual
account; there is no token to create or copy by hand.

It only reaches **sandbox** environments of an instance, the local one or any other, and it needs a platform
administrator (super administrator), the only users who install code (see [Security](security.md)). Production keeps
the usual cycle: upload on the Extensions page and install ([Installing a package](sdk/install-upgrade.md#installing-a-package)).

## The project: `dotfoundry.json`

`dotnet dotfoundry new` writes a `dotfoundry.json` next to the `.csproj` with the targets the extension is published to.
The wizard asks for the first one (`--dev-url`, default `https://localhost:7501`, the development host; `--dev-environment`,
default `default/sandbox`); more can be added by hand:

```json
{
  "defaultTarget": "local",
  "targets": {
    "local": { "url": "https://localhost:7501", "environment": "default/sandbox" },
    "test": { "url": "https://erp.example.com", "environment": "contoso/test" }
  }
}
```

`environment` is `organization/environment`. The file has no secrets and goes into source control. Comments and trailing
commas are allowed. A local instance starts with a production environment only: create a sandbox once in the Admin
center (*Environments*, *New*, type *Sandbox*).

## `dotnet dotfoundry publish`

```bash
dotnet dotfoundry publish                    # the default target
dotnet dotfoundry publish test --open        # another target, then open it in the browser
dotnet dotfoundry publish --debug            # then open a live debug session
```

In the extension's folder, the command:

1. Packs the project in `Debug` (`dotnet pack`, into `obj/dotfoundry/publish`); a build error stops it.
2. Checks the built assembly like [`dotnet dotfoundry check`](sdk/create-extension.md): model errors and APIs an
   extension may not use stop it before anything reaches the instance (`DF0523`). It does not compare with the previous
   published version: a sandbox is for trying changes, breaking ones included.
3. Signs in if it has no token for that sandbox (below).
4. Uploads the package to `/{organization}/{environment}/_dev/packages`. Earlier publishes of the same extension that are
   not installed are deleted, and the same version can be published again: it replaces the installed one.
5. Waits until validation and installation finish and prints the warnings and errors of the report (`-v` prints all of
   it, schema changes included). A package that is not installed ends with `DF0523`; one with bundled libraries that need
   consent waits on the Extensions page of the sandbox.

| Option | What for |
| --- | --- |
| `[target]` | A target of `dotfoundry.json`. Default: `defaultTarget`, or the only one |
| `--project <folder>` | The extension's folder. Default: the current one |
| `--url`, `--environment` | Instead of the target's |
| `--debug` | Then open a live debug session and the browser (see "F5 in VS Code") |
| `--open` | Then open the sandbox in the browser |
| `--timeout <seconds>` | How long to wait for validation and installation. Default: 300 |
| `-v`, `--verbose` | The whole validation report |
| `--sign-out` | Revoke the sandbox's token on the instance, forget it and stop |

Errors: `DF0522` (no target, the instance cannot be reached or refuses, the sign-in was not allowed, `dotnet pack`
failed), `DF0523` (the check or the validation rejected the package), `DF0524` (a wrong `--dev-url` or
`--dev-environment` in `new`). On the instance side, `DF0520` (not a sandbox) and `DF0521` (token refused).

## Signing in through the browser

Without a token for the sandbox, `publish` opens the browser at `/account/developer-authorize` of the instance (and
prints the address, in case it does not open). After the usual sign-in (local password or the configured
[OIDC provider](security.md)), a screen asks to let `dotnet dotfoundry publish` upload and install extensions in that
sandbox. *Allow* sends a one-time code back to the command line, which listens on `http://127.0.0.1` on a free port; the
command line creates an ECDSA P-256 key pair, exchanges the code and the public key for a **developer token** and saves
the token with the private key in `~/.dotfoundry/tokens.json` (readable only by the user), keyed by instance and
sandbox. The next publishes use them without asking.

- The screen refuses a user who is not a super administrator (`DF0120`) and an environment that is not a sandbox
  (`DF0520`); it only sends the code to a loopback address.
- The code is valid for two minutes and once, and only with the PKCE verifier of the command line that asked for it
  (`POST /{organization}/{environment}/_dev/token`). Only the SHA-256 of the token is stored (`developer_token` table
  of the control plane), with its owner, sandbox and expiry.
- A token lasts 8 hours (`DotFoundry:DeveloperPublish:TokenHours`, 1 to 168) and only opens its sandbox. It stops
  working when it expires, when its owner is locked or is no longer a platform administrator, when the environment is
  deleted or stops being a sandbox, or when it is deleted. When the instance refuses the saved token (`DF0521`),
  `publish` signs in again once.
- A token only works from the computer it was issued to: every request carries a `DotFoundry-Proof` header
  (`t=<Unix seconds>;n=<nonce>;s=<signature>`), the ECDSA signature of `METHOD\npath-and-query\nt\nn` with the private
  key. The instance checks it against the public key stored with the token, accepts it for five minutes around its
  clock and only once; otherwise it answers 401 with `DF0632`. A token copied from a log or a proxy is useless without
  the key. A token issued by an older version has no key: the next publish signs in again.
- Every super administrator with an email gets a message when a token is issued (when the instance email is
  configured), with who allowed it, for which sandbox and until when.
- When the instance can start [environment containers](hosting.md), publishing from the command line only works for
  sandboxes in their own container (`DF0633`): code published from a developer's computer never runs inside the main
  instance next to every other environment. `DotFoundry:DeveloperPublish:RequireIsolatedSandbox` (`true` or `false`)
  overrides that default. In container mode the main instance handles the sign-in and the token exchange and forwards
  the rest to the sandbox's container.
- **Developer tokens** in the Admin center (`/admin/developer-tokens`, super administrators) lists every token with its
  owner, sandbox, first characters, expiry and last use; deleting one signs that computer out. `publish --sign-out`
  does the same from the command line.
- `DOTFOUNDRY_DEV_TOKEN` replaces the saved token (a pipeline, for example), together with `DOTFOUNDRY_DEV_KEY`: the
  private key it was issued to (PKCS#8, base64), as `tokens.json` holds it.

## F5 in VS Code

The project also gets `.vscode/tasks.json` and `.vscode/launch.json`:

- **`dotfoundry: publish`**, the default build task (Ctrl+Shift+B): `dotnet dotfoundry publish`.
- **`dotfoundry: publish and debug`**: `publish --debug`, which after installing opens a live debug session on the
  developer's next browser session in the sandbox and writes what the debugger needs to
  `obj/dotfoundry/debug-session.json` (instance, environment, session and its token).
- **F5** runs that task and attaches the DotFoundry debugger of the VS Code extension (`tools/vscode-dotfoundry`) with
  `"sessionFile"`: the browser tab that opens stops at the breakpoints. See
  [Live debugging in a sandbox](debugging.md#live-debugging-in-a-sandbox).

## Rider and Visual Studio

The project also gets `Properties/launchSettings.json` with an `Executable` profile, **DotFoundry: publish**, which runs
`dotnet dotfoundry publish --open` in the project's folder. Rider and Visual Studio list it as a run configuration: *Run*
publishes to the sandbox and opens it. Live debugging with breakpoints needs a debugger that speaks the Debug Adapter
Protocol, which for now is only the VS Code extension: from Rider or Visual Studio, publish with the profile and attach
from VS Code, or replay a snapshot there.

## Endpoints

Under `/{organization}/{environment}/_dev` of a sandbox (`DeveloperPublishEndpoints`), with the developer token in
`Authorization: Bearer` (`DeveloperTokenAuthenticationHandler`, policy `DotFoundry.Developer`), acting as its owner:

| Request | Answer |
| --- | --- |
| `POST packages?file=<name>` with the `.nupkg` as the body | 202 with `id`, `extensionId`, `version`, `status` and `report`; installed as soon as validation accepts it |
| `GET packages/{id}` | The same, until `Installed`, `Invalid`, `Failed` or `NeedsConsent` |
| `POST debug` with `{ "minutes": 30 }` | A live debug session on the caller's next browser session: `session`, `environment`, `token`, `expiresAt` |
| `POST token` (no token) | Exchanges `code`, `codeVerifier` and `redirectUri` of the browser sign-in for `token` and `expiresAt` |
| `DELETE token` | Revokes the calling token |

Errors are `{ "error": { "code", "message" } }`: 401 without a valid token (`DF0521`), 403 outside a sandbox (`DF0520`) or
without permission (`DF0120`), 400 for a package that cannot be read.

## Decisions (2026-12-19)

- Only sandboxes: production keeps the reviewed cycle of the Extensions page.
- Sign-in through the browser instead of tokens created by hand: the developer uses the account and second factor they
  already have, with whatever identity mode the instance runs, and approves each computer explicitly.
- The check runs on the developer's computer before uploading, so a model error does not need a round trip.
