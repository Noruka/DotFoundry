// Consultas declarativas (03/12/2026, punto 3.5 del repaso): con las muestras instaladas (install-samples.mjs), la lista
// «Customer Sales» de Acme suma las facturas de cada cliente por año en una consulta. Se filtra por año en la dirección, se
// ordena por importe, no ofrece New, Edit list ni Delete, una fila lleva a las facturas del cliente (drill-down) y el
// gráfico «Sales by year» del Role Center del gestor de ventas sale sobre la consulta. Crea y borra sus propios clientes y
// facturas; capturas queries-*.png en claro y oscuro.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const stamp = String(Date.now() % 100000).padStart(5, '0');
const big = 'QA' + stamp, small = 'QB' + stamp;
let failed = 0;

for (const [no, name] of [[big, 'Query Big'], [small, 'Query Small']])
  psql(`insert into acme_customers.customer (no, name, company_name, system_id, system_created_at, system_modified_at) values ('${no}', '${name}', 'Main', gen_random_uuid(), now(), now())`);
let n = 0;
for (const [customer, date, amount] of [[big, '2031-03-01', 900000], [big, '2031-06-01', 100000], [small, '2031-02-01', 500], [big, '2030-01-01', 7]])
  psql(`insert into acme_customers.sales_invoice (no, customer_no, posting_date, amount, open, company_name, system_id, system_created_at, system_modified_at) values ('Q${stamp}-${++n}', '${customer}', '${date}', ${amount}, true, 'Main', gen_random_uuid(), now(), now())`);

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
  // Las filas de datos (las que tienen casilla): la de «filtros activos» también es una fila del cuerpo.
  const rows = () => page.locator('tbody tr').filter({ has: page.getByRole('checkbox') });
  const shot = (name) => page.screenshot({ path: `${out}/${name}.png`, fullPage: true });
  const step = async (name, fn) => { try { await fn(); console.log('ok  ', mode, name); } catch (e) { failed++; console.log('FAIL', mode, name, e.message.split('\n')[0]); await shot(`fail-${mode}-` + name.replace(/\W+/g, '_')); } };
  await signIn(page, base);

  await step('the query list adds up per customer and year, read-only', async () => {
    await page.goto(`${base}/customer-sales?Year=2031`);
    await page.getByRole('heading', { name: 'Customer Sales' }).waitFor();
    const row = rows().filter({ hasText: big });
    await row.getByText('Query Big').waitFor();
    const text = await row.innerText();
    expect(/1[,.]?000[,.]?000/.test(text) && text.includes('2031'), 'big total: ' + text);
    expect(await rows().filter({ hasText: '2030' }).count() === 0, 'the year filter let 2030 through');
    for (const name of ['New', 'Delete'])
      expect(await page.getByRole('button', { name, exact: true }).count() === 0, `${name} is offered`);
    expect(await page.getByRole('button', { name: 'Edit list' }).count() === 0, 'Edit list is offered');
    await page.waitForTimeout(300);
    await shot(`queries-list-${mode}`);
  });

  await step('sorting by amount puts the biggest first', async () => {
    await page.goto(`${base}/customer-sales?Year=2031&CustomerNo=${big}|${small}`);
    await rows().filter({ hasText: small }).getByText('Query Small').waitFor();
    await page.getByRole('columnheader', { name: 'Amount' }).click();
    await page.waitForTimeout(600);
    const ascending = await rows().allInnerTexts();
    await page.getByRole('columnheader', { name: 'Amount' }).click();
    await page.waitForTimeout(600);
    const descending = await rows().allInnerTexts();
    expect(ascending[0].includes(small) && descending[0].includes(big), 'sorted rows: ' + ascending.join(' / ') + ' then ' + descending.join(' / '));
  });

  await step('a row drills down to the customer invoices', async () => {
    await page.goto(`${base}/customer-sales?Year=2031&CustomerNo=${big}`);
    const row = rows().filter({ hasText: big });
    await row.getByRole('button').first().click();
    await page.getByRole('heading', { name: 'Sales Invoices' }).waitFor();
    expect(page.url().includes(`CustomerNo=${big}`), 'url ' + page.url());
    await rows().filter({ hasText: `Q${stamp}-1` }).first().waitFor();
    expect(await rows().filter({ hasText: `Q${stamp}-3` }).count() === 0, 'another customer passed the drill-down');
    await shot(`queries-drilldown-${mode}`);
  });

  await step('the Sales Manager role center charts the query', async () => {
    await page.goto(`${base}/`);
    await page.locator('[data-role-center]').waitFor();
    await page.getByRole('button', { name: 'Choose my profile' }).click();
    await page.getByRole('menuitem', { name: /Sales Manager/ }).click();
    await page.getByRole('heading', { level: 1, name: 'Sales Manager' }).waitFor();
    await page.locator('[data-widget="Acme.Customers.SalesByYearChart"]').waitFor();
    await page.waitForTimeout(2000);
    await page.screenshot({ path: `${out}/queries-rolecenter-${mode}.png` });
    await page.getByRole('button', { name: 'Choose my profile' }).click();
    await page.getByRole('menuitem', { name: /Use the default profile/ }).click();
  });

  const unexpected = errors.filter(e => !e.includes('favicon'));
  if (unexpected.length) { failed++; console.log('FAIL', mode, 'errors', unexpected.slice(0, 5)); }
  await page.close();
}
await browser.close();
psql(`delete from acme_customers.sales_invoice where no like 'Q${stamp}-%'`);
psql(`delete from acme_customers.customer where no in ('${big}', '${small}')`);
if (failed) { console.log(`${failed} failed`); process.exit(1); }
console.log('all passed');
