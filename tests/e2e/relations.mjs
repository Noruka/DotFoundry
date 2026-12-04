// Recorrido de relaciones y campos calculados: una factura elige su cliente en el desplegable con búsqueda (TableRelation),
// el nombre del cliente llega como campo calculado (Lookup), la lista de clientes muestra saldo y número de facturas
// (Sum, Count) y la clave foránea impide borrar un cliente con facturas. Parte de un tenant con dos clientes de prueba
// (ver el insert de abajo) y deja la factura creada. Capturas en claro y oscuro.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const layers = () => page.locator('[data-card]');
const invoices = base + '/sales-invoices';
const customers = base + '/customers';
// Datos de partida (psql -d dotfoundry_env_default_production, la base de datos del entorno por defecto; empresa Main):
//   insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by)
//   values ('Main', 'R100', 'Relación Uno S.L.', 1000, false, 0, gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid()),
//          ('Main', 'R101', 'Relación Dos S.A.', 1000, false, 0, gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid());

await step('new invoice: the customer is chosen in a searchable lookup', async () => {
  await page.goto(invoices);
  await page.getByRole('heading', { name: 'Sales Invoices' }).waitFor();
  await page.getByRole('button', { name: 'New' }).click();
  await layers().first().getByRole('heading', { name: 'New sales invoice' }).waitFor();
  await page.waitForTimeout(300);
  await fillField('No', 'INV-R1');
  const lookup = layers().first().getByRole('combobox', { name: 'Customer No.' });
  await lookup.click();
  const search = page.getByPlaceholder('Search…');
  await search.waitFor();
  await page.getByRole('option', { name: /R100/ }).waitFor();
  await search.fill('dos');
  // La búsqueda va al servidor tras una pausa de 500 ms.
  await page.getByRole('option', { name: /R100/ }).waitFor({ state: 'detached' });
  await page.getByRole('option', { name: /R101 · Relación Dos/ }).waitFor();
  if (await page.getByRole('option').count() !== 1) throw new Error('options after search: ' + await page.getByRole('option').count());
  await shot('relations-lookup-light');
  await page.getByRole('option', { name: /R101/ }).click();
  await lookup.getByText(/R101/).waitFor();
});
await step('calculated customer name is read-only and filled after save', async () => {
  // Un calculado de solo lectura no tiene editor: es texto o, con su lista, un enlace de drill-down (03/12/2026).
  const name = layers().first().locator('#field-CustomerName');
  if ((await name.getAttribute('data-readonly')) !== 'true') throw new Error('CustomerName is editable');
  // La clave se completó antes de elegir el cliente: el primer intento de insertar falló por la relación y, al elegirlo, se insertó.
  await page.getByText('Row created.').waitFor();
  await layers().first().locator('#field-Amount').fill('250');
  await layers().first().locator('#field-Amount').press('Tab');
  await layers().first().locator('[data-save-state="pending"]').waitFor();
  // Recargar escribe antes lo pendiente (como al salir) y vuelve a leer la fila con sus calculados.
  await layers().first().getByRole('button', { name: 'Reload' }).click();
  await layers().first().locator('[data-save-state="saved"]').waitFor();
  await page.waitForTimeout(500);
  const value = await layers().first().locator('#field-CustomerName').innerText();
  if (!value.includes('Relación Dos')) throw new Error('CustomerName = ' + JSON.stringify(value));
  await shot('relations-invoice-light');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
});
await step('invoice list shows the lookup column', async () => {
  await page.locator('tbody tr').filter({ hasText: 'INV-R1' }).getByText('Relación Dos S.A.').waitFor();
});
await step('customer list shows balance and invoice count computed in the same query', async () => {
  await page.goto(customers);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  const row = page.locator('tbody tr').filter({ hasText: 'R101' });
  await row.waitFor();
  const cells = (await row.innerText()).split('\t').map(c => c.trim());
  if (!cells.some(c => /^250[.,]00$/.test(c))) throw new Error('balance not shown: ' + cells.join(' | '));
  if (!cells.includes('1')) throw new Error('invoice count not shown: ' + cells.join(' | '));
  const other = (await page.locator('tbody tr').filter({ hasText: 'R100' }).innerText()).split('\t').map(c => c.trim());
  if (!other.some(c => /^0[.,]00$/.test(c))) throw new Error('empty balance should be 0: ' + other.join(' | '));
  await shot('relations-customers-light');
});
await step('sorting by a calculated column goes to SQL', async () => {
  const header = page.getByRole('columnheader', { name: /Balance/ }).getByText('Balance', { exact: true });
  // Con todas las columnas de Acme la cabecera es estrecha y el asa de redimensionar tapa el final del texto: se pulsa al principio.
  await header.click({ position: { x: 2, y: 4 } }); await page.waitForTimeout(600);
  await header.click({ position: { x: 2, y: 4 } }); await page.waitForTimeout(800);
  const first = (await page.locator('tbody tr').first().innerText()).split('\t').map(c => c.trim()).filter(Boolean)[0];
  if (first !== 'R101') throw new Error('first row after sorting by balance desc: ' + first);
});
await step('card shows the statistics group read-only', async () => {
  await page.locator('tbody tr').filter({ hasText: 'R101' }).locator('td').nth(1).click();
  await layers().first().getByRole('heading', { name: 'R101' }).waitFor();
  // El grupo Statistics es un FastTab que llega plegado (Collapsed()): se abre para ver sus campos.
  await layers().first().locator('[data-group="Statistics"] button[aria-expanded]').first().click();
  const balance = layers().first().locator('#field-Balance');
  await balance.waitFor();
  // Balance y Open Amount son calculados de solo lectura: se pintan sin editor, como enlace a las facturas (drill-down).
  if (!(await balance.getAttribute('data-readonly'))) throw new Error('Balance is editable');
  if ((await layers().first().locator('#field-OpenAmount').getAttribute('data-readonly')) !== 'true') throw new Error('Open Amount is editable');
  const value = await balance.innerText();
  if (!/250/.test(value)) throw new Error('Balance = ' + value);
  await page.waitForTimeout(400);
  await shot('relations-card-light');
});
await step('a customer with invoices cannot be deleted (foreign key)', async () => {
  // La barra de la ficha: el ListPart de contactos tiene su propio «Delete».
  await layers().first().getByRole('group', { name: 'Customer Card actions' }).getByRole('button', { name: 'Delete', exact: true }).click();
  await page.locator('[role="dialog"], [role="alertdialog"]').filter({ hasText: 'This row will be deleted.' }).last().getByRole('button', { name: 'Delete' }).click();
  await page.getByText(/cannot be deleted because Sales Invoice rows still refer to it/).waitFor();
  await shot('relations-restrict-light');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
});
await step('dark mode', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(invoices);
  await page.locator('tbody tr').filter({ hasText: 'INV-R1' }).locator('td').nth(1).click();
  await layers().first().getByRole('heading', { name: 'INV-R1' }).waitFor();
  await page.waitForTimeout(600);
  await shot('relations-invoice-dark');
  await layers().first().getByRole('combobox', { name: 'Customer No.' }).click();
  await page.getByRole('option', { name: /R101/ }).waitFor();
  await page.waitForTimeout(300);
  await shot('relations-lookup-dark');
  await page.keyboard.press('Escape');
});

if (errors.length) { failed++; console.log('FAIL browser errors:\n  ' + errors.join('\n  ')); }
await browser.close();
process.exit(failed ? 1 : 0);
