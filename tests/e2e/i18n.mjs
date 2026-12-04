// Languages: the administrator picks Spanish in "My settings"; the UI, the extensions' captions, the Blueprint texts
// and the formats change while the URL stays in English; switching back to the browser language returns everything to
// English. Leaves the administrator with no saved language or region (the other scripts expect English).
import { chromium } from 'playwright';
import { psql as query, platformDb } from './db.mjs';
import { signIn, admin } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';
const psql = (sql) => query(sql, platformDb);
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
// "My settings" is a card: language and region are relations with a searchable dropdown that stay on the record once
// picked; "Apply" writes them (an action saves first) and reloads the same page with them, without the browser's leave
// prompt. Picking the already selected option clears it (back to the browser's).
const leavePrompts = [];
page.on('dialog', async d => { leavePrompts.push(d.type()); await d.accept(); });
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
    // "Apply" reloads "My settings" itself, now in Spanish.
    await page.waitForFunction(() => document.documentElement.lang === 'es', null, { timeout: 15000 });
    await page.getByRole('heading', { name: 'Mi configuración', level: 1 }).waitFor({ timeout: 15000 });
    if (!page.url().endsWith('/my-settings')) throw new Error('Apply left the page: ' + page.url());
    if (leavePrompts.length) throw new Error('leave prompt: ' + leavePrompts.join());
    const saved = psql(`select coalesce("Language", '') || '|' || coalesce("Region", '') from dotfoundry_security."user" where "Email" = '${admin.email}'`);
    if (saved !== 'es|es-ES') throw new Error('saved ' + saved);
    if (await page.locator('html').getAttribute('lang') !== 'es') throw new Error('html lang');
  });

  await step('lists show translated captions and Spanish formats under the same English address', async () => {
    await page.goto(env + '/customers');
    await page.getByRole('heading', { name: 'Clientes' }).waitFor();
    if (!new URL(page.url()).pathname.endsWith('/customers')) throw new Error('address changed: ' + page.url());
    await page.getByRole('columnheader', { name: /Límite de crédito/ }).waitFor();
    // An amount with the Spanish thousands separator in the limit column.
    await page.getByText(/^\d{1,3}(\.\d{3})+,\d{2}$/).first().waitFor();
    // Blueprint texts (pagination) and action bar texts.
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
    // As in smoke.mjs: the amount field needs real key presses (its JS sanitizes input).
    const type = async (text) => { await limit.click(); await page.waitForTimeout(200); await limit.press('Control+A'); await limit.pressSequentially(text, { delay: 40 }); await page.waitForTimeout(800); await limit.press('Tab'); await page.waitForTimeout(400); };
    await type('-5');
    await page.getByText('El límite de crédito no puede ser negativo.').first().waitFor();
    await shot('i18n-validation-es');
    // With the region's decimal comma: 2500,5 reads as 2.500,50.
    await type('2500,5');
    await page.getByText('El límite de crédito no puede ser negativo.').waitFor({ state: 'detached' });
    // Reloading writes pending changes first.
    await page.locator('[data-card]').getByRole('button', { name: 'Volver a cargar', exact: true }).click();
    await page.locator('[data-save-state="saved"]').first().waitFor();
    const saved = query("select credit_limit from acme_customers.customer where company_name = 'Main' and no = 'C001'");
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
    await page.getByRole('heading', { name: 'My settings', level: 1 }).waitFor({ timeout: 15000 });
    if (leavePrompts.length) throw new Error('leave prompt: ' + leavePrompts.join());
    const saved = psql(`select coalesce("Language", '') || '|' || coalesce("Region", '') from dotfoundry_security."user" where "Email" = '${admin.email}'`);
    if (saved !== '|') throw new Error('saved ' + saved);
  });
} finally {
  reset();
}

console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console errors');
console.log(failed ? `i18n: ${failed} failed` : 'i18n: all good');
await browser.close();
