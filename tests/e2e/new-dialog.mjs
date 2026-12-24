// New records in a dialog (card.NewDialog): "New" on Companies opens a dialog over the list, not an empty card. Cancel
// creates nothing; Create with an empty key says what is missing; filling in the key inserts nothing until Create, which
// creates the company and opens its card. The dialog of a new user asks for four fields only, and a card without
// NewDialog still opens empty and inserts its row when the key is complete.
// Creates and deletes the company ND01, the role ND-ROLE and the customer ND01. Screenshots: new-dialog-*.png.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
psql("delete from acme_customers.customer where no = 'ND01'");
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1600, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const row = (text) => page.locator('tbody tr').filter({ hasText: text }).first();
const dialog = page.locator('[role="dialog"]').filter({ has: page.locator('[data-modal-card]') });
const field = async (id, value) => { const f = page.locator('#field-' + id); await f.fill(value); await f.press('Tab'); };
const openList = async (slug) => { await page.goto(`${base}/${slug}`); await page.locator('[data-list]').first().waitFor(); await page.waitForTimeout(600); };
const openNew = async () => { await page.locator('[data-action="new"]').click(); await dialog.waitFor(); await page.locator('[data-modal-card] input').first().waitFor(); };
const remove = async () => {
  await page.getByRole('button', { name: 'Delete', exact: true }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await page.locator('[data-card]').waitFor({ state: 'detached' });
};

await signIn(page, base);

await step('New on companies opens a dialog over the list', async () => {
  await openList('companies');
  await openNew();
  if (!page.url().endsWith('/companies')) throw new Error('left the list: ' + page.url());
  if (await page.locator('[data-card]').count()) throw new Error('an empty card opened');
  await page.waitForTimeout(300);
  await shot('new-dialog-company-light');
});
await step('Create without the key says what is missing', async () => {
  await dialog.locator('[data-modal-ok]').click();
  await dialog.getByText('Fill in Name.').waitFor();
});
await step('filling in the key inserts nothing, and Cancel discards', async () => {
  await field('Name', 'ND01');
  await page.waitForTimeout(500);
  await dialog.locator('[data-modal-cancel]').click();
  await dialog.waitFor({ state: 'detached' });
  await page.locator('[data-refresh]').click();
  await page.waitForTimeout(500);
  if (await row('ND01').count()) throw new Error('the company was created');
});
await step('Create makes the company and opens its card', async () => {
  await openNew();
  await field('Name', 'ND01');
  await field('DisplayName', 'New dialog company');
  await dialog.locator('[data-modal-ok]').click();
  await page.waitForURL(/\/companies\/ND01$/, { timeout: 30000 });
  await page.locator('[data-card]').waitFor();
  await dialog.waitFor({ state: 'detached' });
  if (await page.locator('#field-DisplayName').inputValue() !== 'New dialog company') throw new Error('display name not saved');
  await page.goBack();
  await row('ND01').waitFor();
});
await step('a rejected value stays in the dialog', async () => {
  await openNew();
  await field('Name', 'ND01');
  await dialog.locator('[data-modal-ok]').click();
  await dialog.locator('[role="alert"]').first().waitFor();
  await dialog.locator('[data-modal-cancel]').click();
  await dialog.waitFor({ state: 'detached' });
});
await step('delete the company', async () => {
  await row('ND01').locator('[data-row-link] button').click();
  await page.locator('[data-card]').waitFor();
  await page.waitForTimeout(400);
  await remove();
});
await step('a role is created in the dialog and its card takes the permission sets', async () => {
  await openList('roles');
  // Left behind by a run that failed halfway.
  if (await row('ND-ROLE').count()) {
    await row('ND-ROLE').locator('[data-row-link] button').click();
    await page.locator('[data-card]').waitFor();
    await page.waitForTimeout(400);
    await remove();
    await openList('roles');
  }
  await openNew();
  await field('Name', 'ND-ROLE');
  await dialog.locator('[data-modal-ok]').click();
  await page.waitForURL(/\/roles\/ND-ROLE$/i);
  await page.locator('[data-card] [data-list]').first().waitFor();
  await page.waitForTimeout(400);
  await remove();
});
await step('a new user is asked for four fields', async () => {
  await openList('users');
  await openNew();
  const ids = await page.locator('[data-modal-card] input').evaluateAll(i => i.map(x => x.id));
  if (ids.join() !== 'field-Email,field-DisplayName,field-UserCode,field-Password') throw new Error(ids.join());
  await page.waitForTimeout(300);
  await shot('new-dialog-user-light');
  await dialog.locator('[data-modal-cancel]').click();
  await dialog.waitFor({ state: 'detached' });
});
await step('a card without NewDialog opens empty and inserts when its key is complete', async () => {
  await openList('customers');
  await page.locator('[data-action="new"]').click();
  await page.waitForURL(/\/customers\/new$/);
  await page.locator('[data-card]').waitFor();
  await page.waitForTimeout(500);
  await field('No', 'ND01');
  await page.waitForURL(/\/customers\/ND01$/);
  if (psql("select count(*) from acme_customers.customer where no = 'ND01'") !== '1') throw new Error('not inserted');
});

psql("delete from acme_customers.customer where no = 'ND01'");
await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
process.exit(failed ? 1 : 0);
