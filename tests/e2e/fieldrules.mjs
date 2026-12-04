// Propiedades de campo de la tabla (12/11/2026): en la ficha del cliente, el nombre lleva la longitud de su [MaxLength]
// en el control (no deja escribir de más); si un texto largo llega igualmente al servidor, el error de la regla sale junto al
// campo y no se guarda; el límite de crédito se redondea a los decimales de [DecimalPlaces(2, 2)] al escribirse.
// Crea y borra su propio cliente; capturas fieldrules-*.png en claro y oscuro.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const no = 'FR' + String(Date.now() % 100000).padStart(5, '0');
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const tooLong = 'x'.repeat(101);
const message = 'The length of the string is 101, but it must be less than or equal to 100 characters.';
let failed = 0;

const browser = await chromium.launch();
for (const dark of [false, true]) {
  const mode = dark ? 'dark' : 'light';
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  page.setDefaultTimeout(8000);
  const errors = [];
  page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  page.on('pageerror', e => errors.push('pageerror: ' + e.message));
  page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
  const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
  const step = async (name, fn) => { try { await fn(); console.log('ok  ', mode, name); } catch (e) { failed++; console.log('FAIL', mode, name, e.message.split('\n')[0]); await shot(`fail-${mode}-` + name.replace(/\W+/g, '_')); } };
  await signIn(page, base);
  const card = () => page.locator('[data-card]').first();

  await step('the name input carries the max length of the table', async () => {
    if (!dark) {
      await page.goto(base + '/customers');
      await page.getByRole('heading', { name: 'Customers' }).waitFor();
      await page.getByRole('button', { name: 'New' }).click();
      await card().locator('#field-No').fill(no);
      await card().locator('#field-No').press('Tab');
      await page.getByText('Row created.').waitFor();
    } else {
      await page.goto(`${base}/customers/${no}`);
    }
    await card().locator('#field-Name').waitFor();
    expect(await card().locator('#field-Name').getAttribute('maxlength') === '100', 'the input has no maxlength=100');
    expect(await card().locator('#field-Email').getAttribute('maxlength') === '80', 'the e-mail input has no maxlength=80');
  });

  await step('a text longer than its MaxLength is rejected next to the field', async () => {
    const name = card().locator('#field-Name');
    // Como si el navegador no limitara (un cliente antiguo, un pegado por script): la regla la aplica el servidor.
    await name.evaluate(e => e.removeAttribute('maxlength'));
    await name.fill(tooLong);
    await name.press('Tab');
    await card().getByText(message).waitFor();
    await shot(`fieldrules-maxlength-${mode}`);
    await name.fill('Reglas S.L.');
    await name.press('Tab');
    await card().getByText(message).waitFor({ state: 'detached' });
  });

  if (!dark) {
    await step('decimals are rounded to the DecimalPlaces of the table when written', async () => {
      // El campo de importe necesita pulsaciones reales (su JS limpia lo tecleado), como en smoke.mjs.
      const credit = card().locator('#field-CreditLimit');
      await credit.click(); await page.waitForTimeout(200); await credit.press('Control+A');
      await credit.pressSequentially('1234.567', { delay: 40 }); await page.waitForTimeout(800);
      await credit.press('Tab'); await page.waitForTimeout(400);
      await page.getByRole('button', { name: 'Back' }).click();
      await page.getByRole('heading', { name: 'Customers' }).waitFor();
      const saved = psql(`select name || '|' || credit_limit from acme_customers.customer where no = '${no}'`);
      expect(saved === 'Reglas S.L.|1234.57', 'saved ' + saved);
    });
  }

  if (errors.length) { failed++; console.log('FAIL', mode, 'browser errors:\n  ' + errors.join('\n  ')); }
  await page.close();
}
psql(`delete from acme_customers.customer where no = '${no}'`);
await browser.close();
if (failed) { console.log(`${failed} step(s) failed`); process.exit(1); }
console.log('all steps passed');
