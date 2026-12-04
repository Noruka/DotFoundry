// Recorrido del registro de cambios sobre el CRM de ejemplo (DotFoundry:SampleExtensions=true): en la ficha de la cuenta
// NW-1010 se cambia la ciudad, el FactBox «Change Log» enseña el cambio con el valor anterior y el nuevo, «Show all changes»
// abre «Change Log Entries» filtrada por la cuenta, la ficha de una entrada es de solo lectura y «Open record» vuelve a la
// cuenta, y «Change Log Setup» enseña la retención. Deja la ciudad como estaba (sus entradas quedan: el registro no se
// borra). Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };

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
const card = () => page.locator('[data-card]').first();
const box = () => page.locator('[data-factbox="change-log"]');

const original = psql("select city from northwind_crm.account where no = 'NW-1010'");
const city = 'Changelog ' + String(Date.now() % 100000);

await step('the account card shows the change log FactBox', async () => {
  await page.goto(base + '/accounts/NW-1010');
  await box().waitFor();
  await box().locator('[data-change-log]').waitFor();
});

await step('a changed field appears in the FactBox with its old and new value', async () => {
  const field = card().locator('#field-City');
  await page.waitForTimeout(800);
  await field.click();
  await field.fill(city);
  await field.press('Tab');
  await page.waitForTimeout(400);
  // La ficha escribe al salir de ella; al volver, el FactBox vacía la cola antes de leer.
  await page.getByRole('button', { name: 'Back' }).click();
  await page.getByRole('heading', { name: 'Accounts' }).waitFor();
  expect(psql("select city from northwind_crm.account where no = 'NW-1010'") === city, 'the city was not saved');
  await page.goto(base + '/accounts/NW-1010');
  await box().locator('[data-change-log-entry="city"]').first().waitFor();
  const text = await box().locator('[data-change-log-entry="city"]').first().innerText();
  expect(text.includes(city), 'the entry does not show the new value: ' + text);
  expect(original === '' || text.includes(original), 'the entry does not show the old value: ' + text);
  await shot('changelog-factbox');
});

await step('Show all changes opens the entries of the account', async () => {
  await box().locator('[data-action="change-log-all"]').click();
  await page.getByRole('heading', { name: 'Change Log Entries' }).waitFor();
  expect(/change-log-entries\?/.test(page.url()) && page.url().includes('RecordId='), 'address: ' + page.url());
  await page.getByText(city).first().waitFor();
  await shot('changelog-entries');
});

await step('an entry is read-only and opens its record', async () => {
  await page.getByText(city).first().click();
  await card().locator('#field-NewValue').waitFor();
  await page.getByText('Change log entries cannot be changed.').waitFor();
  expect(!(await card().locator('#field-NewValue').isEditable().catch(() => false)), 'the entry can be edited');
  await page.getByRole('button', { name: 'Open record' }).click();
  await page.waitForURL(/accounts\/NW-1010/);
});

await step('Change Log Setup shows the retention period', async () => {
  await page.goto(base + '/change-log-setup');
  await card().locator('#field-RetentionDays').waitFor();
  expect(await card().locator('#field-RetentionDays').inputValue() !== '', 'no retention period');
  await shot('changelog-setup');
});

psql(`update northwind_crm.account set city = '${original.replace(/'/g, "''")}' where no = 'NW-1010'`);
if (errors.length) { failed++; console.log('FAIL errors\n  ' + errors.join('\n  ')); }
await browser.close();
process.exit(failed ? 1 : 0);
