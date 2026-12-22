// The app bar's company picker follows company changes without a reload: a company created, renamed or deleted on the
// Companies page shows in the picker of that tab and of another tab of the same environment at once, and a tab whose
// company is deleted moves to another company and stays on the same page. Creates and deletes its own companies.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { selectRow, openRow } from './rows.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
context.setDefaultTimeout(10000);
const errors = [];
const watch = (p) => {
  p.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  p.on('pageerror', e => errors.push('pageerror: ' + e.message));
  p.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
};
const admin = await context.newPage();
const other = await context.newPage();
watch(admin);
watch(other);
let failed = 0;
const step = async (name, fn) => {
  try { await fn(); console.log('ok  ', name); }
  catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await admin.screenshot({ path: `${out}/fail-admin-${name.replace(/\W+/g, '_')}.png` }); await other.screenshot({ path: `${out}/fail-other-${name.replace(/\W+/g, '_')}.png` }); }
};
const stamp = Date.now().toString(36).slice(-4);
const name = 'Picker ' + stamp, display = 'Picker Ltd ' + stamp, renamed = 'Picker Renamed ' + stamp;
const switcher = (p) => p.locator('[data-session-switcher]');
// The picker's entries, read by opening it (it is a dropdown) and closing it again.
const entries = async (p) => {
  await switcher(p).click();
  await p.getByRole('menuitemcheckbox').first().waitFor();
  const items = await p.getByRole('menuitemcheckbox').allInnerTexts();
  await p.keyboard.press('Escape');
  return items.map(t => t.trim());
};
const waitEntries = async (p, check, what) => {
  for (let i = 0; i < 20; i++) {
    if (check(await entries(p))) return;
    await p.waitForTimeout(500);
  }
  throw new Error(`${what}: ${(await entries(p)).join(', ')}`);
};
const row = (text) => admin.locator('tbody tr').filter({ hasText: text }).first();
const fillField = async (id, text) => { const f = admin.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };

await signIn(admin, base);
await other.goto(base + '/');
await switcher(other).waitFor();

await step('a new company appears in both pickers without a reload', async () => {
  await admin.goto(base + '/companies');
  await admin.getByRole('heading', { level: 1, name: 'Companies' }).waitFor();
  await switcher(admin).waitFor();
  await admin.getByRole('button', { name: 'New', exact: true }).click();
  await admin.locator('[data-modal-card]').waitFor();
  await admin.waitForTimeout(400);
  await fillField('Name', name);
  await fillField('DisplayName', display);
  // Nothing is created until Create.
  await admin.waitForTimeout(800);
  if (await admin.getByText('Row created.').count()) throw new Error('company created before Create');
  if ((await entries(other)).includes(display)) throw new Error('company in the picker before Create');
  await admin.locator('[data-modal-ok]').click();
  await admin.getByText('Row created.').waitFor();
  await admin.getByRole('button', { name: 'Back', exact: true }).click();
  await row(name).waitFor();
  await waitEntries(admin, e => e.includes(display), 'this tab');
  await waitEntries(other, e => e.includes(display), 'other tab');
  await other.screenshot({ path: `${out}/company-picker-created.png` });
});
await step('a new display name reaches both pickers', async () => {
  // A change from the card of an existing company.
  await openRow(row(name));
  await admin.locator('#field-DisplayName').waitFor();
  await admin.waitForTimeout(300);
  await fillField('DisplayName', renamed);
  await admin.getByRole('button', { name: 'Back', exact: true }).click();
  await row(renamed).waitFor();
  await waitEntries(other, e => e.includes(renamed) && !e.includes(display), 'other tab');
});
await step('the other tab opens the new company', async () => {
  await switcher(other).click();
  await other.getByRole('menuitemcheckbox', { name: renamed, exact: true }).click();
  await switcher(other).filter({ hasText: name }).waitFor();
});
await step('deleting the company moves the other tab to another company on the same page', async () => {
  await other.goto(base + '/companies');
  await switcher(other).filter({ hasText: name }).waitFor();
  await selectRow(row(renamed));
  await admin.getByRole('button', { name: /^Delete/ }).first().click();
  await admin.getByRole('alertdialog').getByRole('button', { name: /^Delete/ }).click();
  await admin.locator('tbody tr').filter({ hasText: renamed }).waitFor({ state: 'detached' });
  await waitEntries(admin, e => !e.includes(renamed), 'this tab');
  await other.waitForFunction((n) => !document.querySelector('[data-session-switcher]')?.textContent?.includes(n), name, { timeout: 15000 });
  await switcher(other).waitFor();
  const text = await switcher(other).innerText();
  if (text.includes(name) || text.includes('No company')) throw new Error('other tab switcher: ' + text);
  const left = await entries(other);
  if (left.includes(renamed)) throw new Error('deleted company still listed: ' + left.join(', '));
  if (!/\/companies$/.test(other.url())) throw new Error('other tab left the Companies page: ' + other.url());
  await other.screenshot({ path: `${out}/company-picker-deleted.png` });
});
await step('deleting the company you work in from its card stays on the Companies page', async () => {
  const own = 'Own ' + stamp;
  await admin.goto(base + '/companies/new');
  await admin.locator('[data-card]').waitFor();
  await admin.waitForTimeout(400);
  await fillField('Name', own);
  await admin.getByRole('button', { name: 'Back', exact: true }).click();
  await row(own).waitFor();
  await admin.goto(base + '/companies?company=' + encodeURIComponent(own));
  await switcher(admin).filter({ hasText: own }).waitFor();
  await openRow(row(own));
  await admin.waitForURL(/companies\/Own/);
  await admin.getByRole('button', { name: 'Delete', exact: true }).click();
  await admin.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
  await admin.waitForFunction((n) => !document.querySelector('[data-session-switcher]')?.textContent?.includes(n), own, { timeout: 15000 });
  await admin.getByRole('heading', { level: 1, name: 'Companies' }).waitFor();
  if (!/\/companies$/.test(admin.url())) throw new Error('left the Companies page: ' + admin.url());
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); failed++; }
process.exit(failed ? 1 : 0);
