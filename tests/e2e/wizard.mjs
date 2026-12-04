// Asistentes (03/12/2026) sobre el CRM de ejemplo (node install-samples.mjs antes): «Set up CRM» abre con los valores de
// la configuración (OnOpenAsync), avanza con Next, el paso del correo solo aparece al marcar «Send email from the CRM»
// (When), Back vuelve, salir con cambios pregunta y «Save setup» escribe la configuración y abre su página. Capturas
// wizard-*.png. Deja la configuración como estaba. Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const before = psql(`select default_close_months || '|' || coalesce(email_account, '') from northwind_crm.crm_setup where company_name = 'Main'`);
const restore = () => { const [months, email] = before.split('|'); psql(`update northwind_crm.crm_setup set default_close_months = ${months || 1}, email_account = ${email ? `'${email}'` : 'null'} where company_name = 'Main'`); };

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const wizard = () => page.locator('[data-wizard]');
const button = (name) => page.locator(`[data-wizard-action="${name}"]`);
const current = () => page.locator('[data-wizard-step]').first().getAttribute('data-wizard-step');
const steps = () => wizard().locator('ol[aria-label="Progress"] > li').count();

await step('the wizard opens on its first step with three steps', async () => {
  await page.goto(base + '/set-up-crm');
  await button('next').waitFor();
  expect(await current() === 'Welcome', `first step ${await current()}`);
  expect(await steps() === 3, `${await steps()} steps instead of 3 (Email hidden)`);
  await shot('wizard-welcome');
});

await step('Next shows the numbering with the current setup', async () => {
  await button('next').click();
  await until(async () => await current() === 'Numbering');
  expect((await wizard().innerText()).includes('NW-ACC'), 'the account series of the setup is not shown');
  await shot('wizard-numbering');
});

await step('marking Send email adds the Email step, and Back goes back', async () => {
  await button('next').click();
  await until(async () => await current() === 'Opportunities');
  const months = wizard().locator('#field-DefaultCloseMonths input, input#field-DefaultCloseMonths').first();
  await months.fill('3');
  await months.press('Tab');
  await wizard().getByRole('switch').or(wizard().getByRole('checkbox')).first().click();
  await until(async () => await steps() === 4);
  await button('back').click();
  await until(async () => await current() === 'Numbering');
  await button('next').click();
  await until(async () => await current() === 'Opportunities');
  await button('next').click();
  await until(async () => await current() === 'Email');
  await button('finish').waitFor();
  await shot('wizard-email');
});

await step('leaving with changes asks first', async () => {
  await page.getByRole('link', { name: 'Home' }).first().click();
  const ask = page.getByRole('alertdialog').or(page.getByRole('dialog'));
  await ask.getByText('Leave the wizard?').waitFor();
  await ask.getByRole('button', { name: 'Stay' }).click();
  await until(async () => await current() === 'Email');
});

await step('Save setup writes the setup and opens it', async () => {
  await button('finish').click();
  await page.getByText('The CRM is set up.').waitFor();
  await until(() => page.url().includes('crm-setup'));
  expect(psql(`select default_close_months from northwind_crm.crm_setup where company_name = 'Main'`) === '3', 'the setup was not written');
  await shot('wizard-finished');
});

restore();
if (errors.length) { failed++; console.log('FAIL errors\n' + errors.join('\n')); }
await browser.close();
process.exit(failed ? 1 : 0);
