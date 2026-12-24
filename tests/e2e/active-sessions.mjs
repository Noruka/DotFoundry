// Active sessions: two browser tabs are listed with their user and the page they are on; one's own session cannot be
// closed (DF0661); closing the other tab replaces it with a notice from which it can start again; and closing all the
// sessions of a user closes their other tabs without signing anyone out.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { selectRow } from './rows.mjs';

const base = process.env.BASE ?? 'https://localhost:7501';
const environment = base + '/default/production';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (p, n) => p.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot(page, 'fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const row = (path) => page.locator('tbody tr').filter({ hasText: path });
const confirm = async (action) => {
  await page.locator(`[data-page-action="${action}"]`).click();
  const dialog = page.getByRole('alertdialog').or(page.getByRole('dialog'));
  await dialog.waitFor();
  await shot(page, `active-sessions-confirm-${action}`);
  await dialog.getByRole('button').last().click();
};
const openList = async () => {
  await page.goto(environment + '/active-sessions');
  await page.getByRole('heading', { name: 'Active sessions' }).waitFor();
};

await signIn(page, base);
const tab = await context.newPage();
tab.setDefaultTimeout(15000);
tab.on('pageerror', e => errors.push('tab pageerror: ' + e.message));

await step('each tab is listed with the page it is on', async () => {
  await tab.goto(environment + '/companies');
  await tab.getByRole('heading', { name: 'Companies' }).waitFor();
  await openList();
  await row('companies').waitFor();
  await row('active-sessions').waitFor();
  await shot(page, 'active-sessions-list');
});

await step('one\'s own session is refused', async () => {
  await selectRow(row('active-sessions'));
  await confirm('CloseSession');
  await page.getByText(/DF0661/).first().waitFor();
  await shot(page, 'active-sessions-own');
});

await step('closing the other tab replaces it with the notice', async () => {
  await openList();
  await selectRow(row('companies'));
  await confirm('CloseSession');
  await tab.locator('[data-session-closed]').waitFor();
  await shot(tab, 'active-sessions-closed-tab');
  await row('companies').waitFor({ state: 'detached' });
});

await step('the closed tab starts again without signing in', async () => {
  await tab.getByRole('button', { name: 'Reload' }).click();
  await tab.getByRole('heading', { name: 'Companies' }).waitFor();
  expect(await tab.locator('[data-session-closed]').count() === 0, 'still closed');
});

await step('closing all the sessions of the user keeps the one in use', async () => {
  await openList();
  await selectRow(row('companies'));
  await confirm('CloseUser');
  await tab.locator('[data-session-closed]').waitFor();
  await row('active-sessions').waitFor();
  expect(await page.locator('[data-session-closed]').count() === 0, 'the session in use was closed');
});

await step('dark theme', async () => {
  await context.addInitScript(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await tab.getByRole('button', { name: 'Reload' }).click();
  await tab.getByRole('heading', { name: 'Companies' }).waitFor();
  await openList();
  await selectRow(row('companies'));
  await shot(page, 'active-sessions-list-dark');
  await confirm('CloseSession');
  await tab.locator('[data-session-closed]').waitFor();
  await shot(tab, 'active-sessions-closed-tab-dark');
});

await browser.close();
if (errors.length) { console.log('ERRORS', errors); process.exit(1); }
