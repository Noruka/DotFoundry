// Recorrido de los paneles laterales y las subpáginas: panel de filtros plegable a la
// izquierda de una lista (sintaxis de filtros), FactBoxes plegables a la derecha que siguen a la fila seleccionada,
// y un ListPart en la ficha enlazado por campos, desde el que un registro nuevo hereda el enlace. Crea sus propios datos.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { showFilter } from './filterbox.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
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
const layers = () => page.locator('[data-card]');
const fillField = async (scope, id, text) => { const f = scope.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const list = base + '/customers';
const no = 'P' + String(Date.now() % 100000).padStart(5, '0');

await step('a customer to work with', async () => {
  await page.goto(list);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('button', { name: 'New' }).click();
  await layers().first().getByRole('heading', { name: 'New customer' }).waitFor();
  await page.waitForTimeout(300);
  // Una ficha nueva no muestra FactBoxes ni subpáginas: no hay registro con el que enlazar.
  if (await layers().first().locator('[data-factbox-area]').count()) throw new Error('factboxes shown for a new row');
  await fillField(layers().first(), 'No', no);
  await page.getByText('Row created.').waitFor();
  await fillField(layers().first(), 'Name', 'Partes y Filtros S.A.');
  await layers().first().locator('[data-save-state="saved"]').waitFor();
  await layers().first().getByRole('heading', { name: no }).waitFor();
});
await step('card: factbox follows the record and the contacts part is empty', async () => {
  const layer = layers().first();
  await layer.locator('[data-factbox-area]').waitFor();
  await layer.locator('[data-factbox="Acme.Customers.CustomerDetailsFactBox"]').getByText('Credit Limit').waitFor();
  await layer.locator('[data-part="Acme.Customers.CustomerContactsPart"]').getByText('No customer contact yet').waitFor();
  await page.waitForTimeout(400);
  await shot('parts-card-light');
});
await step('new contact from the part inherits the customer no. (in the address)', async () => {
  const layer = layers().first();
  await layer.locator('[data-part="Acme.Customers.CustomerContactsPart"]').getByRole('button', { name: 'New' }).click();
  // La ficha nueva navega a su dirección con el enlace de la subpágina como filtro: /customer-contacts/new?CustomerNo=…
  await page.waitForURL(new RegExp('/new\\?CustomerNo=' + no + '$'));
  const contact = layers().first();
  await contact.getByRole('heading', { name: 'New customer contact' }).waitFor();
  await page.waitForTimeout(300);
  const inherited = await contact.locator('#field-CustomerNo').inputValue();
  if (inherited !== no) throw new Error('CustomerNo not inherited: ' + JSON.stringify(inherited));
  // La clave del contacto (cliente + nombre) se completa al salir de Name: ahí se inserta.
  await fillField(contact, 'Name', 'Ana Contacto');
  await contact.getByRole('heading', { name: 'New customer contact' }).waitFor({ state: 'detached' });
  await fillField(contact, 'Email', 'ana@example.com');
  await contact.locator('[data-save-state="saved"]').waitFor();
  await contact.getByRole('button', { name: 'Back', exact: true }).click();
  // Atrás vuelve a la ficha del cliente, cuya subpágina muestra el contacto.
  await page.waitForURL(new RegExp('/customers/' + no + '$'));
  await layers().first().locator('[data-part="Acme.Customers.CustomerContactsPart"]').getByText('Ana Contacto').waitFor();
});
await step('card: a subpage folds and unfolds, its list is not loaded while folded', async () => {
  const layer = layers().first();
  const part = layer.locator('[data-part="Acme.Customers.CustomerContactsPart"]');
  await part.getByText('Ana Contacto').waitFor();
  await part.locator('[data-action="fold"]').click();
  await part.getByText('Ana Contacto').waitFor({ state: 'detached' });
  if (await part.locator('tbody').count()) throw new Error('the list of a folded subpage is still mounted');
  // Pulsar en el título de la cabecera (no en el icono) también despliega: toda la cabecera pliega.
  await part.locator('[data-action="fold"]').locator('xpath=ancestor::*[contains(@class,"cursor-pointer")][1]').click({ position: { x: 24, y: 16 } });
  await part.getByText('Ana Contacto').waitFor();
});
await step('card: factbox pane collapses and expands', async () => {
  const layer = layers().first();
  await layer.locator('[data-toggle="factbox"]').click();
  await layer.locator('[data-factbox-area]').waitFor({ state: 'detached' });
  await layer.locator('[data-toggle="factbox"]').click();
  await layer.locator('[data-factbox-area]').waitFor();
  await layer.getByRole('button', { name: 'Back', exact: true }).click();
  await page.waitForURL(/\/customers$/);
});
await step('list: filter pane with filter syntax filters the grid and the column', async () => {
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  if (await page.locator('[data-filter-pane]').count()) throw new Error('filter pane open by default');
  await page.locator('[data-toggle="filters"]').first().click();
  await page.locator('[data-filter-pane]').waitFor();
  await showFilter(page, 'No');
  const f = page.locator('#filter-No');
  await f.fill(no.slice(0, 2) + '*'); await f.press('Enter');
  await page.getByText('Filtered').waitFor();
  await page.locator('tbody tr').filter({ hasText: no }).waitFor();
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
  // Una sintaxis que no se entiende se señala y no filtra.
  await showFilter(page, 'CreditLimit');
  const c = page.locator('#filter-CreditLimit');
  await c.fill('abc'); await c.press('Enter');
  await page.getByText(/is not a number/).waitFor();
  await c.fill('..5000'); await c.press('Enter');
  await page.getByText(/is not a number/).waitFor({ state: 'detached' });
  await page.getByRole('button', { name: /Filters \(2\)/ }).waitFor();
  await page.waitForTimeout(400);
  await shot('parts-list-filters-light');
  await page.locator('[data-filter-pane]').getByRole('button', { name: 'Clear' }).click();
  await page.getByText('Filtered').waitFor({ state: 'detached' });
});
await step('list: factboxes follow the selected row', async () => {
  const area = page.locator('[data-factbox-area]');
  await area.waitFor();
  await area.getByText('Select a row').first().waitFor();
  await page.locator('tbody tr').filter({ hasText: no }).getByRole('checkbox').click();
  await area.locator('[data-factbox="Acme.Customers.CustomerContactsPart"]').getByText('Ana Contacto').waitFor();
  await area.locator('[data-factbox="Acme.Customers.CustomerDetailsFactBox"]').getByText('Company').waitFor();
  await page.waitForTimeout(400);
  await shot('parts-list-factbox-light');
  await page.locator('[data-toggle="factbox"]').first().click();
  await area.waitFor({ state: 'detached' });
  await page.locator('[data-toggle="factbox"]').first().click();
  await area.waitFor();
});
await step('dark mode', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(list);
  await page.locator('[data-toggle="filters"]').first().click();
  await page.locator('[data-filter-pane]').waitFor();
  await page.locator('tbody tr').filter({ hasText: no }).getByRole('checkbox').click();
  await page.locator('[data-factbox="Acme.Customers.CustomerContactsPart"]').getByText('Ana Contacto').waitFor();
  await page.waitForTimeout(600);
  await shot('parts-list-dark');
  await page.locator('tbody tr').filter({ hasText: no }).locator('td').nth(1).click();
  await layers().first().locator('[data-part="Acme.Customers.CustomerContactsPart"]').getByText('Ana Contacto').waitFor();
  await page.waitForTimeout(600);
  await shot('parts-card-dark');
});
await step('clean up', async () => {
  await page.evaluate(() => localStorage.removeItem('bb-theme'));
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: no }).locator('td').nth(1).click();
  const layer = layers().first();
  const part = layer.locator('[data-part="Acme.Customers.CustomerContactsPart"]');
  await part.getByText('Ana Contacto').waitFor();
  await part.locator('tbody tr').first().getByRole('checkbox').click();
  await part.getByRole('button', { name: /^Delete 1$/ }).click();
  await page.locator('[role="dialog"], [role="alertdialog"]').filter({ hasText: 'Delete' }).filter({ hasText: '?' }).last().getByRole('button', { name: 'Delete', exact: true }).click();
  await part.getByText('No customer contact yet').waitFor();
  await layer.getByRole('button', { name: 'Delete', exact: true }).first().click();
  await page.locator('[role="dialog"], [role="alertdialog"]').filter({ hasText: 'Delete' }).filter({ hasText: '?' }).last().getByRole('button', { name: 'Delete', exact: true }).click();
  await layer.waitFor({ state: 'detached' });
  await page.locator('tbody tr').filter({ hasText: no }).waitFor({ state: 'detached' });
});

await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
console.log(failed ? `FAILED ${failed}` : 'ALL OK');
process.exit(failed ? 1 : 0);
