// Acciones de página: en la lista, una acción promocionada sobre la selección con
// confirmación, una de página en el menú «Reports», una de navegación que apila otra lista, y en la ficha una acción
// sobre la fila que guarda antes los cambios pendientes. Crea sus propias filas (AC01…AC03) y las borra al final.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { execSync } from 'node:child_process';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
// Los datos viven en la base de datos del entorno por defecto (dotfoundry_env_default_production), en la empresa Main.
const db = process.env.DOTFOUNDRY_E2E_DB ?? 'dotfoundry_env_default_production';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d ${db} -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
psql("delete from acme_customers.customer where no like 'AC0%'");
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values " +
  ['AC01', 'AC02', 'AC03'].map(n => `('Main', '${n}', 'Acción ${n}', 100, false, 0, gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead')`).join(','));
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const layers = () => page.locator('[data-list], [data-card]');
const row = (no) => page.locator('tbody tr').filter({ hasText: no });
const list = base + '/customers';
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();

await step('selection action is disabled until rows are selected', async () => {
  await page.goto(list);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await row('AC01').waitFor();
  if (!await action('Block').isDisabled()) throw new Error('Block enabled with no selection');
  if (await action('Statistics').count()) throw new Error('page action should live in the Reports menu, not as a button');
});
await step('block two selected customers with confirmation', async () => {
  await row('AC01').getByRole('checkbox').click();
  await row('AC02').getByRole('checkbox').click();
  await page.getByRole('button', { name: 'Delete 2' }).waitFor();
  await shot('actions-list-selected');
  await action('Block').click();
  const dialog = page.getByRole('alertdialog').filter({ hasText: 'Block 2 customer(s)?' });
  await dialog.waitFor();
  await dialog.getByRole('button', { name: 'Block' }).click();
  await page.getByText('2 customer(s) blocked.').waitFor();
  if (psql("select count(*) from acme_customers.customer where no in ('AC01','AC02') and blocked") !== '2') throw new Error('rows not blocked in the database');
  if (psql("select blocked from acme_customers.customer where no = 'AC03'") !== 'f') throw new Error('unselected row changed');
});
await step('business error rolls back and shows in the page', async () => {
  await page.locator('[data-page-action-menu="Process"]').click();
  await page.getByRole('menuitem', { name: 'Credit' }).hover();
  await page.getByRole('menuitem', { name: 'Clear credit limit' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Clear credit limit' }).click();
  await page.getByText('AC01 is blocked; unblock it before changing its credit.').waitFor();
  if (psql("select count(*) from acme_customers.customer where no like 'AC0%' and credit_limit = 0") !== '0') throw new Error('credit changed despite the error');
  await shot('actions-list-error');
});
await step('page action in the Reports menu', async () => {
  await page.locator('[data-page-action-menu="Reports"]').click();
  await shot('actions-reports-menu');
  await page.getByRole('menuitem', { name: 'Customer statistics' }).click();
  await page.getByText(/\d+ customers, \d+ blocked, /).waitFor();
});
await step('navigation action opens another page by its address', async () => {
  await page.locator('[data-page-action-menu="Navigation"]').click();
  await page.getByRole('menuitem', { name: 'Customers (scroll)' }).click();
  await layers().first().getByRole('heading', { name: 'Customers (scroll)', level: 1 }).waitFor();
  if (!page.url().endsWith('/customers-scroll')) throw new Error('unexpected address ' + page.url());
  await page.waitForTimeout(500);
  await shot('actions-navigation-layer');
  await page.goBack();
  await page.getByRole('heading', { name: 'Customers', exact: true, level: 1 }).waitFor();
});
await step('card action saves pending changes, runs on the row and reloads', async () => {
  await row('AC03').locator('td').nth(1).click();
  const layer = layers().first();
  await layer.getByRole('heading', { name: 'AC03', level: 1 }).waitFor();
  await page.waitForTimeout(300);
  const name = layer.locator('#field-Name');
  // Sin salir del campo (sin blur) el cambio está pendiente: la acción lo guarda antes de correr.
  await name.fill('Acción AC03 editada');
  await layer.locator('[data-page-action="ToggleBlocked"]').click();
  await page.getByText('Acción AC03 editada is now blocked.').waitFor();
  if (psql("select name || '|' || blocked::text from acme_customers.customer where no = 'AC03'") !== 'Acción AC03 editada|true') throw new Error('card action did not save and run');
  await shot('actions-card');
  await layer.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers', exact: true, level: 1 }).waitFor();
});
await step('new row disables record actions', async () => {
  // La barra de la lista: el ListPart de contactos del FactBox tiene su propio «New».
  await page.getByRole('group', { name: 'Customers actions' }).getByRole('button', { name: 'New', exact: true }).click();
  const layer = layers().first();
  await layer.getByRole('heading', { name: 'New customer', level: 1 }).waitFor();
  if (!await layer.locator('[data-page-action="ToggleBlocked"]').isDisabled()) throw new Error('record action enabled on an unsaved row');
  await layer.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers', exact: true, level: 1 }).waitFor();
});
await step('a page boolean hides one action and disables another', async () => {
  // Enabled/Visible con un bool() de la página: sin fila, «Off()» devuelve falso en la ficha de AC02.
  await page.goto(base + '/customers/AC02');
  const layer = layers().first();
  await layer.getByRole('heading', { name: 'AC02', level: 1 }).waitFor();
  await action('ToggleBlocked').waitFor();   // la ficha está lista (sus acciones se han pintado)
  if (await layer.locator('[data-page-action="HiddenByBoolean"]').count() !== 0) throw new Error('Visible = false still renders the action');
  if (!await layer.locator('[data-page-action="DisabledByBoolean"]').isDisabled()) throw new Error('Enabled = false left the action enabled');
  await shot('actions-boolean');
});

psql("delete from acme_customers.customer where no like 'AC0%'");
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
process.exit(failed ? 1 : 0);
