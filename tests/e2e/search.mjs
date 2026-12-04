// La lupa de las listas, el drill-down de los calculados y el lookup con la lista completa (03/12/2026, puntos 4.1–4.3 del
// repaso), sobre Acme (node install-samples.mjs antes). Siembra con psql los clientes SRCH1…SRCH3 y facturas de SRCH1:
// - la lupa de *Customers* busca «Lupa» y deja dos filas con su recuento y «Filtered», «4321» encuentra el límite de crédito,
//   la búsqueda sigue al volver de la ficha y Escape la quita;
// - el saldo de SRCH1 en la lista es un enlace que abre *Sales Invoices* filtrada por el cliente (atrás vuelve) y en la
//   ficha el número de facturas también;
// - en una factura nueva, «Select from full list» abre la lista de clientes en un diálogo, la lupa busca SRCH3, se marca y
//   «OK» la pone en el campo, que se guarda al salir.
// Capturas search-*.png en claro y oscuro. Borra lo que crea. Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const cleanup = () => {
  psql("delete from acme_customers.sales_invoice where no like 'SRCH-%' or customer_no like 'SRCH%'");
  psql("delete from acme_customers.customer where no like 'SRCH%'");
};
cleanup();
const who = "'00000000-0000-0000-0000-00000000dead'";
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values "
  + [['SRCH1', 'Lupa Uno', 4321], ['SRCH2', 'Lupa Dos', 100], ['SRCH3', 'Elegido Tres', 100]]
    .map(([no, name, limit]) => `('Main', '${no}', '${name}', ${limit}, false, 0, gen_random_uuid(), now(), ${who}, now(), ${who})`).join(','));
psql("insert into acme_customers.sales_invoice (no, customer_no, posting_date, amount, open, company_name, system_id, system_created_at, system_modified_at) values "
  + "('SRCH-1', 'SRCH1', current_date, 300, true, 'Main', gen_random_uuid(), now(), now()), ('SRCH-2', 'SRCH1', current_date, 200, false, 'Main', gen_random_uuid(), now(), now())");

const browser = await chromium.launch();
const errors = [];
let failed = 0;
const open = async (dark) => {
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
  page.setDefaultTimeout(10000);
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  page.on('pageerror', e => errors.push('pageerror: ' + e.message));
  page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
  await signIn(page, base);
  return page;
};
let page = await open(false);
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const rows = () => page.locator('[data-list] tbody tr');
const shown = async () => (await rows().allInnerTexts()).filter(t => /SRCH\d/.test(t)).map(t => t.match(/SRCH\d/)[0]);
const search = async (text) => {
  if (!(await page.locator('[data-search]').count())) await page.locator('[data-toggle="search"]').click();
  // Con el host recién arrancado, lo escrito justo al abrir el cuadro se puede perder: se vuelve a escribir hasta que la
  // lista lo marca como filtrada.
  const filtered = page.getByText('Filtered', { exact: true });
  for (let i = 0; i < 5; i++) {
    await page.locator('[data-search]').fill('');
    await page.locator('[data-search]').fill(text);
    try { await filtered.waitFor({ timeout: 2000 }); return; } catch { }
  }
  throw new Error('the search did not filter');
};

await step('the search box filters the list as you type, with count and Filtered', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers', level: 1 }).waitFor();
  await search('lupa');
  await until(async () => JSON.stringify(await shown()) === '["SRCH1","SRCH2"]' && (await rows().count()) === 2);
  await page.getByText('2 rows', { exact: true }).waitFor();
  await page.getByText('Filtered', { exact: true }).waitFor();
  await shot('search-list');
  await search('4321');
  await until(async () => JSON.stringify(await shown()) === '["SRCH1"]');
});

await step('the search is kept when coming back from a card, and Escape clears it', async () => {
  await rows().filter({ hasText: 'SRCH1' }).first().click();
  await page.locator('[data-card]').first().waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.locator('[data-search]').waitFor();
  expect(await page.locator('[data-search]').inputValue() === '4321', 'the search was not kept');
  await until(async () => (await rows().count()) === 1);
  await page.locator('[data-search]').press('Escape');
  await page.locator('[data-toggle="search"]').waitFor();
  await until(async () => (await rows().count()) > 3);
});

await step('a calculated field opens the rows behind it (drill-down)', async () => {
  await search('SRCH1');
  await until(async () => (await rows().count()) === 1);
  const balance = rows().first().locator('[data-drill-down="Balance"]');
  await balance.waitFor();
  await shot('search-drilldown-link');
  await balance.click();
  await page.getByRole('heading', { name: 'Sales Invoices', level: 1 }).waitFor();
  expect(decodeURIComponent(page.url()).includes('CustomerNo=SRCH1'), 'no filter in the address: ' + page.url());
  await until(async () => (await page.locator('[data-list] tbody tr').filter({ hasText: 'SRCH-' }).count()) === 2);
  await shot('search-drilldown-invoices');
  await page.goBack();
  await page.getByRole('heading', { name: 'Customers', level: 1 }).waitFor();
  // En la ficha, el número de facturas también.
  await page.goto(base + '/customers/SRCH1');
  await page.locator('[data-card]').getByText('Statistics', { exact: true }).click();   // el grupo empieza plegado
  await page.locator('[data-card] [data-drill-down="InvoiceCount"]').first().click();
  await page.getByRole('heading', { name: 'Sales Invoices', level: 1 }).waitFor();
});

await step('Select from full list picks a customer in a dialog', async () => {
  await page.goto(base + '/sales-invoices/new');
  await page.locator('[data-card]').first().waitFor();
  await page.locator('#field-No').fill('SRCH-9');
  await page.locator('[data-full-list="CustomerNo"]').click();
  const dialog = page.locator('[data-lookup-dialog]');
  await dialog.waitFor();
  await dialog.locator('[data-toggle="search"]').click();
  await dialog.locator('[data-search]').fill('Elegido');
  await until(async () => (await dialog.locator('tbody tr').count()) === 1);
  await dialog.locator('tbody tr').first().click();
  await shot('search-lookup-dialog');
  await page.locator('[data-lookup-ok]').click();
  await dialog.waitFor({ state: 'detached' });
  await page.getByRole('combobox', { name: 'Customer No.' }).getByText('SRCH3').waitFor();
  await shot('search-lookup-picked');
  // Entra como lo elegido en el desplegable: se guarda al salir.
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await until(() => psql("select customer_no from acme_customers.sales_invoice where no = 'SRCH-9'") === 'SRCH3');
});

await page.close();
page = await open(true);
await step('dark mode: search, drill-down link and lookup dialog', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers', level: 1 }).waitFor();
  await search('SRCH1');
  await until(async () => (await rows().count()) === 1);
  await shot('search-list-dark');
  await page.goto(base + '/sales-invoices/new');
  await page.locator('[data-full-list="CustomerNo"]').click();
  await page.locator('[data-lookup-dialog] tbody tr').first().waitFor();
  await shot('search-lookup-dialog-dark');
  await page.locator('[data-lookup-cancel]').click();
});

cleanup();
await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { failed++; console.log('errors:\n' + relevant.join('\n')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
