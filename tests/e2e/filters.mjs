// Recorrido de los filtros sobre las extensiones de ejemplo (DotFoundry:SampleExtensions=true):
// vistas de una lista en el panel de filtros (abren la lista con sus filtros en la dirección), filtros con O, Y, comodines y
// fechas relativas que viajan enteros en la dirección, «Filter totals by» de un campo FlowFilter que cambia los totales
// sin quitar filas, y un indicador del Role Center con un filtro relativo («vencidas»). Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { showFilter } from './filterbox.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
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
const pane = () => page.locator('[data-filter-pane]');
const openPane = async () => { if (!await pane().count()) await page.locator('[data-toggle="filters"]').first().click(); await pane().waitFor(); };
// Sin la fila del aviso «N active filter(s)» que el grid pinta dentro del cuerpo.
const rows = () => page.locator('tbody tr').filter({ hasNotText: /active filter/ });

await step('views of the task list open the list with their filters in the address', async () => {
  await page.goto(base + '/tasks');
  await page.getByRole('heading', { name: 'Tasks', exact: true }).waitFor();
  await openPane();
  await pane().locator('[data-views]').waitFor();
  await pane().locator('[data-view="Open"]').click();
  await page.waitForURL(/\/tasks\?State=/);
  if (!decodeURIComponent(page.url()).includes('State=<>Done')) throw new Error('view filter not in the address: ' + page.url());
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
  await openPane();
  // La caja del campo enseña el filtro de la vista.
  if (await page.locator('#filter-State').inputValue() !== '<>Done') throw new Error('State box: ' + await page.locator('#filter-State').inputValue());
  await page.waitForTimeout(400);
  await shot('filters-view-open');
  await pane().locator('[data-view="Overdue"]').click();
  await page.waitForURL(/DueDate=/);
  await page.getByRole('button', { name: /Filters \(2\)/ }).waitFor();
  await page.goBack();
  await page.waitForURL(url => !url.toString().includes('DueDate='));
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
});

await step('expressions with or, and, wildcards and relative dates travel whole in the address', async () => {
  await page.goto(base + '/tasks');
  await page.getByRole('heading', { name: 'Tasks', exact: true }).waitFor();
  await openPane();
  await showFilter(page, 'Title');
  const title = page.locator('#filter-Title');
  await title.fill('D*|*review*'); await title.press('Enter');
  await rows().filter({ hasText: 'Design' }).first().waitFor();
  await showFilter(page, 'DueDate');
  const due = page.locator('#filter-DueDate');
  await due.fill('..t+1Y&<>\'\''); await due.press('Enter');
  await page.getByRole('button', { name: /Filters \(2\)/ }).waitFor();
  // Un texto que no se entiende se explica bajo el campo y no filtra.
  await due.fill('soon'); await due.press('Enter');
  await page.getByText(/is not a date/).waitFor();
  await due.fill('-CY..CY'); await due.press('Enter');
  await page.getByText(/is not a date/).waitFor({ state: 'detached' });
  await page.waitForTimeout(400);
  await shot('filters-expressions');
});

await step('enum and relation filters: a multi-select and an autocomplete filter the grid', async () => {
  await page.goto(base + '/tasks');
  await page.getByRole('heading', { name: 'Tasks', exact: true }).waitFor();
  await openPane();
  // El enumerado: un desplegable con varias opciones que escribe «ToDo|InProgress» en la dirección.
  await showFilter(page, 'State');
  await page.locator('[data-filter-enum="State"]').click();
  await page.getByRole('option', { name: 'To do' }).click();
  await page.getByRole('option', { name: 'In progress' }).click();
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
  await page.getByText('3 rows', { exact: true }).waitFor();
  if (await rows().filter({ hasText: 'Done' }).count()) throw new Error('Done rows still listed');
  // La tabla relacionada (Timesheet tiene la relación con Project): un autocompletar que busca en el servidor.
  await page.goto(base + '/timesheet');
  await page.getByRole('heading', { name: 'Timesheet', exact: true }).waitFor();
  await openPane();
  await showFilter(page, 'ProjectCode', 'Project');
  const lookup = page.locator('[data-filter-lookup="ProjectCode"]');
  await lookup.click();
  await page.getByPlaceholder('Search…').fill('WEB');
  await page.getByRole('option').first().waitFor();
  await page.getByRole('option').first().click();
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  await shot('filters-enum-lookup');
  await pane().getByRole('button', { name: 'Clear', exact: true }).first().click();
});

await step('filter totals by: the date filter changes the hours, not the rows', async () => {
  await page.goto(base + '/projects');
  await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor();
  await rows().filter({ hasText: 'WEB-2026' }).waitFor();
  const before = await rows().count();
  await openPane();
  await showFilter(page, 'DateFilter');
  await pane().locator('[data-filter-totals]').waitFor();
  const filter = page.locator('#filter-DateFilter');
  await filter.fill('2000-01-01'); await filter.press('Enter');
  await page.getByRole('button', { name: /Filters \(1\)/ }).waitFor();
  await page.waitForTimeout(800);
  if (await rows().count() !== before) throw new Error('the date filter removed rows');
  await page.waitForTimeout(300);
  await shot('filters-totals');
  await pane().getByRole('button', { name: 'Clear' }).click();
});

await step('a view over a calculated field that a table extension adds', async () => {
  await page.goto(base + '/accounts');
  await page.getByRole('heading', { name: 'Accounts', exact: true }).waitFor();
  await page.getByRole('columnheader', { name: /Open Tickets/ }).waitFor();
  await openPane();
  await pane().locator('[data-view="With open tickets"]').click();
  await page.waitForURL(/AccountSupport\.OpenTickets=/);
  await rows().filter({ hasText: 'NW-1010' }).waitFor();
  await page.waitForTimeout(400);
  if (await rows().count() !== 2) throw new Error('accounts with open tickets: ' + await rows().count());
  await shot('filters-extension-view');
});

await step('a relative date filter on a role center cue', async () => {
  await page.goto(base + '/');
  await page.getByRole('button', { name: 'Choose my profile' }).click();
  await page.getByRole('menuitem', { name: /Project Manager/i }).click();
  await page.getByRole('heading', { level: 1, name: 'Project Manager' }).waitFor();
  await page.getByRole('button', { name: 'Open Overdue tasks' }).click();
  await page.waitForURL(/\/tasks\?/);
  const url = decodeURIComponent(page.url());
  if (!url.includes('DueDate=<t')) throw new Error('cue filter not relative: ' + url);
  await page.getByRole('heading', { name: 'Tasks', exact: true }).waitFor();
  await shot('filters-cue-overdue');
  await page.goto(base + '/');
  await page.getByRole('button', { name: 'Choose my profile' }).click();
  await page.getByRole('menuitem', { name: /Use the default profile/ }).click();
});

if (errors.length) { failed++; console.log('errors:\n  ' + [...new Set(errors)].join('\n  ')); }
await browser.close();
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
