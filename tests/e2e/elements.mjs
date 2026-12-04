// Recorrido de las páginas compuestas (25/11/2026): la lista de oportunidades del CRM con una fila debajo de la tabla
// (actividades de la oportunidad seleccionada y un resumen lado a lado) y las estadísticas de su cuenta en el panel
// izquierdo; la ficha de cuenta con el grupo Support detrás de General y los tickets delante de los contactos (anclas del
// helpdesk) y el FactBox del contacto elegido en la subpágina de contactos (FromPart). Necesita las muestras instaladas
// (install-samples.mjs) con sus datos de ejemplo: la oportunidad NW-1010-001 con su actividad y el contacto Maria Garcia.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };

await step('list: the row below the table asks for a selected row', async () => {
  await page.goto(base + '/opportunities');
  await page.getByRole('heading', { name: 'Opportunities' }).waitFor();
  const row = page.locator('[data-row="Selected"]');
  await row.waitFor();
  // La fila va después de la tabla.
  const [grid, below] = await Promise.all([page.locator('tbody').first().boundingBox(), row.boundingBox()]);
  if (!grid || !below || below.y < grid.y) throw new Error('the row is not below the table');
  await row.locator('[data-part="Northwind.Crm.OpportunityActivitiesPart"]').getByText('Select a row').waitFor();
});
await step('list: the start panel and the row follow the selected opportunity', async () => {
  const start = page.locator('[data-factbox-area]').first();
  await start.locator('[data-factbox="Northwind.Crm.AccountStatisticsFactBox"]').waitFor();
  await page.locator('tbody tr').filter({ hasText: 'NW-1010-001' }).getByRole('checkbox').click();
  const row = page.locator('[data-row="Selected"]');
  await row.locator('[data-part="Northwind.Crm.OpportunityActivitiesPart"]').getByText('Kick-off with the CIO').waitFor();
  await row.getByText('Summary').waitFor();
  await start.locator('[data-factbox="Northwind.Crm.AccountStatisticsFactBox"]').getByText('Select a row').waitFor({ state: 'detached' });
  // La actividad y el resumen van lado a lado en pantallas grandes.
  const [part, group] = await Promise.all([
    row.locator('[data-part="Northwind.Crm.OpportunityActivitiesPart"]').boundingBox(),
    row.getByText('Summary').boundingBox(),
  ]);
  if (!part || !group || group.x <= part.x + part.width - 1) throw new Error('summary is not beside the activities');
  await page.waitForTimeout(400);
  await shot('elements-list-light');
});
await step('list: the start panel folds and unfolds', async () => {
  await page.locator('[data-toggle="start"]').first().click();
  await page.locator('[data-factbox="Northwind.Crm.AccountStatisticsFactBox"]').waitFor({ state: 'detached' });
  await page.locator('[data-toggle="start"]').first().click();
  await page.locator('[data-factbox="Northwind.Crm.AccountStatisticsFactBox"]').waitFor();
});
await step('card: anchors place Support after General and Tickets before Contacts', async () => {
  await page.goto(base + '/accounts/NW-1010');
  await page.locator('[data-part="Northwind.Crm.AccountContactsPart"]').waitFor();
  const order = await page.locator('[data-part]').evaluateAll(els => els.map(e => e.getAttribute('data-part')));
  const tickets = order.indexOf('Northwind.Helpdesk.AccountTicketsPart'), contacts = order.indexOf('Northwind.Crm.AccountContactsPart');
  if (tickets < 0 || tickets > contacts) throw new Error('tickets are not before contacts: ' + order.join(', '));
  const text = await page.locator('main').innerText();
  const general = text.indexOf('General'), support = text.indexOf('Support'), address = text.indexOf('Address');
  if (!(general >= 0 && support > general && (address < 0 || support < address))) throw new Error('Support is not right after General');
});
await step('card: the contact factbox follows the contact chosen in the part', async () => {
  const box = page.locator('[data-factbox="Northwind.Crm.ContactDetailsFactBox"]');
  await box.getByText('Select a row').waitFor();
  await page.locator('[data-part="Northwind.Crm.AccountContactsPart"] tbody tr').filter({ hasText: 'Maria Garcia' }).getByRole('checkbox').click();
  await box.getByText('Maria Garcia').waitFor();
  await page.waitForTimeout(400);
  await page.screenshot({ path: `${out}/elements-card-light.png`, fullPage: true });
});
await step('dark mode', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(base + '/opportunities');
  await page.locator('tbody tr').filter({ hasText: 'NW-1010-001' }).getByRole('checkbox').click();
  await page.locator('[data-row="Selected"]').getByText('Kick-off with the CIO').waitFor();
  await page.waitForTimeout(600);
  await shot('elements-list-dark');
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: false })));
});

await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { console.log(relevant.join('\n')); failed++; }
console.log(failed ? `${failed} failed` : 'all ok');
process.exit(failed ? 1 : 0);
