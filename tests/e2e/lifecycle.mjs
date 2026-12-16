// Extension lifecycle: the metadata pages (tables, pages, actions, enums, reports, queries, permission sets, extensions) and page inspection
// (Ctrl+Alt+F1 and "Inspect page" in the user menu) on a list and a card. Needs customer C001 in Acme.Customers to
// inspect its card.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png` });
let failed = 0;
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const inspector = page.locator('[data-page-inspector]');

await signIn(page, base);

await step('table information', async () => {
  await page.goto(base + '/table-information');
  await page.getByRole('heading', { name: 'Table Information', exact: true }).first().waitFor();
  await page.getByText('acme_customers.customer').first().waitFor();
  await shot('lifecycle-01-table-information');
});

await step('page information', async () => {
  await page.goto(base + '/page-information');
  await page.getByRole('heading', { name: 'Page Information' }).waitFor();
  await page.waitForTimeout(800);
  await shot('lifecycle-02-page-information');
});

await step('page actions', async () => {
  await page.goto(base + '/page-actions');
  await page.getByRole('heading', { name: 'Page Actions' }).first().waitFor();
  await page.getByText('Process').first().waitFor();
  await page.waitForTimeout(600);
  await shot('lifecycle-08-page-actions');
});

await step('enum information and its values', async () => {
  await page.goto(base + '/enum-information');
  await page.getByRole('heading', { name: 'Enum Information' }).first().waitFor();
  await page.getByText('CustomerStatus', { exact: true }).first().click();
  await page.waitForURL(/\/enum-information\/.+/);
  await page.getByText('On hold').first().waitFor();
  await page.waitForTimeout(600);
  await shot('lifecycle-05-enum-card');
});

await step('extension information', async () => {
  await page.goto(base + '/extension-information');
  await page.getByRole('heading', { name: 'Extension Information' }).first().waitFor();
  await page.getByText('dotfoundry.platform').first().waitFor();
  await page.getByText('acme.customers').first().waitFor();
  await page.waitForTimeout(600);
  await shot('lifecycle-06-extension-information');
});

await step('permission set information and its permissions', async () => {
  await page.goto(base + '/permission-set-information');
  await page.getByRole('heading', { name: 'Permission Set Information' }).first().waitFor();
  await page.getByText('PAGE INSPECTION', { exact: true }).first().click();
  await page.waitForURL(/\/permission-set-information\/.+/);
  await page.getByText('dotfoundry.extension_information').first().waitFor();
  await page.waitForTimeout(600);
  await shot('lifecycle-07-permission-set-card');
});

await step('report and query information', async () => {
  await page.goto(base + '/report-information');
  await page.getByRole('heading', { name: 'Report Information' }).first().waitFor();
  await page.goto(base + '/query-information');
  await page.getByRole('heading', { name: 'Query Information' }).first().waitFor();
  await page.getByText('acme_customers.customer').first().waitFor();
});

await step('inspect a list with the shortcut', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForTimeout(1200);
  await page.keyboard.press('Control+Alt+F1');
  await inspector.waitFor();
  await inspector.getByText('Page inspection').waitFor();
  await inspector.getByText('acme_customers.customer', { exact: false }).first().waitFor();
  await shot('lifecycle-03-inspect-list');
  await page.keyboard.press('Escape');
  await inspector.waitFor({ state: 'detached' });
});

await step('inspect a card from the user menu', async () => {
  await page.getByText('C001', { exact: true }).first().click();
  await page.waitForURL(/\/customers\/[^/]+$/);
  await page.waitForTimeout(1000);
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByRole('menuitem', { name: 'Inspect page' }).click();
  await inspector.waitFor();
  // The record's fields with their key: the customer number, plus those Fabrikam Vehicles adds when installed.
  await inspector.getByText('No. · No', { exact: true }).waitFor();
  await shot('lifecycle-04-inspect-card');
});

await browser.close();
if (errors.length) console.log(errors.join('\n'));
console.log(failed ? `${failed} step(s) failed` : 'all steps ok');
process.exit(failed ? 1 : 0);
