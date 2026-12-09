// Starts `dotnet dotfoundry debug --dap`, the debug adapter shipped with the DotFoundry tool (snapshot replay and live attach); this file only wires it to VS Code.
const vscode = require('vscode');

function activate(context) {
  context.subscriptions.push(
    vscode.debug.registerDebugAdapterDescriptorFactory('dotfoundry', {
      createDebugAdapterDescriptor() {
        const [command, ...args] = vscode.workspace.getConfiguration('dotfoundry').get('toolCommand', ['dotnet', 'dotfoundry']);
        return new vscode.DebugAdapterExecutable(command, [...args, 'debug', '--dap']);
      }
    }),
    vscode.commands.registerCommand('dotfoundry.pickSnapshot', async () => {
      const picked = await vscode.window.showOpenDialog({
        canSelectMany: false,
        openLabel: 'Replay',
        filters: { 'DotFoundry snapshot': ['dfsnap'] }
      });
      return picked && picked.length > 0 ? picked[0].fsPath : undefined;
    })
  );
}

function deactivate() {}

module.exports = { activate, deactivate };
