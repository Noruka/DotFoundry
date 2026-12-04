// Enumerados extensibles (punto 2.2 del repaso, 20/11/2026): con Fabrikam instalado (extensions.mjs), el estado del cliente de
// Acme tiene el valor «Fleet review» que añade Fabrikam. Se elige en la ficha (grupo de botones), se guarda como su ordinal
// (50000), se pinta como insignia con su estilo en la lista, filtra por nombre en la dirección y sale en el selector múltiple
// del panel de filtros. Crea y borra sus propios clientes; capturas enums-*.png en claro y oscuro.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
import { showFilter } from './filterbox.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const stamp = String(Date.now() % 100000).padStart(5, '0');
const fleet = 'EN' + stamp, active = 'EA' + stamp;
let failed = 0;

if (psql("select count(*) from information_schema.schemata where schema_name = 'fabrikam_vehicles'") !== '1')
  console.log('warning: Fabrikam does not look installed; run extensions.mjs first');
for (const [no, name] of [[fleet, 'Flota S.L.'], [active, 'Activa S.L.']])
  psql(`insert into acme_customers.customer (no, name, company_name, system_id, system_created_at, system_modified_at, status) values ('${no}', '${name}', 'Main', gen_random_uuid(), now(), now(), 0)`);

const browser = await chromium.launch();
for (const dark of [false, true]) {
  const mode = dark ? 'dark' : 'light';
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  page.setDefaultTimeout(10000);
  const errors = [];
  page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  page.on('pageerror', e => errors.push('pageerror: ' + e.message));
  page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
  const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
  const step = async (name, fn) => { try { await fn(); console.log('ok  ', mode, name); } catch (e) { failed++; console.log('FAIL', mode, name, e.message.split('\n')[0]); await shot(`fail-${mode}-` + name.replace(/\W+/g, '_')); } };
  await signIn(page, base);

  if (!dark) {
    await step('the card offers the value another extension adds and saves its ordinal', async () => {
      await page.goto(`${base}/customers/${fleet}`);
      await page.getByRole('heading', { name: fleet }).waitFor();
      const status = page.locator('#field-Status');
      for (const caption of ['Active', 'On hold', 'Closed', 'Fleet review']) await status.getByRole('radio', { name: caption }).waitFor();
      await status.getByRole('radio', { name: 'Fleet review' }).click();
      await page.waitForTimeout(300);
      await page.getByRole('button', { name: 'Back', exact: true }).click();
      await page.getByRole('heading', { name: 'Customers' }).waitFor();
      const saved = psql(`select status from acme_customers.customer where no = '${fleet}'`);
      expect(saved === '50000', 'saved status ' + saved);
    });
  }

  await step('the list paints it as a badge and filters by its name in the address', async () => {
    await page.goto(`${base}/customers?Status=FleetReview`);
    await page.getByRole('heading', { name: 'Customers' }).waitFor();
    const row = page.locator('tbody tr').filter({ hasText: fleet });
    await row.locator('[data-style="Ambiguous"]').filter({ hasText: 'Fleet review' }).waitFor();
    expect(await page.locator('tbody tr').filter({ hasText: active }).count() === 0, 'the active customer passed the filter');
    await page.waitForTimeout(300);
    await shot(`enums-list-${mode}`);
  });

  await step('the filter pane lists the added value in its multi-select', async () => {
    await page.goto(`${base}/customers`);
    await page.getByRole('heading', { name: 'Customers' }).waitFor();
    if (!await page.locator('[data-filter-pane]').count()) await page.locator('[data-toggle="filters"]').first().click();
    await page.locator('[data-filter-pane]').waitFor();
    await showFilter(page, 'Status');
    await page.locator('[data-filter-enum="Status"]').click();
    await page.getByRole('option', { name: 'Fleet review' }).click();
    await page.keyboard.press('Escape');
    await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
    await page.locator('tbody tr').filter({ hasText: fleet }).waitFor();
    expect(await page.locator('tbody tr').filter({ hasText: active }).count() === 0, 'the active customer passed the filter');
    await page.waitForTimeout(300);
    await shot(`enums-filter-${mode}`);
  });

  if (errors.length) { failed++; console.log('FAIL', mode, 'browser errors:\n  ' + errors.join('\n  ')); }
  await page.close();
}
psql(`delete from acme_customers.customer where no in ('${fleet}', '${active}')`);
await browser.close();
if (failed) { console.log(`${failed} step(s) failed`); process.exit(1); }
