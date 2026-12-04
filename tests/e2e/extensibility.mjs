import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
// Fase 3: con Fabrikam instalado (extensions.mjs), la ficha y la lista de clientes de Acme enseñan los campos que Fabrikam
// añade con su extensión de tabla y de página, el gancho de la extensión y el suscriptor OnAfterValidate responden al
// editar, la instalación por empresa sembró un vehículo, un suscriptor impide borrar un cliente con vehículos, la
// acción con servicio inyectado informa, y el conjunto de permisos declarado en código aparece como del sistema.
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const layer = () => page.locator('[data-card]');
const row = (text) => page.locator('tbody tr').filter({ hasText: text });
const deleteRow = async (text) => { await row(text).getByRole('checkbox').click(); await page.getByRole('button', { name: /Delete 1/ }).click(); await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: 'Delete' }).click(); };   // la ficha es una capa sobre la lista, que tiene sus propios «Filter …»
const typeInto = async (field, text) => { await field.click(); await page.waitForTimeout(200); await field.press('Control+A'); await field.pressSequentially(text, { delay: 40 }); await page.waitForTimeout(800); await field.press('Tab'); await page.waitForTimeout(400); };

await signIn(page, base);
await step('seeded vehicle from the per-company install', async () => {
  await page.goto(base + '/vehicles');
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.getByText('DEMO-001').waitFor();
  await shot('70-vehicles-seeded');
});
await step('extension column and filter field in the customer list', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).waitFor();
  await page.getByRole('button', { name: 'Filters' }).click();
  await page.getByLabel('Fleet Manager').waitFor();
  await shot('71-customer-list-extended');
  await page.getByRole('button', { name: 'Filters' }).click();
});
await step('new customer with extension fields and the OnAfterValidate subscriber', async () => {
  await page.getByRole('button', { name: 'New' }).click();
  await page.getByRole('heading', { name: 'New customer' }).waitFor(); await page.waitForTimeout(400);
  await page.getByRole('heading', { name: 'Fleet' }).waitFor();                      // el grupo añadido por Fabrikam
  await fillField('No', 'X001');
  await page.getByText('Row created.').waitFor();                                     // guardado automático al completar la clave
  await fillField('Name', 'Extended Co.');
  await page.locator('#field-CustomerFleet-FleetManager').waitFor();                 // colocado detrás de E-Mail
  const discount = layer().getByLabel('Fleet Discount %', { exact: true });
  await typeInto(discount, '80');
  await page.getByText('The fleet discount is between 0 and 50 %.').waitFor();       // OnValidate de la extensión de tabla
  await typeInto(discount, '30');
  await page.getByText('Discounts above 20 % need a fleet manager.').waitFor();      // suscriptor OnAfterValidate
  await shot('72-customer-card-validate');
  await fillField('CustomerFleet-FleetManager', 'Ana');
  await typeInto(discount, '30');
  await page.getByText('Discounts above 20 % need a fleet manager.').waitFor({ state: 'detached' });
  await page.locator('[data-save-state="pending"]').waitFor();   // se escribe al salir (Back)
  await shot('73-customer-card-saved');
  await page.getByRole('button', { name: 'Back' }).click();
  await page.getByRole('row', { name: /X001/ }).getByText('30.00').waitFor();         // la columna de la extensión en la lista
});
await step('sort by the extension column', async () => {
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).click();
  await page.waitForTimeout(800);
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).click();
  await page.waitForTimeout(800);
  const first = page.getByRole('row').nth(1);
  if (!(await first.innerText()).includes('X001')) throw new Error('X001 should come first when sorting by discount descending');
  await shot('74-customer-list-sorted');
});
await step('vehicle for the customer, then the subscriber blocks the delete', async () => {
  await page.goto(base + '/vehicles/new');
  await page.locator('#field-Plate').waitFor(); await page.waitForTimeout(400);
  await fillField('Plate', 'X-CAR');
  await page.getByText('Row created.').waitFor();
  await fillField('Model', 'Pickup');
  const owner = page.locator('main').getByRole('combobox').filter({ hasText: /Choose customer/ }).first();
  await owner.click();
  await page.getByPlaceholder('Search…').fill('X001');
  await page.getByRole('option', { name: /X001/ }).click();
  await page.locator('[data-save-state="pending"]').waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();   // escribe lo pendiente (un page.goto lo perdería)
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.goto(base + '/customers');
  await page.getByText('X001').waitFor();
  await deleteRow('X001');
  await page.getByText('still has vehicles').waitFor();
  await shot('75-delete-blocked-by-subscriber');
});
await step('action with an injected extension service', async () => {
  await page.goto(base + '/vehicles');
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.getByRole('button', { name: 'Reports' }).click();
  await page.getByRole('menuitem', { name: 'Average mileage' }).click();
  await page.getByText(/Average mileage: [\d,]+ km\./).waitFor();
  await shot('76-average-mileage');
});
await step('permission set declared in code', async () => {
  await page.goto(base + '/permission-sets');
  await page.getByRole('heading', { name: 'Permission sets', level: 1 }).waitFor();
  await page.getByRole('row', { name: /FLEET/ }).getByText('Fleet management').waitFor();
  await page.getByRole('row', { name: /FLEET/ }).getByText('Yes', { exact: true }).waitFor();   // de sistema
  await shot('77-permission-sets');
});
await step('clean up', async () => {
  await page.goto(base + '/vehicles');
  await page.getByText('X-CAR').waitFor();
  await deleteRow('X-CAR');
  await page.getByText('1 row deleted.').waitFor();
  await page.goto(base + '/customers');
  await page.getByText('X001').waitFor();
  await deleteRow('X001');
  await page.getByText('1 row deleted.').waitFor();
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
