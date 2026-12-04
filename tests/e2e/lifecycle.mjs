// Ciclo de vida de extensiones (puntos 5.1, 5.2 y 5.4 del repaso, 13/11/2026): las páginas de metadatos (Table
// Information, Fields, Page Information) y la inspección de página (Ctrl+Alt+F1 y «Inspect page» del menú de usuario)
// en una lista y en una ficha. Necesita el cliente C001 en Acme.Customers para inspeccionar su ficha.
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
  // Los campos del registro con su clave: el número del cliente y los que añade Fabrikam Vehicles si está instalada.
  await inspector.getByText('No. · No', { exact: true }).waitFor();
  await shot('lifecycle-04-inspect-card');
});

await browser.close();
if (errors.length) console.log(errors.join('\n'));
console.log(failed ? `${failed} step(s) failed` : 'all steps ok');
process.exit(failed ? 1 : 0);
