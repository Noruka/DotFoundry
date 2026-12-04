// Recorrido de la navegación por URL (Shiruka, 10/10/2026): la ficha de una fila es una dirección legible
// (/customers/C001), el botón atrás del navegador vuelve a la lista, las direcciones antiguas (/page/…) redirigen, una
// fila nueva se inserta sola al completar la clave y su dirección pasa a ser la de la fila, los cambios pendientes se
// guardan al salir de la página, y el modo «Edit list» edita celda a celda. Capturas en claro y oscuro. Requiere al menos
// una fila en Customers.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const layers = () => page.locator('[data-card]');
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const list = base + '/customers';

// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);

await step('old address redirects to the readable one', async () => {
  await page.goto(base + '/page/Acme.Customers.CustomerList');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForURL(/\/customers$/);
  await page.locator('tbody tr').first().waitFor();
});
await step('a row click opens its card; shift and ctrl clicks select instead; the key and Detail still open', async () => {
  const row = page.locator('tbody tr').first();
  const first = (await row.locator('td').nth(1).innerText()).trim();
  // Un clic sin tecla en la fila abre su ficha.
  await row.locator('td').nth(3).click();
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  if (!page.url().endsWith('/customers/' + encodeURIComponent(first))) throw new Error('row click opened ' + page.url());
  await page.waitForTimeout(600);
  await shot('stack-card-light');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  // Mayús+clic selecciona (sin abrir); Ctrl+clic añade otra fila.
  await page.keyboard.down('Shift');
  await page.locator('tbody tr').nth(1).locator('td').nth(3).click();
  await page.keyboard.up('Shift');
  await page.getByRole('button', { name: 'Delete 1', exact: true }).waitFor();
  await page.keyboard.down('Control');
  await page.locator('tbody tr').nth(2).locator('td').nth(3).click();
  await page.keyboard.up('Control');
  await page.getByRole('button', { name: 'Delete 2', exact: true }).waitFor();
  if (!page.url().endsWith('/customers')) throw new Error('shift or ctrl click navigated to ' + page.url());
  await page.getByRole('button', { name: 'Clear selection' }).click();
  // Detalle abre la línea seleccionada (la de la casilla marcada), desde una carga limpia de la lista.
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  // La casilla no abre la ficha: solo selecciona.
  await page.locator('tbody tr').first().getByRole('checkbox').click();
  await page.waitForTimeout(300);
  if (!page.url().endsWith('/customers')) throw new Error('checkbox click navigated to ' + page.url());
  // El de la barra de la lista (el primero en la página; las subpáginas de los FactBoxes también tienen Detalle).
  await page.locator('[data-action="detail"]').first().click();   // icono de la barra, con su tooltip
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  if (!page.url().endsWith('/customers/' + encodeURIComponent(first))) throw new Error('Detail opened ' + page.url());
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.locator('tbody tr').first().getByRole('checkbox').click();   // deselecciona
});
await step('browser back returns to the list, Back too', async () => {
  await page.locator('tbody tr').first().locator('td').nth(1).getByRole('button').click();
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').first().locator('td').nth(1).getByRole('button').click();
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await layers().first().waitFor({ state: 'detached' });
  await page.waitForURL(/\/customers$/);
});
await step('a direct link to a card opens it and Back goes to its list', async () => {
  const first = (await page.locator('tbody tr').first().locator('td').nth(1).innerText()).trim();
  await page.goto(base + '/customers/' + encodeURIComponent(first));
  await layers().first().getByRole('heading', { name: first }).waitFor();
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForURL(/\/customers$/);
});
await step('new row is inserted when its key is complete and the address follows', async () => {
  // Una pasada anterior que falló antes de borrar su C900 lo deja: se quita antes de crearlo.
  psql("delete from acme_customers.customer where no = 'C900'");
  await page.getByRole('button', { name: 'New' }).first().click();  // el primero: el de la lista, no el del FactBox de contactos
  await page.waitForURL(/\/customers\/new$/);
  await layers().first().getByRole('heading', { name: 'New customer' }).waitFor();
  await page.waitForTimeout(300);
  await fillField('No', 'C900');
  await page.getByText('Row created.').waitFor();
  await page.waitForURL(/\/customers\/C900$/);
  // La ficha sigue montada y el foco en el campo siguiente: se sigue escribiendo sin más.
  if ((await page.evaluate(() => document.activeElement?.id)) !== 'field-Name') throw new Error('focus lost after the insert');
  await fillField('Name', 'Apilado S.L.');
  // El cambio queda en el registro y se escribe al salir de la página o cuando hace falta.
  await layers().first().locator('[data-save-state="pending"]').waitFor();
  await layers().first().getByRole('heading', { name: 'C900' }).waitFor();
});
// Al enfocarse, el campo numérico quita el formato y vuelve a pintar el valor: Ctrl+A justo después del clic podía no
// seleccionar nada (se quedaba «1000.00» delante de lo escrito). Se espera un momento antes de seleccionar.
await step('a field validation error keeps what was typed and the row unsaved', async () => {
  const credit = page.getByLabel('Credit Limit', { exact: true });
  await credit.click(); await page.waitForTimeout(300); await credit.press('Control+A'); await credit.pressSequentially('-5', { delay: 40 }); await page.waitForTimeout(800); await credit.press('Tab'); await page.waitForTimeout(400);
  await page.getByText('The credit limit cannot be negative.').waitFor();
  if (!(await credit.inputValue()).startsWith('-5')) throw new Error('typed value lost: ' + await credit.inputValue());
  await credit.click(); await page.waitForTimeout(300); await credit.press('Control+A'); await credit.pressSequentially('2500', { delay: 40 }); await page.waitForTimeout(800); await credit.press('Tab'); await page.waitForTimeout(400);
  await page.getByText('The credit limit cannot be negative.').waitFor({ state: 'detached' });
  await layers().first().locator('[data-save-state="pending"]').waitFor();
});
await step('reload writes the pending changes first', async () => {
  await layers().first().getByRole('button', { name: 'Reload', exact: true }).click();
  await layers().first().locator('[data-save-state="saved"]').waitFor();
  if (await page.getByLabel('Name', { exact: true }).inputValue() !== 'Apilado S.L.') throw new Error('name lost on reload');
  if (!(await page.getByLabel('Credit Limit', { exact: true }).inputValue()).includes('2')) throw new Error('credit limit lost on reload');
});
await step('leaving the page saves the pending change', async () => {
  // Sin salir del campo (sin blur): Back guarda lo pendiente antes de irse.
  await page.locator('#field-Email').fill('apilado@example.com');
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Apilado S.L.' }).getByText('apilado@example.com').waitFor();
});
await step('edit list: a cell opens on click and saves on Enter', async () => {
  await page.locator('[data-list="Acme.Customers.CustomerList"] [data-toggle="edit"]').first().click();
  const target = page.locator('tbody tr').filter({ hasText: 'C900' });
  await target.locator('td').nth(2).click();                      // la celda Name, no la fila
  const name = target.locator('#field-Name');
  await name.waitFor();
  await page.waitForTimeout(300);   // el grid mueve el foco al editor en cuanto se pinta
  if (await page.evaluate(() => document.activeElement?.id) !== 'field-Name') throw new Error('focus is not in the cell editor');
  await shot('stack-edit-list-light');
  await name.fill('Apilado en línea S.L.'); await name.press('Enter');   // Enter acepta la celda; la fila se escribe al salir de ella
  await page.locator('tbody tr').filter({ hasText: 'Apilado en línea S.L.' }).waitFor();
  await page.waitForTimeout(400);
  if (psql("select name from acme_customers.customer where no = 'C900'") !== 'Apilado S.L.') throw new Error('the row was written before leaving it');
  // Pasar a otra celda abre esa y deja guardada la anterior; Escape la cierra sin cambiar nada.
  await target.locator('td').nth(4).click();
  await target.locator('#field-CreditLimit').waitFor();
  await page.keyboard.press('Escape');
  await target.locator('#field-CreditLimit').waitFor({ state: 'detached' });
  await page.locator('[data-list="Acme.Customers.CustomerList"] [data-toggle="edit"]').first().click();   // el mismo botón vuelve a solo lectura
  await page.waitForTimeout(300);
  if (await target.locator('#field-Name').count()) throw new Error('still editing after View');
  if (psql("select name from acme_customers.customer where no = 'C900'") !== 'Apilado en línea S.L.') throw new Error('leaving the row did not write it');
  await page.reload();
  await page.locator('tbody tr').filter({ hasText: 'Apilado en línea S.L.' }).waitFor();   // persistido
});
await step('dark mode card', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: 'Apilado en línea' }).locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  await layers().first().getByRole('heading', { name: 'C900' }).waitFor();
  await page.waitForTimeout(600);
  await shot('stack-card-dark');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: false })));
});
await step('delete from the card returns to the list', async () => {
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: 'Apilado en línea' }).locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  await layers().first().getByRole('button', { name: 'Delete', exact: true }).first().click();  // el de la ficha, no el de la subpágina de contactos
  await page.getByRole('alertdialog').filter({ hasText: 'Delete C900?' }).getByRole('button', { name: 'Delete' }).click();
  await page.getByText('Row deleted.').waitFor();
  await layers().first().waitFor({ state: 'detached' });
  await page.waitForURL(/\/customers$/);
  await page.getByText('Apilado en línea').waitFor({ state: 'detached' });
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
process.exit(failed ? 1 : 0);
