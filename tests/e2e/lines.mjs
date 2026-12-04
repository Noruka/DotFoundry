// Inserción en línea y campos autoincrementales (Shiruka, 11/10/2026): en una página con [Page(DelayedInsert = true)]
// «New» añade una línea vacía arriba del grid en modo edición, se rellena celda a celda y se inserta al salir de la línea
// (pasar a otra fila, otra línea nueva, dejar de editar); el número de la clave autoincremental lo pone PostgreSQL y la
// celda no se edita. Una línea sin tocar se descarta; una a la que le falta un dato no deja salir. En la ficha del
// cliente, la subpágina de comentarios hereda el cliente del enlace. Una lista sin DelayedInsert («Customers») sigue
// abriendo la ficha con «New». Crea sus clientes LN01 y LN02 (los comentarios se borran con ellos, en cascada).
// Capturas lines-*.png en claro.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { execSync } from 'node:child_process';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const db = process.env.DOTFOUNDRY_E2E_DB ?? 'dotfoundry_env_default_production';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d ${db} -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const seed = () => {
  psql("delete from acme_customers.customer where no like 'LN0%'");
  psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values " +
    [['LN01', 'Línea Uno'], ['LN02', 'Línea Dos']].map(([n, name]) => `('Main', '${n}', '${name}', 100, false, 0, gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead')`).join(','));
};
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1400, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const comments = (sql = '') => psql(`select count(*) from acme_customers.customer_comment where customer_no like 'LN0%' ${sql}`);
const grid = page.locator('[data-list="Acme.Customers.CustomerCommentList"]');
const rows = () => grid.locator('tbody tr');

// Elige un cliente en el desplegable con búsqueda de la celda abierta.
const chooseCustomer = async (scope, no) => {
  await scope.getByRole('combobox', { name: 'Customer No.' }).click();
  await page.getByPlaceholder('Search…').fill(no);
  await page.getByRole('option', { name: new RegExp(no) }).click();
  await page.getByRole('option').first().waitFor({ state: 'detached' });
};
// Abre una celda con el lápiz del grid (una celda vacía no tiene texto que pulsar).
const openCell = (scope, title) => scope.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
// Escribe en la celda abierta de la línea y la acepta con Enter.
const typeCell = async (scope, id, text) => {
  const input = scope.locator('#field-' + id);
  await input.waitFor();
  await input.fill(text);
  await input.press('Enter');
  await input.waitFor({ state: 'detached' });
};

seed();
await signIn(page, base);

await step('a list without DelayedInsert still opens the card with New', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('[data-list="Acme.Customers.CustomerList"]').getByRole('button', { name: 'New', exact: true }).click();
  await page.getByRole('heading', { name: 'New customer' }).waitFor();
  if (!page.url().endsWith('/customers/new')) throw new Error('unexpected address ' + page.url());
});

await step('New adds an empty line on top in edit mode, with the auto-increment cell read-only', async () => {
  await page.goto(base + '/customer-comments');
  await page.getByRole('heading', { name: 'Customer Comments' }).waitFor();
  await page.waitForTimeout(500);
  const before = await rows().count();
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  // La primera celda que se rellena (el cliente) se abre sola; el número de entrada no tiene editor.
  await grid.getByRole('combobox', { name: 'Customer No.' }).waitFor();
  if (await grid.locator('[data-toggle="edit"][aria-pressed="true"]').count() !== 1) throw new Error('not in edit mode');
  if (await grid.locator('#field-EntryNo').count()) throw new Error('the auto-increment key has an editor');
  if (page.url().endsWith('/new')) throw new Error('New opened a card');
  if (await rows().count() < before + 1 && before > 0) throw new Error('no new line in the grid');
  await chooseCustomer(grid, 'LN01');
  await shot('lines-new-line');
});

await step('the line is not inserted cell by cell, only when leaving it', async () => {
  const line = rows().first();
  await openCell(line, 'Comment');
  await typeCell(line, 'Comment', 'Primera línea');
  await page.waitForTimeout(400);
  if (comments() !== '0') throw new Error('inserted before leaving the line');
  // Otra línea nueva es salir de la anterior: se inserta y PostgreSQL le da su número.
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  await grid.getByRole('combobox', { name: 'Customer No.' }).waitFor();
  await page.getByText(/Line not inserted/).waitFor({ state: 'detached', timeout: 1000 }).catch(() => {});
  if (comments() !== '1') throw new Error('the first line was not inserted when leaving it: ' + comments());
  const entry = psql("select entry_no from acme_customers.customer_comment where comment = 'Primera línea'");
  await rows().nth(1).filter({ hasText: 'Primera línea' }).getByText(entry, { exact: true }).waitFor();
});

await step('a line missing data cannot be left, and the user keeps what they typed', async () => {
  // La línea nueva tiene el cliente vacío: OnInsert lo exige al salir.
  const line = rows().first();
  await page.keyboard.press('Escape');
  await openCell(line, 'Comment');
  await typeCell(line, 'Comment', 'Sin cliente');
  await grid.locator('[data-toggle="edit"]').click();   // dejar de editar es salir de la línea
  await page.getByText('Line not inserted').first().waitFor();
  if (await grid.locator('[data-toggle="edit"][aria-pressed="true"]').count() !== 1) throw new Error('left edit mode with a pending line');
  await rows().first().getByText('Sin cliente').waitFor();
  await shot('lines-missing-data');
  await openCell(rows().first(), 'Customer No.');
  await chooseCustomer(rows().first(), 'LN02');
  await rows().first().getByRole('button', { name: 'Save', exact: true }).click();   // aceptar la celda (Escape la descartaría)
  await grid.locator('[data-toggle="edit"]').click();
  await grid.locator('[data-toggle="edit"][aria-pressed="false"]').waitFor();
  if (comments() !== '2') throw new Error('expected two comments, got ' + comments());
  const [first, second] = psql("select string_agg(entry_no::text, ',' order by entry_no) from acme_customers.customer_comment where customer_no like 'LN0%'").split(',').map(Number);
  if (second !== first + 1) throw new Error(`numbers ${first}, ${second} are not consecutive`);
});

await step('an untouched new line is discarded when leaving it', async () => {
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  await grid.getByRole('combobox', { name: 'Customer No.' }).waitFor();
  await page.keyboard.press('Escape');
  await grid.locator('[data-toggle="edit"]').click();
  await grid.locator('[data-toggle="edit"][aria-pressed="false"]').waitFor();
  if (comments() !== '2') throw new Error('the empty line was inserted');
  if (errors.some(e => e.includes('Line not inserted'))) throw new Error('error for an empty line');
});

await step('an existing line edits cell by cell but its key does not open', async () => {
  await grid.locator('[data-toggle="edit"]').click();
  await grid.locator('[data-toggle="edit"][aria-pressed="true"]').waitFor();
  const row = rows().filter({ hasText: 'Primera línea' });
  await row.getByText('Primera línea', { exact: true }).click();   // pulsar el valor abre la celda
  await typeCell(row, 'Comment', 'Primera línea editada');
  await page.waitForTimeout(500);
  // La fila se escribe al salir de ella, no celda a celda.
  if (comments("and comment = 'Primera línea editada'") !== '0') throw new Error('the row was written before leaving it');
  await row.locator('td').nth(1).click();   // EntryNo: autoincremental, sin editor
  await page.waitForTimeout(300);
  if (await row.locator('#field-EntryNo').count()) throw new Error('the key of a saved row opened');
  await grid.locator('[data-toggle="edit"]').click();   // dejar de editar es salir de la fila
  await page.waitForTimeout(500);
  if (comments("and comment = 'Primera línea editada'") !== '1') throw new Error('edit not saved when leaving the row');
});

await step('in the customer card, a new comment line inherits the customer from the link', async () => {
  await page.goto(base + '/customers/LN01');
  const part = page.locator('[data-part="Acme.Customers.CustomerCommentsPart"]');
  await part.waitFor();
  await part.locator('tbody tr').filter({ hasText: 'Primera línea editada' }).waitFor();
  // Un cambio de la cabecera queda pendiente; añadir una línea lo escribe antes.
  await page.waitForTimeout(400);
  const name = page.locator('#field-Name');
  await name.fill('Cliente con líneas'); await name.press('Tab');
  await page.locator('[data-card] [data-save-state="pending"]').first().waitFor();
  if (psql("select name from acme_customers.customer where no = 'LN01'") === 'Cliente con líneas') throw new Error('the header was written before it was needed');
  await part.getByRole('button', { name: 'New', exact: true }).click();
  await page.locator('[data-card] [data-save-state="saved"]').first().waitFor();
  if (psql("select name from acme_customers.customer where no = 'LN01'") !== 'Cliente con líneas') throw new Error('adding a line did not write the header');
  // Sin columna de cliente: la primera celda que se abre es la fecha.
  await part.locator('#field-Date').waitFor();
  await page.keyboard.press('Escape');
  const line = part.locator('tbody tr').first();
  await openCell(line, 'Comment');
  await typeCell(line, 'Comment', 'Desde la ficha');
  await shot('lines-card-part');
  // Salir de la página (Back de la ficha) inserta la línea pendiente.
  await page.locator('[data-card]').first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.goto(base + '/customer-comments');
  await page.getByRole('heading', { name: 'Customer Comments' }).waitFor();
  if (comments("and customer_no = 'LN01' and comment = 'Desde la ficha'") !== '1') throw new Error('the part line was not inserted with the linked customer');
  await rows().filter({ hasText: 'Desde la ficha' }).waitFor();
  await shot('lines-list');
});

await step('a DelayedInsert card is inserted only when a line needs it, and the line gets its number', async () => {
  // La ficha de cuenta del CRM lleva [Page(DelayedInsert = true)] y numera la cuenta con una serie: escribir el nombre no
  // la inserta; añadir el primer contacto la inserta (numerada), la dirección pasa a la suya y el contacto hereda el número.
  const accounts = (name) => psql(`select coalesce(string_agg(no, ','), '') from northwind_crm.account where name = '${name}'`);
  psql("delete from northwind_crm.account where name = 'Diferida S.L.'");
  await page.goto(base + '/accounts/new');
  await page.locator('[data-card]').first().getByRole('heading', { name: 'New account' }).waitFor();
  await page.waitForTimeout(500);
  const name = page.locator('#field-Name');
  await name.fill('Diferida S.L.'); await name.press('Tab');
  await page.locator('[data-card] [data-save-state="pending"]').first().waitFor();
  await page.waitForTimeout(500);
  if (accounts('Diferida S.L.') !== '') throw new Error('the account was inserted before it was needed');
  if (!page.url().endsWith('/accounts/new')) throw new Error('address changed before the insert: ' + page.url());
  const contacts = page.locator('[data-part="Northwind.Crm.AccountContactsPart"]');
  await contacts.getByRole('button', { name: 'New', exact: true }).click();
  await page.getByText('Row created.').waitFor();
  const no = accounts('Diferida S.L.');
  if (!no || no.includes(',')) throw new Error('account rows: ' + no);
  await page.locator('[data-card]').first().getByRole('heading', { name: 'New contact' }).waitFor();
  if (!decodeURIComponent(page.url()).includes(`AccountNo=${no}`)) throw new Error('the new contact does not carry the account: ' + page.url());
  await shot('lines-delayed-card');
  // Atrás vuelve a la cuenta ya insertada (su dirección sustituyó a la de «new»).
  await page.goBack();
  await page.locator('[data-card]').first().getByRole('heading', { name: no }).waitFor();
  psql(`delete from northwind_crm.account where no = '${no}'`);
});

psql("delete from acme_customers.customer where no like 'LN0%'");
await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { console.log('ERRORS\n' + relevant.join('\n')); failed++; }
console.log(failed ? `${failed} failure(s)` : 'all steps passed');
process.exit(failed ? 1 : 0);
