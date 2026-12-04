// Idiomas (punto 17): el administrador elige español en «My settings», la interfaz, los captions de las extensiones, los
// textos de Blueprint y los formatos cambian, la dirección sigue en inglés y, al volver a «lo del navegador», todo vuelve
// al inglés. Deja al administrador sin idioma ni región guardados (los demás recorridos esperan inglés).
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn, admin } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry -v ON_ERROR_STOP=1 -qAt -c "${sql.replaceAll('"', '\\"')}"`, { encoding: 'utf8' }).trim();
const reset = () => psql(`update dotfoundry_security."user" set "Language" = null, "Region" = null where "Email" = '${admin.email}'`);
reset();

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 950 }, locale: 'en-US' });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
// «My settings» es una ficha (15/10/2026): idioma y región son relaciones con desplegable de búsqueda que quedan en el
// registro al elegirlas; «Apply» los escribe (una acción guarda antes) y recarga la aplicación con ellos. Elegir la opción ya elegida la quita (vuelve a la del navegador).
const choose = async (label, search, option) => {
  await page.getByRole('combobox', { name: label, exact: true }).click();
  await page.getByPlaceholder(/Search…|Buscar…/).fill(search);
  await page.getByRole('option', { name: option }).first().click();
  await page.locator('[data-save-state="pending"]').waitFor();
};

try {
  await signIn(page, base);

  await step('My settings switches the app to Spanish with the Spanish region', async () => {
    await page.goto(env + '/my-settings');
    await page.getByRole('heading', { name: 'My settings', level: 1 }).waitFor();
    await page.waitForTimeout(700);
    await choose('Language', 'Españ', /Español/);
    await choose('Region', 'es-ES', /España/);
    await page.waitForFunction(() => /1\.234\.567,89/.test(document.querySelector('#field-Example')?.value ?? ''));
    await page.locator('[data-page-action="Apply"]').click();
    // «Apply» recarga la aplicación desde el inicio, ya en español.
    await page.waitForFunction(() => document.documentElement.lang === 'es', null, { timeout: 15000 });
    await page.goto(env + '/my-settings');
    await page.getByRole('heading', { name: 'Mi configuración', level: 1 }).waitFor({ timeout: 15000 });
    const saved = psql(`select coalesce("Language", '') || '|' || coalesce("Region", '') from dotfoundry_security."user" where "Email" = '${admin.email}'`);
    if (saved !== 'es|es-ES') throw new Error('saved ' + saved);
    if (await page.locator('html').getAttribute('lang') !== 'es') throw new Error('html lang');
  });

  await step('lists show translated captions and Spanish formats under the same English address', async () => {
    await page.goto(env + '/customers');
    await page.getByRole('heading', { name: 'Clientes' }).waitFor();
    if (!new URL(page.url()).pathname.endsWith('/customers')) throw new Error('address changed: ' + page.url());
    await page.getByRole('columnheader', { name: /Límite de crédito/ }).waitFor();
    // Un importe con separador de miles español en la columna del límite.
    await page.getByText(/^\d{1,3}(\.\d{3})+,\d{2}$/).first().waitFor();
    // Textos de Blueprint (paginación) y de la barra de acciones.
    await page.getByRole('button', { name: 'Nuevo' }).first().waitFor();
    await shot('i18n-customers-es');
  });

  await step('the account menu and the command palette are in Spanish', async () => {
    await page.getByRole('button', { name: 'Cuenta' }).click();
    await page.getByRole('menuitem', { name: 'Cerrar sesión' }).waitFor();
    await page.getByRole('menuitem', { name: 'Mi configuración' }).waitFor();
    await page.keyboard.press('Escape');
  });

  await step('a validation message from an extension comes in Spanish and is not saved', async () => {
    await page.goto(env + '/customers/C001');
    const limit = page.getByLabel('Límite de crédito', { exact: true });
    await limit.waitFor();
    await page.waitForTimeout(700);
    // Como en smoke.mjs: el campo de importe necesita pulsaciones reales (su JS limpia lo tecleado).
    const type = async (text) => { await limit.click(); await page.waitForTimeout(200); await limit.press('Control+A'); await limit.pressSequentially(text, { delay: 40 }); await page.waitForTimeout(800); await limit.press('Tab'); await page.waitForTimeout(400); };
    await type('-5');
    await page.getByText('El límite de crédito no puede ser negativo.').first().waitFor();
    await shot('i18n-validation-es');
    // Con la coma decimal de la región: 2500,5 se lee como 2.500,50.
    await type('2500,5');
    await page.getByText('El límite de crédito no puede ser negativo.').waitFor({ state: 'detached' });
    // Recargar escribe antes lo pendiente.
    await page.locator('[data-card]').getByRole('button', { name: 'Volver a cargar', exact: true }).click();
    await page.locator('[data-save-state="saved"]').first().waitFor();
    const saved = execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -qAt -c "select credit_limit from acme_customers.customer where company_name = 'Main' and no = 'C001'"`, { encoding: 'utf8' }).trim();
    if (Number(saved) !== 2500.5) throw new Error('saved ' + saved);
    await type('2500');
    await page.locator('[data-card]').getByRole('button', { name: 'Volver a cargar', exact: true }).click();
    await page.locator('[data-save-state="saved"]').first().waitFor();
    await page.waitForTimeout(800);
  });

  await step('choosing the browser default goes back to English', async () => {
    await page.goto(env + '/my-settings');
    await page.getByRole('heading', { name: 'Mi configuración', level: 1 }).waitFor();
    await page.waitForTimeout(700);
    await choose('Idioma', 'Españ', /Español/);
    await choose('Región', 'es-ES', /España/);
    await page.locator('[data-page-action="Apply"]').click();
    await page.waitForFunction(() => document.documentElement.lang === 'en', null, { timeout: 15000 });
    const saved = psql(`select coalesce("Language", '') || '|' || coalesce("Region", '') from dotfoundry_security."user" where "Email" = '${admin.email}'`);
    if (saved !== '|') throw new Error('saved ' + saved);
  });
} finally {
  reset();
}

console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console errors');
console.log(failed ? `i18n: ${failed} failed` : 'i18n: all good');
await browser.close();
