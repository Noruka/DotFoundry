# DotFoundry snapshot debugger for VS Code

Replays a debug snapshot (`.dfsnap`) recorded in a DotFoundry environment: every recorded execution is a thread and every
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

## Install from source

```bash
npm install -g @vscode/vsce
vsce package
code --install-extension dotfoundry-debug-0.1.0.vsix
```
