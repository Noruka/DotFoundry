import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };

// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
// El inicio es el Role Center del perfil (Sales Manager, el de la muestra).
// Sin perfil elegido, el inicio es el del administrador (información técnica del entorno), aunque Acme esté instalado.
await step('home', async () => { await page.goto(base + '/'); await page.getByRole('heading', { name: 'Platform Administrator', level: 1 }).waitFor(); });
await step('open list', async () => { await page.goto(base + '/customers'); await page.getByRole('heading', { name: 'Customers' }).waitFor(); await page.waitForTimeout(1500); await shot('01-list-empty'); });
await step('new card', async () => {
  await page.getByRole('button', { name: 'New' }).click();
  await page.getByRole('heading', { name: 'New customer' }).waitFor(); await page.waitForTimeout(400);
  // Guardado automático (Shiruka, 10/10 y 17/10/2026): la fila nueva se inserta al salir del campo clave y la dirección
  // pasa a la de la fila; los cambios siguientes quedan en el registro hasta salir de la página.
  await fillField('No', 'C001');
  await page.getByText('Row created.').waitFor();
  await page.waitForURL(/\/customers\/C001$/);
  await fillField('Name', 'Ana García'); await fillField('Email', 'ana@example.com');
  await page.locator('[data-save-state="pending"]').waitFor();
  await shot('02-card-new');
  await page.locator('[data-card]').getByRole('heading', { name: 'C001' }).waitFor();
  await shot('03-card-saved');
});
await step('select an enum option', async () => {
  // El desplegable (Kind) devuelve texto y la ficha lo convierte al enum; antes rompía el circuito (Shiruka, 10/10/2026).
  const layer = page.locator('[data-card]');
  await layer.getByRole('combobox').first().click();
  await page.getByRole('option', { name: 'Person' }).click();
  await page.waitForTimeout(500);
  if (await page.getByRole('listbox').count()) throw new Error('the dropdown stayed open');
  if (!(await layer.getByRole('combobox').first().innerText()).includes('Person')) throw new Error('value not applied');
  await layer.locator('[data-save-state="pending"]').waitFor();
});
await step('validation error', async () => {
  const field = page.getByLabel('Credit Limit', { exact: true });   // «Filter Credit Limit» de la lista de debajo también casa
  const typeCredit = async (text) => { await field.click(); await page.waitForTimeout(200); await field.press('Control+A'); await field.pressSequentially(text, { delay: 40 }); await page.waitForTimeout(800); await field.press('Tab'); await page.waitForTimeout(400); };
  await typeCredit('-5');
  await page.getByText('The credit limit cannot be negative.').waitFor();
  await shot('04-card-validation');
  await typeCredit('2500');
  await page.getByText('The credit limit cannot be negative.').waitFor({ state: 'detached' });
  // Salir de la página escribe lo pendiente: nombre, correo, tipo y límite de crédito.
  await page.locator('[data-card]').getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Ana García' }).getByText('ana@example.com').waitFor();
});
await step('more rows', async () => {
  for (const [no, name] of [['C002', 'Bruno Díaz'], ['C003', 'Contoso'], ['C004', 'Fabrikam']]) {
    await page.goto(base + '/customers/new');
    await page.locator('#field-No').waitFor(); await page.waitForTimeout(400);
    await fillField('No', no);
    await page.getByText('Row created.').waitFor();
    await fillField('Name', name);
    await page.locator('[data-save-state="pending"]').waitFor();
    await page.locator('[data-card]').getByRole('button', { name: 'Back', exact: true }).click();
    await page.getByRole('heading', { name: 'Customers' }).waitFor();
  }
});
await step('list shows rows', async () => {
  await page.goto(base + '/customers');
  await page.getByText('Bruno Díaz').waitFor();
  await page.getByText('4 rows').first().waitFor();
  await shot('05-list-rows');
});
await step('sort by name desc', async () => {
  const name = page.getByRole('columnheader', { name: /Name/ }).getByText('Name', { exact: true });
  await name.click(); await page.waitForTimeout(600);
  await name.click(); await page.waitForTimeout(800);
  const first = await page.locator('tbody tr').first().innerText();
  if (!first.includes('Fabrikam')) throw new Error('first row is ' + first);
  await shot('06-list-sorted');
});
await step('filter contains', async () => {
  const header = page.getByRole('columnheader', { name: /Name/ });
  await header.hover();
  const buttons = header.getByRole('button');
  console.log('   header buttons:', await buttons.count(), (await buttons.allInnerTexts()).join('|'), (await header.locator('button').evaluateAll(b => b.map(x => x.getAttribute('aria-label')))).join('|'));
  await header.locator('button[aria-label*="ilter"]').first().click();
  await page.waitForTimeout(500);
  await shot('07-filter-popover');
  const input = page.locator('[data-slot=popover-content] input, [role=dialog] input').first();
  await input.fill('contoso');
  await page.getByRole('button', { name: /Apply/ }).click();
  await page.waitForTimeout(800);
  await page.getByText('1 rows').first().waitFor();
  await shot('08-list-filtered');
});
await step('open row', async () => {
  // Pulsar la fila solo la selecciona (Shiruka, 11/10/2026): la ficha se abre desde el enlace de la clave y navega a su
  // dirección legible; Back vuelve a la lista.
  await page.locator('tbody tr').filter({ hasText: 'Contoso' }).getByText('C003', { exact: true }).click();
  await page.waitForURL(/\/customers\/C003$/);
  const layer = page.locator('[data-card]');
  await layer.getByRole('heading', { name: 'C003' }).waitFor();
  await layer.getByRole('button', { name: 'Back', exact: true }).click();
  await layer.waitFor({ state: 'detached' });
  await page.waitForURL(/\/customers(\?.*)?$/);
});
await step('select and delete', async () => {
  await page.getByRole('button', { name: /Clear all/ }).click().catch(() => {});
  await page.getByText('Bruno Díaz').waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Fabrikam' }).getByRole('checkbox').click();
  await page.getByRole('button', { name: /Delete 1/ }).click();
  await shot('09-delete-confirm');
  await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: 'Delete' }).click();
  await page.getByText('1 row deleted.').waitFor();
  await page.getByText('3 rows').first().waitFor();
  await shot('10-list-after-delete');
});
await step('command palette', async () => {
  await page.keyboard.press('Control+K');
  await page.getByPlaceholder('Type a page name or a command…').fill('cust');
  await page.getByRole('option', { name: /^Customers/ }).first().waitFor();
  // Las fichas no tienen categoría de uso y no salen en el buscador.
  if (await page.getByRole('option', { name: /Customer Card/ }).count()) throw new Error('card page listed in the palette');
  await shot('11-palette');
  await page.keyboard.press('Escape');
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
