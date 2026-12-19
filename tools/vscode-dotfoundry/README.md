# DotFoundry debugger for VS Code

Two ways to debug a DotFoundry extension: replay a snapshot, or attach to a live debug session in a sandbox.

Replay: replays a debug snapshot (`.dfsnap`) recorded in a DotFoundry environment: every recorded execution is a thread and every
recorded line a stop, with the call stack of the extension's frames and the values captured at that line. Continue goes to
the next breakpoint or exception, step over/into/out follow the recorded calls, and step back and reverse continue walk the
recording backwards. Nothing runs: only recorded values can be inspected. See `docs/debugging.md` in the DotFoundry
repository.

## Requirements

- The DotFoundry tool: `dotnet tool install -g DotFoundry.Tool` (or a local tool manifest). If it is started another way,
  set `dotfoundry.toolCommand`, for example `["dotnet", "tool", "run", "dotfoundry"]`.
- The extension's source in the workspace, at the version the environment runs.

## Use

1. In the environment, open **Debug sessions**, start a session, reproduce the problem, close the session and choose
   **Download snapshot**.
2. In VS Code, add a launch configuration:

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

3. Set breakpoints and start debugging; pick the `.dfsnap` file.

## Attach to a live sandbox session

In a sandbox, a debug session opened with **Live** stops its executions at your breakpoints: only that user's action,
request or job run waits, the rest of the environment goes on. A stop continues by itself after 10 minutes, and values
can only be read.

1. In the sandbox, open **Debug sessions** and start a session with **Live (sandbox)** on. The message (or **Attach
   debugger** later) shows the environment, the session id and its token.
2. Add an attach configuration, with the token in `DOTFOUNDRY_DEBUG_TOKEN` or in `token`:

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

3. Set breakpoints, start debugging and reproduce the problem in the browser, the API or the job.

## Publish and debug with F5

A project made by `dotnet dotfoundry new` already has `.vscode/launch.json` and `.vscode/tasks.json`: F5 runs
`dotnet dotfoundry publish --debug`, which installs the extension in the sandbox of `dotfoundry.json`, opens a live
session and writes `obj/dotfoundry/debug-session.json`, and attaches with:

```json
{
  "type": "dotfoundry",
  "request": "attach",
  "name": "DotFoundry: publish and debug in the sandbox",
  "preLaunchTask": "dotfoundry: publish and debug",
  "sessionFile": "${workspaceFolder}/obj/dotfoundry/debug-session.json",
  "sourceRoot": "${workspaceFolder}"
}
```

The browser tab that opens stops at your breakpoints. See "Publishing to a sandbox from the editor" in the DotFoundry
documentation.

## Install from source

```bash
npm install -g @vscode/vsce
vsce package
code --install-extension dotfoundry-debug-0.2.0.vsix
```
