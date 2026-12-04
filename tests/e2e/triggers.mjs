// Diálogos a mitad de código y triggers de página (03/12/2026) sobre el CRM de ejemplo (node install-samples.mjs antes):
// una oportunidad nueva nace con el comercial y el cierre a un mes (OnNewRecord); el «…» del título propone uno en un menú
// (AssistEdit + StrMenu); salir sin importe pregunta y «No» se queda en la ficha (OnQueryClosePage); «Move to stage» elige la
// etapa en un menú; la vista compacta es estado de la página (esconde «Open Activities» y cambia la acción); «My
// Opportunities» abre filtrada por quien la abre (filtro oculto) y por abiertas (filtro que se ve); «Mark as won» sin importe
// pregunta: «No» no cierra y «Yes» sí. Capturas triggers-*.png. Crea una oportunidad (título «Trigger walk…») y la borra al
// terminar. Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const cleanup = () => psql(`delete from northwind_crm.opportunity where title like 'Trigger walk%' or (account_no = 'NW-1010' and title like '%– %' and owner not in ('Ana', 'Luis'))`);
cleanup();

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
const question = () => page.locator('[data-question]');
const asked = () => page.locator('[role="dialog"], [role="alertdialog"]').filter({ has: question() });
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
// Las acciones sin Promoted van en el menú «Actions» de la barra.
const run = async (name) => { await page.locator('[data-page-action-menu="Process"]').first().click(); await action(name).click(); };
const row = () => psql(`select no, owner, expected_close - current_date, stage, closed, title from northwind_crm.opportunity where title like 'Trigger walk%' or (account_no = 'NW-1010' and owner not in ('Ana', 'Luis'))`).split('|');
let no = '';

await step('a new opportunity gets the owner and the expected close from OnNewRecord', async () => {
  await page.goto(base + '/opportunities/new');
  await card().locator('#field-Title').waitFor();
  const owner = await card().locator('#field-Owner').inputValue().catch(async () => (await card().locator('#field-Owner').innerText()).trim());
  expect(owner !== '', 'no owner on the new opportunity');
  expect((await card().locator('#field-ExpectedClose').inputValue()) !== '', 'no expected close on the new opportunity');
  await card().getByRole('combobox', { name: 'Account No.' }).click();
  await page.getByRole('option', { name: /NW-1010/ }).first().click();
  await card().locator('#field-Title').fill('Trigger walk');
  await card().locator('#field-Title').press('Tab');
  await until(() => row().length > 1);
  const [n, dbOwner, days] = row();
  no = n;
  expect(dbOwner === owner, `owner ${dbOwner} instead of ${owner}`);
  expect(days === '30', `expected close in ${days} days`);
  await shot('triggers-new');
});

await step('the … button proposes a title in a menu', async () => {
  await page.locator('[data-assist-edit="Title"]').click();
  await question().waitFor();
  await question().locator('[data-option="1"]').click();
  await shot('triggers-assist-edit');
  await page.locator('[data-question-ok]').click();
  await question().waitFor({ state: 'detached' });
  // El valor queda pendiente como si se hubiera escrito: se guarda al salir del campo o de la ficha.
  await until(async () => (await card().locator('#field-Title').inputValue()).startsWith('Renewal'));
});

await step('leaving without an amount asks, and No stays on the card', async () => {
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await asked().getByText('This opportunity has no amount').waitFor();
  await shot('triggers-query-close');
  await page.locator('[data-question-no]').click();
  await question().waitFor({ state: 'detached' });
  await card().locator('#field-Title').waitFor();
  expect(page.url().includes('/opportunities/'), 'left the card after No: ' + page.url());
  await until(() => row()[5]?.startsWith('Renewal'));
});

await step('Move to stage asks for the stage in a menu', async () => {
  await run('MoveToStage');
  await asked().getByText('Choose the new stage').waitFor();
  await question().locator('[data-option="2"]').click();
  await page.locator('[data-question-ok]').click();
  await question().waitFor({ state: 'detached' });
  await until(() => row()[3] === '2');
});

await step('the compact view is page state: it hides Open Activities and swaps the action', async () => {
  await card().getByText('Open Activities', { exact: true }).waitFor();
  await run('CompactView');
  await until(async () => (await card().getByText('Open Activities', { exact: true }).count()) === 0);
  await shot('triggers-compact');
  await page.locator('[data-page-action-menu="Process"]').first().click();
  await action('FullView').waitFor();
  expect(await action('CompactView').count() === 0, 'Compact view still shown');
  await action('FullView').click();
  await card().getByText('Open Activities', { exact: true }).waitFor();
});

await step('My Opportunities opens filtered by the user and by open ones', async () => {
  await page.goto(base + '/my-opportunities');
  await page.getByRole('heading', { name: 'My Opportunities', level: 1 }).waitFor();
  await page.locator('tbody tr').filter({ hasText: no }).first().waitFor();
  const rows = await page.locator('tbody tr').allInnerTexts();
  expect(!rows.some(r => r.includes('NW-1010-001')), 'an opportunity of another owner is shown');
  await shot('triggers-my-opportunities');
});

await step('Mark as won without amount asks: No keeps it open, Yes closes it', async () => {
  await page.goto(base + '/opportunities/' + no);
  await card().locator('#field-Title').waitFor();
  await action('MarkWon').click();
  await asked().getByText('Mark it as won anyway?').waitFor();
  await shot('triggers-confirm');
  await page.locator('[data-question-no]').click();
  await question().waitFor({ state: 'detached' });
  await page.waitForTimeout(500);
  expect(row()[4] === 'f', 'closed after No');
  await action('MarkWon').click();
  await asked().getByText('Mark it as won anyway?').waitFor();
  await page.locator('[data-question-yes]').click();
  await until(() => row()[4] === 't');
});

await step('a closed opportunity leaves without asking', async () => {
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await until(async () => !page.url().includes('/opportunities/' + no));
  expect(await question().count() === 0, 'asked when leaving a closed opportunity');
});

cleanup();
await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { failed++; console.log('errors:\n' + relevant.join('\n')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
