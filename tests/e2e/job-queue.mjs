// Cola de trabajos (03/12/2026): con Acme y Fabrikam instalados (SAMPLES=acme.customers,fabrikam.vehicles node
// install-samples.mjs), la instalación sembró una entrada recurrente de «Add daily mileage» para la empresa Main. La lista
// la enseña; en su ficha se rellena el parámetro km en la subpágina de parámetros (Edit list), «Run Once Now» la ejecuta en
// segundo plano y su registro sale con Success; «Set On Hold» y «Set Status to Ready» cambian el estado; la dirección
// antigua background-jobs lleva a la lista. Capturas job-queue-*.png en claro y la lista y la ficha también en oscuro.
// Deja la entrada preparada y el parámetro vacío (se puede volver a pasar).
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };

const job = 'fabrikam.vehicles:add-daily-mileage';
const id = psql(`select id from dotfoundry.job_queue_entry where job = '${job}' and company = 'Main' and seeded order by system_created_at limit 1`);
if (!id) { console.log('FAIL no seeded entry for ' + job + ' (install acme.customers and fabrikam.vehicles first)'); process.exit(1); }
const Ready = 0, OnHold = 3;
const status = () => Number(psql(`select status from dotfoundry.job_queue_entry where id = '${id}'`));
const successes = () => Number(psql(`select count(*) from dotfoundry.job_queue_log_entry where entry_id = '${id}' and status = 1`));
psql(`update dotfoundry.job_queue_entry set status = ${Ready}, last_error = null where id = '${id}'`);
psql(`update dotfoundry.job_queue_parameter set value = null where entry_id = '${id}' and name = 'km'`);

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
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const card = () => page.locator('[data-card]').first();

await step('the list shows the entry seeded by the installation', async () => {
  await page.goto(base + '/job-queue-entries');
  await page.getByRole('heading', { name: 'Job Queue Entries', level: 1 }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Add daily mileage' }).first().waitFor();
  await shot('job-queue-list');
});

await step('the old address leads to the job queue', async () => {
  await page.goto(base + '/background-jobs');
  await page.getByRole('heading', { name: 'Job Queue Entries', level: 1 }).waitFor();
  expect(page.url().includes('job-queue-entries'), 'unexpected address ' + page.url());
});

await step('the card shows the schedule and the declared parameter', async () => {
  await page.goto(base + '/job-queue-entries/' + id);
  await card().locator('#field-Cron').waitFor();
  const part = page.locator('[data-part="DotFoundry.Runtime.JobQueue.JobQueueParametersPart"]');
  await part.locator('tbody tr').filter({ hasText: 'km' }).waitFor();
  await shot('job-queue-card');
});

await step('a parameter is filled in the parameters part', async () => {
  const part = page.locator('[data-part="DotFoundry.Runtime.JobQueue.JobQueueParametersPart"]');
  await part.locator('[data-toggle="edit"]').click();
  const row = part.locator('tbody tr').filter({ hasText: 'km' });
  await row.getByRole('button', { name: 'Edit Value', exact: true }).click();
  const input = part.locator('#field-Value');
  await input.fill('25');
  await input.press('Enter');
  await input.waitFor({ state: 'detached' });
  await part.locator('[data-toggle="edit"]').click();   // dejar de editar escribe la fila
  await until(() => psql(`select coalesce(value, '') from dotfoundry.job_queue_parameter where entry_id = '${id}' and name = 'km'`) === '25');
});

await step('Run Once Now runs it in the background and the log shows Success', async () => {
  const before = successes();
  await page.getByRole('button', { name: 'Run Once Now' }).click();
  await until(() => successes() > before);
  await until(() => status() === Ready);
  await page.goto(base + '/job-queue-entries/' + id);
  await card().getByText('Last Run', { exact: true }).waitFor();
  await page.getByRole('button', { name: 'Log Entries' }).first().click();
  await page.getByRole('heading', { name: 'Job Queue Log Entries', level: 1 }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Success' }).first().waitFor();
  await shot('job-queue-log');
});

await step('Set On Hold and Set Status to Ready change the status', async () => {
  await page.goto(base + '/job-queue-entries/' + id);
  await card().locator('#field-Cron').waitFor();
  await page.getByRole('button', { name: 'Set On Hold' }).click();
  await until(() => status() === OnHold);
  await page.getByRole('button', { name: 'Set Status to Ready' }).click();
  await until(() => status() === Ready);
  expect(psql(`select next_run_at is not null from dotfoundry.job_queue_entry where id = '${id}'`) === 't', 'no next run after Set Status to Ready');
});

await step('categories open from Ctrl+K address', async () => {
  await page.goto(base + '/job-queue-categories');
  await page.getByRole('heading', { name: 'Job Queue Categories', level: 1 }).waitFor();
});

await page.close();
page = await open(true);
await step('dark mode: list and card', async () => {
  await page.goto(base + '/job-queue-entries');
  await page.locator('tbody tr').filter({ hasText: 'Add daily mileage' }).first().waitFor();
  await shot('job-queue-list-dark');
  await page.goto(base + '/job-queue-entries/' + id);
  await card().locator('#field-Cron').waitFor();
  await shot('job-queue-card-dark');
});

psql(`update dotfoundry.job_queue_parameter set value = null where entry_id = '${id}' and name = 'km'`);
await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { failed++; console.log('errors:\n' + relevant.join('\n')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
