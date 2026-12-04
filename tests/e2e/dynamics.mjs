// Recorrido de las páginas dinámicas sobre el CRM de ejemplo (DotFoundry:SampleExtensions=true): la variable de página «Days to
// Close» calculada por fila en la lista de oportunidades, la ficha de una oportunidad abierta (variable «Open Activities»,
// «Closed On» oculto, «Mark as won» habilitado) y la de una cerrada (aviso de solo lectura, campos bloqueados, «Closed On»
// visible y «Mark as won» apagado). Crea con psql una oportunidad cerrada (NW-1010-DYN) en la base del entorno por defecto
// y la borra al terminar. Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h ${process.env.PGHOST ?? '/tmp'} -U postgres -d dotfoundry_env_default_production -v ON_ERROR_STOP=1 -c "${sql}"`, { stdio: 'pipe' });
psql("delete from northwind_crm.opportunity where no = 'NW-1010-DYN'");
psql("insert into northwind_crm.opportunity (company_name, no, title, account_no, stage, amount, probability, weighted_amount, expected_close, closed, closed_on, owner, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) "
  + "values ('Main', 'NW-1010-DYN', 'Closed deal', 'NW-1010', 5, 1000, 100, 1000, current_date - 3, true, current_date - 1, 'Ana', gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid())");

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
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

await step('the list shows a page variable calculated per row', async () => {
  await page.goto(base + '/opportunities');
  await page.getByRole('heading', { name: 'Opportunities', exact: true }).waitFor();
  await page.getByRole('columnheader', { name: 'Days to Close' }).waitFor();
  const row = page.locator('tbody tr').filter({ hasText: 'NW-1010-001' });
  await row.waitFor();
  const headers = await page.locator('thead th').allInnerTexts();
  const index = headers.findIndex(h => h.trim() === 'Days to Close');
  const value = (await row.locator('td').nth(index).innerText()).trim();
  if (!/^-?\d+$/.test(value)) throw new Error('days to close: ' + JSON.stringify(value));
  // Una cerrada no tiene días hasta el cierre.
  const closed = page.locator('tbody tr').filter({ hasText: 'NW-1010-DYN' });
  if ((await closed.locator('td').nth(index).innerText()).trim() !== '') throw new Error('closed opportunity has days to close');
  await shot('dynamics-list');
});

await step('an open opportunity: variable from another table, hidden field, enabled action', async () => {
  await page.goto(base + '/opportunities/NW-1010-001');
  await card().getByRole('heading', { name: 'NW-1010-001' }).waitFor();
  const activities = card().getByLabel('Open Activities');
  await activities.waitFor();
  if (!/^\d+$/.test(await activities.inputValue())) throw new Error('open activities: ' + await activities.inputValue());
  if (await card().getByText('Closed On', { exact: true }).count()) throw new Error('Closed On is visible on an open opportunity');
  if (await page.locator('[data-read-only]').count()) throw new Error('an open opportunity is read-only');
  if (await page.locator('[data-page-action="MarkWon"]').isDisabled()) throw new Error('Mark as won is disabled');
});

await step('a closed opportunity is read-only and cannot be won again', async () => {
  await page.goto(base + '/opportunities/NW-1010-DYN');
  await card().getByRole('heading', { name: 'NW-1010-DYN' }).waitFor();
  await page.locator('[data-read-only]').getByText('This opportunity is closed').waitFor();
  await card().getByText('Closed On', { exact: true }).first().waitFor();
  if (!await page.locator('#field-Title').isDisabled()) throw new Error('the title can still be edited');
  if (!await page.locator('[data-page-action="MarkWon"]').isDisabled()) throw new Error('Mark as won is enabled on a closed opportunity');
  await page.waitForTimeout(300);
  await shot('dynamics-closed-card');
});

psql("delete from northwind_crm.opportunity where no = 'NW-1010-DYN'");
if (errors.length) { failed++; console.log('errors:\n  ' + [...new Set(errors)].join('\n  ')); }
await browser.close();
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
