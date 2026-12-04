import { showFilter } from './filterbox.mjs';
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { execSync } from 'node:child_process';
// Siembra con psql sus 130 clientes S001…S130 (empresa Main del entorno por defecto) y los borra al terminar, para no
// cambiar el número de filas que esperan los demás recorridos.
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -v ON_ERROR_STOP=1 -q -c "${sql}"`, { stdio: 'pipe' });
const cleanup = "delete from acme_customers.customer where company_name = 'Main' and no ~ '^S[0-9]{3}$'";
psql(cleanup);
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) "
  + "select 'Main', 'S' || lpad(n::text, 3, '0'), 'Scroll customer ' || n, 0, false, 0, gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid() from generate_series(1, 130) n");
const base = 'https://localhost:7501';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
await page.goto(base + '/customers-scroll');
await page.getByText('Scroll customer 1', { exact: true }).waitFor();
await page.getByText(/\d+ rows/).first().waitFor(); // 130 filas de scroll más las que dejen los otros recorridos
console.log('rows rendered at start:', await page.locator('tbody tr').count());
await page.screenshot({ path: (process.env.OUT ?? 'out') + '/20-scroll-top.png' });
const container = page.locator('[data-slot], div').filter({ has: page.locator('tbody') }).last();
for (let i = 0; i < 12; i++) { await page.mouse.move(600, 500); await page.mouse.wheel(0, 2500); await page.waitForTimeout(350); }
await page.getByText('Scroll customer 99', { exact: true }).waitFor();
console.log('rows rendered after scroll:', await page.locator('tbody tr').count());
await page.screenshot({ path: (process.env.OUT ?? 'out') + '/21-scroll-bottom.png' });
// Filtro en modo scroll: desde el panel (Blueprint 4.1.0 virtualizado no filtra desde la cabecera; ver ListView).
if (await page.getByRole('columnheader', { name: /Kind/ }).locator('button[aria-label*="ilter"]').count()) errors.push('column filter offered in scroll mode');
if (!await page.locator('[data-filter-pane]').count()) await page.locator('[data-toggle="filters"]').first().click();
await showFilter(page, 'Name');
const name = page.locator('#filter-Name');
await name.fill('Scroll customer 12*'); await name.press('Enter');
await page.getByText('Scroll customer 99', { exact: true }).waitFor({ state: 'detached' });
await page.getByText('Scroll customer 125', { exact: true }).waitFor();
if (!(await page.getByText(/^11 rows$/).count())) errors.push('filtered total is not 11 rows');
console.log('rows after filter:', await page.locator('tbody tr').count());
await page.screenshot({ path: (process.env.OUT ?? 'out') + '/22-scroll-filter.png' });
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
psql(cleanup);
