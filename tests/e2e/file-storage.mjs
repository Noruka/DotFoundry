// File storage in the Admin center (does not need the samples): the File storage page shows the platform's store and
// tests it, links to File stores and Private network; a private network entry that opens link-local addresses is
// rejected, a valid one is saved and listed, then deleted; the environment card has a Files group with the store field.
// Leaves the platform's store and the allow-list as they were. Screenshots file-storage-*.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { selectRow } from './rows.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
// The diagram assets are not served by a host started from its build output (they end on the sign-in page); that is
// not this walkthrough's concern.
page.on('console', m => { if (m.type() === 'error' && !/Z\.Blazor\.Diagrams|account\/login/.test(m.text())) errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); await page.waitForTimeout(600); };
const section = (href) => page.locator(`[data-admin-section="${href}"]`);
const entry = `10.20.${Math.floor(Math.random() * 250)}.0/24`;

await signIn(page, base);

await step('File storage is in the sidebar and shows the platform store', async () => {
  await page.goto(base + '/admin/environments');
  await page.locator('[data-admin-center]').waitFor();
  await section('file-storage').click();
  await page.waitForURL(/\/admin\/file-storage/);
  await page.getByRole('heading', { level: 1, name: 'File storage' }).waitFor();
  await page.getByRole('combobox', { name: 'Store' }).getByText('Database').waitFor();
  if (await page.locator('#field-OpenMigrations').inputValue() !== '0') throw new Error('open migrations not 0');
  await shot('file-storage-settings');
});

await step('Test connection answers for the database store', async () => {
  await page.locator('[data-page-action="Test"]').click();
  await page.getByText('The store answers with these settings.').first().waitFor();
});

await step('File stores lists the extension stores (none without such an extension)', async () => {
  await page.goto(base + '/admin/file-stores');
  await page.getByRole('heading', { level: 1, name: 'File stores' }).waitFor();
  await shot('file-storage-stores');
});

await step('a private network entry with link-local addresses is rejected', async () => {
  await section('private-network').click();
  await page.waitForURL(/\/admin\/private-network/);
  await page.getByRole('heading', { level: 1, name: 'Private network' }).waitFor();
  await page.getByRole('button', { name: 'New', exact: true }).click();
  await page.getByText('Loopback and link-local addresses are never allowed.').first().waitFor();
  await fillField('Entry', '169.254.0.0/16');
  await page.locator('[data-modal-ok]').click();
  await page.getByText(/link-local addresses .* which are never allowed/).first().waitFor();
});

await step('a valid entry is saved and listed', async () => {
  await fillField('Entry', entry);
  await fillField('Description', 'E2E storage server');
  await page.locator('[data-modal-ok]').click();
  await page.locator('[data-card]').waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.locator('tbody tr').filter({ hasText: entry }).first().waitFor();
  await shot('file-storage-private-network');
});

await step('the entry is deleted', async () => {
  const row = page.locator('tbody tr').filter({ hasText: entry }).first();
  await selectRow(row);
  await page.getByRole('button', { name: /Delete 1/ }).click();
  await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: 'Delete' }).click();
  await row.waitFor({ state: 'detached' });
});

await step('the environment card has a Files group for staff', async () => {
  await page.goto(base + '/admin/environments/production');
  const card = page.locator('[data-card]');
  await card.getByText('Files', { exact: true }).first().waitFor();
  await card.getByRole('combobox', { name: 'File store' }).waitFor();
  await shot('file-storage-environment');
});

console.log(errors.length ? 'errors:\n' + errors.join('\n') : 'no errors');
await browser.close();
process.exit(failed || errors.length ? 1 : 0);
