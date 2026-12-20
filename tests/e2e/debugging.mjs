// Debug sessions (with Acme Customers installed, see install-samples.mjs): debug mode in Debug Setup, a live session
// refused in production (DF0450), "Debug my next session", a second tab recorded with its warning while it creates a customer (deleted at the end), Active sessions, closing the session, downloading the snapshot and
// reading it with `dotnet dotfoundry debug`; debug mode is turned off at the end.
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { resolve } from 'node:path';
import { signIn } from './signin.mjs';
import { openRow } from './rows.mjs';

const base = process.env.BASE ?? 'https://localhost:7501';
const environment = base + '/default/production';
const root = resolve(import.meta.dirname, '../..');
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 }, acceptDownloads: true });
const page = await context.newPage();
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (p, n) => p.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot(page, 'fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const description = 'e2e ' + Date.now().toString(36);
const customer = 'DBG' + Date.now().toString(36).slice(-5).toUpperCase();
const psql = (sql) => execFileSync('psql', ['-h', 'localhost', '-U', 'postgres', '-d', 'dotfoundry_env_default_production', '-tAc', sql], { encoding: 'utf8', env: { ...process.env, PGPASSWORD: 'postgres' } }).trim();
const row = () => page.locator('tbody tr').filter({ hasText: description });

await signIn(page, base);

await step('Debug Setup turns on debug mode for the production environment', async () => {
  await page.goto(environment + '/debug-setup');
  await page.getByRole('heading', { name: 'Debug Setup' }).waitFor();
  await page.locator('[data-page-action="DebugModeOn"]').click();
  await page.getByRole('alertdialog').or(page.getByRole('dialog')).getByRole('button', { name: 'Turn on debug mode' }).click();
  await page.getByText(/Debug mode is on until/).first().waitFor();
  await shot(page, 'debugging-setup');
});

await step('a live session is refused outside a sandbox', async () => {
  await page.goto(environment + '/debug-sessions');
  await page.getByRole('heading', { name: 'Debug sessions' }).waitFor();
  await page.locator('[data-page-action="NextSession"]').click();
  const dialog = page.getByRole('dialog');
  await dialog.locator('[data-action-options-ok="NextSession"]').waitFor();
  await dialog.getByRole('switch').nth(1).click();
  await dialog.locator('[data-action-options-ok="NextSession"]').click();
  await dialog.getByText(/DF0450/).waitFor();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await dialog.waitFor({ state: 'hidden' });
});

let tab;
await step('"Debug my next session" opens a session that records the next tab', async () => {
  await page.goto(environment + '/debug-sessions');
  await page.getByRole('heading', { name: 'Debug sessions' }).waitFor();
  await page.locator('[data-page-action="NextSession"]').click();
  const dialog = page.getByRole('dialog');
  await dialog.locator('[data-action-options-ok="NextSession"]').waitFor();
  await dialog.locator('input').first().fill(description);
  await shot(page, 'debugging-options');
  await dialog.locator('[data-action-options-ok="NextSession"]').click();
  await page.getByText(/Debug session open until/).first().waitFor();
  await row().filter({ hasText: 'Active' }).waitFor();
  await shot(page, 'debugging-list-active');
});

await step('the next tab shows that it is being debugged and runs extension code', async () => {
  tab = await context.newPage();
  tab.setDefaultTimeout(10000);
  tab.on('pageerror', e => errors.push('tab pageerror: ' + e.message));
  await tab.goto(environment + '/customers/new');
  await tab.locator('[data-debugged]').waitFor();
  const fill = async (id, text) => { const f = tab.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
  await fill('No', customer);
  await fill('Name', 'Debugged customer');
  await tab.waitForURL(new RegExp('/customers/' + customer), { timeout: 20000 }).catch(async e => { await shot(tab, 'fail-debugging-tab'); throw e; });
  await tab.waitForTimeout(1000);
  await shot(tab, 'debugging-recorded-tab');
});

await step('Active sessions lists the recorded tab', async () => {
  await page.goto(environment + '/active-sessions');
  await page.getByRole('heading', { name: 'Active sessions' }).waitFor();
  await page.locator('tbody tr').first().waitFor();
  await shot(page, 'debugging-active-sessions');
});

await step('closing the recorded tab closes the session and keeps its snapshot', async () => {
  await tab.close();
  await page.goto(environment + '/debug-sessions');
  await row().filter({ hasText: 'Closed' }).waitFor({ timeout: 30000 });
  await shot(page, 'debugging-list-closed');
});

await step('the owner downloads the snapshot and the tool reads it', async () => {
  await openRow(row());
  await page.waitForURL(/debug-sessions\/.+/);
  const [file] = await Promise.all([page.waitForEvent('download'), page.locator('[data-page-action="Download"]').click()]);
  expect(file.suggestedFilename().endsWith('.dfsnap'), 'file ' + file.suggestedFilename());
  const path = resolve(out, 'debugging.dfsnap');
  await file.saveAs(path);
  const summary = execFileSync('dotnet', ['run', '--project', resolve(root, 'tools/DotFoundry.Cli'), '--', 'debug', path], { encoding: 'utf8' });
  console.log(summary.split('\n').slice(0, 6).map(l => '      ' + l).join('\n'));
  expect(summary.includes('Environment default/production'), summary);
  expect(/#1 ui /.test(summary), 'no browser execution: ' + summary);
  expect(/[1-9]\d* line\(s\)/.test(summary), 'no recorded lines: ' + summary);
});

await step('Debug Setup turns debug mode off', async () => {
  await page.goto(environment + '/debug-setup');
  await page.getByRole('heading', { name: 'Debug Setup' }).waitFor();
  await page.locator('[data-page-action-menu]').first().click().catch(() => {});
  await page.locator('[data-page-action="DebugModeOff"]').click();
  await page.getByRole('alertdialog').or(page.getByRole('dialog')).getByRole('button', { name: 'Turn off debug mode' }).click();
  await page.getByText('Debug mode is off.').first().waitFor();
});

psql(`delete from acme_customers.customer where no = '${customer}'`);
await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
