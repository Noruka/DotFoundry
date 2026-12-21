// Publishing from the developer's machine: a sandbox, a project made by `dotnet dotfoundry new` whose dotfoundry.json
// points at that sandbox, and `dotnet dotfoundry publish` checking, packing, uploading and installing it. The first
// publish signs in through the browser (the approval screen, Allow), later ones reuse the saved token; the same version
// again replaces it, and --debug opens a live debug session whose file VS Code attaches with. Production is refused on
// the approval screen (DF0520), a wrong token is refused (DF0521), the saved token with another computer's key is refused
// (DF0632), and a token deleted on Developer tokens makes the next publish sign in again. The development certificate is trusted for the tool only. Creates and deletes its own sandbox.
import { chromium } from 'playwright';
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { signIn } from './signin.mjs';
import { selectRow } from './rows.mjs';

const base = 'https://localhost:7501';
const root = resolve(import.meta.dirname, '../..');
const cli = join(root, 'tools/DotFoundry.Cli/bin/Debug/net10.0/DotFoundry.Cli.dll');
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const stamp = Date.now().toString(36);
const sandbox = `publish-${stamp}`;
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const row = (text) => page.locator('tbody tr').filter({ hasText: text }).first();
const waitState = async (name, state) => {
  for (let i = 0; i < 60; i++) {
    const rows = page.locator('tbody tr').filter({ hasText: name });
    if ((await rows.count()) === 0 && state === 'gone') return;
    if ((await rows.count()) > 0 && (await rows.innerText()).includes(state)) return;
    await page.waitForTimeout(1000);
    if (i % 10 === 9) await page.reload();
  }
  throw new Error(`${name} never reached ${state}`);
};

const work = mkdtempSync(join(tmpdir(), 'dotfoundry-publish-'));
const pem = join(work, 'dev.pem');
execFileSync('dotnet', ['dev-certs', 'https', '--export-path', pem, '--format', 'Pem', '--no-password']);
const bundle = join(work, 'ca.pem');
writeFileSync(bundle, readFileSync('/etc/ssl/certs/ca-certificates.crt', 'utf8') + readFileSync(pem, 'utf8'));
const env = { ...process.env, SSL_CERT_FILE: bundle, HOME: work, USERPROFILE: work, DOTFOUNDRY_DEV_TOKEN: '' };
const project = join(work, 'Contoso.Publish');
const run = (args, extra = {}) => {
  const result = spawnSync('dotnet', [cli, ...args], { cwd: project, env: { ...env, ...extra }, encoding: 'utf8', timeout: 300000 });
  return { code: result.status, out: (result.stdout ?? '') + (result.stderr ?? '') };
};
// Runs publish and, when it asks to sign in, answers on the approval screen like the developer would: `answer` gets the
// page once it shows and decides (click Allow, check an error, or return 'kill' to stop the command).
const publish = (args, answer) => new Promise((done) => {
  const child = spawn('dotnet', [cli, 'publish', ...args], { cwd: project, env });
  let out = '';
  let asked = false;
  const read = async (chunk) => {
    out += chunk;
    const url = out.match(/https:\/\/\S+\/account\/developer-authorize\S+/)?.[0];
    if (url && !asked) {
      asked = true;
      await page.goto(url);
      await page.getByRole('heading', { name: 'Publish from the command line' }).waitFor();
      if (await answer(page) === 'kill') child.kill();
    }
  };
  child.stdout.on('data', read);
  child.stderr.on('data', read);
  child.on('close', (code) => done({ code, out, asked }));
});
const allow = async (p) => {
  await shot('publish-approval');
  await p.locator('[data-developer-authorize="allow"]').click();
  await p.getByText('you can close this window', { exact: false }).waitFor();
};

await signIn(page, base);
await step('a sandbox in the default organization', async () => {
  await page.goto(base + '/admin/environments/new');
  await page.getByRole('heading', { name: 'New environment' }).waitFor();
  await page.waitForTimeout(400);
  await page.getByRole('combobox', { name: 'Organization', exact: true }).click();
  await page.getByPlaceholder('Search…').fill('default');
  await page.getByRole('option', { name: /default/ }).first().click();
  await page.getByRole('combobox', { name: 'Type', exact: true }).click();
  await page.getByRole('option', { name: 'Sandbox' }).click();
  await fillField('Name', sandbox);
  // The environment is created when leaving the card (a page.goto would reload the page and lose it).
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor();
  await waitState(sandbox, 'Active');
});
await step('dotnet dotfoundry new writes dotfoundry.json and the VS Code files', async () => {
  const out = execFileSync('dotnet', [cli, 'new', 'Contoso.Publish', '--no-tests', '-o', project, '--template', join(root, 'templates/DotFoundry.Extension'),
    '--dev-environment', `default/${sandbox}`, '--yes'], { env, encoding: 'utf8' });
  expect(out.includes('dotnet dotfoundry publish'), out);
  const config = JSON.parse(readFileSync(join(project, 'dotfoundry.json'), 'utf8'));
  expect(config.targets.local.url === base && config.targets.local.environment === `default/${sandbox}`, JSON.stringify(config));
  expect(existsSync(join(project, '.vscode/launch.json')) && existsSync(join(project, '.vscode/tasks.json')), 'no .vscode files');
});
await step('the first publish signs in through the browser, checks, uploads and installs', async () => {
  const { code, out, asked } = await publish([], allow);
  expect(asked && code === 0 && out.includes('Signed in') && out.includes('the model compiles without errors') && out.includes(`Installed in default/${sandbox}`), out);
  console.log(out.split('\n').map(l => '      ' + l).join('\n'));
  await page.goto(`${base}/default/${sandbox}/extensions`);
  await row('contoso.publish').waitFor();
  expect((await row('contoso.publish').innerText()).includes('Installed'), await row('contoso.publish').innerText());
  await page.goto(`${base}/default/${sandbox}/items`);
  await page.getByRole('heading', { level: 1 }).waitFor();
  await shot('publish-installed-items');
});
await step('publishing the same version again replaces it, with the saved token', async () => {
  const { code, out, asked } = await publish([], allow);
  expect(!asked && code === 0 && out.includes(': Installed'), out);
  await page.goto(`${base}/default/${sandbox}/extensions`);
  await row('contoso.publish').waitFor();
  const rows = await page.locator('tbody tr').filter({ hasText: 'contoso.publish' }).allInnerTexts();
  expect(rows.filter(r => r.includes('Installed')).length === 1 && rows.length <= 2, rows.join(' | '));
  await shot('publish-extensions-page');
});
await step('publish --debug opens a live session and writes the session file', async () => {
  const { code, out } = run(['publish', '--debug']);
  expect(code === 0 && out.includes('Live debug session'), out);
  const session = JSON.parse(readFileSync(join(project, 'obj/dotfoundry/debug-session.json'), 'utf8'));
  expect(session.address === base && session.environment === `default/${sandbox}` && session.token && session.session, JSON.stringify(session));
  await page.goto(`${base}/default/${sandbox}/debug-sessions`);
  await row('dotnet dotfoundry publish --debug').waitFor();
  expect((await row('dotnet dotfoundry publish --debug').innerText()).includes('Active'), await row('dotnet dotfoundry publish --debug').innerText());
  await shot('publish-debug-session');
  await selectRow(page.locator('tbody tr').filter({ hasText: 'dotnet dotfoundry publish --debug' }).first());
  await page.locator('[data-page-action="Close"]').first().click();
});
await step('production is refused, a wrong token too, and a deleted token signs in again', async () => {
  const production = await publish(['--environment', 'default/production'], async (p) => {
    await p.locator('[data-developer-authorize-error]').waitFor();
    const text = await p.locator('[data-developer-authorize-error]').innerText();
    expect(text.includes('DF0520') && await p.locator('[data-developer-authorize="allow"]').count() === 0, text);
    await shot('publish-production-refused');
    return 'kill';
  });
  expect(production.asked && production.code !== 0, production.out);
  const saved = JSON.parse(readFileSync(join(work, '.dotfoundry', 'tokens.json'), 'utf8'))[`${base}/default/${sandbox}`];
  expect(saved?.token && saved?.key, 'nothing saved for the sandbox');
  const wrong = run(['publish'], { DOTFOUNDRY_DEV_TOKEN: 'dfdev_wrong', DOTFOUNDRY_DEV_KEY: saved.key });
  expect(wrong.code === 1 && wrong.out.includes('DF0521'), wrong.out);
  // The token copied to another computer: signed with a key that is not the one it was issued to.
  const { generateKeyPairSync } = await import('node:crypto');
  const otherKey = generateKeyPairSync('ec', { namedCurve: 'P-256' }).privateKey.export({ type: 'pkcs8', format: 'der' }).toString('base64');
  const copied = run(['publish'], { DOTFOUNDRY_DEV_TOKEN: saved.token, DOTFOUNDRY_DEV_KEY: otherKey });
  expect(copied.code === 1 && copied.out.includes('DF0632'), copied.out);
  await page.goto(base + '/admin/developer-tokens');
  await page.getByRole('heading', { name: 'Developer tokens', level: 1 }).waitFor();
  const mine = row(sandbox);
  await mine.waitFor();
  expect((await mine.innerText()).includes('dotnet dotfoundry on'), await mine.innerText());
  await shot('publish-tokens-list');
  await selectRow(mine);
  await page.getByRole('button', { name: /^Delete/ }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: /^Delete/ }).click();
  await waitState(sandbox, 'gone');
  const again = await publish([], allow);
  expect(again.asked && again.code === 0 && again.out.includes('no longer valid') && again.out.includes(': Installed'), again.out);
  const signOut = run(['publish', '--sign-out']);
  expect(signOut.code === 0 && signOut.out.includes('Signed out'), signOut.out);
});
await step('delete the sandbox', async () => {
  await page.goto(base + '/admin/environments');
  await selectRow(row(sandbox));
  await page.getByRole('button', { name: /^Delete/ }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: /^Delete/ }).click();
  await waitState(sandbox, 'gone');
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('publish: all good');
