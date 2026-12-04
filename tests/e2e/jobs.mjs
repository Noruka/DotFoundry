// Background jobs: platform jobs (create, copy and delete environments, validate packages) show in the admin center's
// "Operations" (/admin/operations), next to the environments, and not in the environment's job queue ("Job Queue
// Entries"), which holds only that environment's extension jobs. Needs environment jobs that already ran: run it after
// environments.mjs.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const rows = () => page.locator('tbody tr');

await signIn(page, base);

await step('platform jobs list environment jobs with the environment they touch', async () => {
  await page.goto(base + '/admin/operations');
  await page.getByRole('heading', { name: 'Operations', level: 1 }).waitFor();
  await rows().filter({ hasText: 'EnvironmentJobs.' }).first().waitFor();
  await page.getByRole('columnheader', { name: 'Environment' }).waitFor();
  await shot('jobs-platform');
});

await step('the environment page does not show platform jobs', async () => {
  // The old address leads to the environment's job queue.
  await page.goto(base + '/background-jobs');
  await page.getByRole('heading', { name: 'Job Queue Entries', level: 1 }).waitFor();
  await page.waitForTimeout(1500);
  for (const text of ['EnvironmentJobs.', 'ExtensionValidationJob.', 'StorageCleanup.'])
    if (await rows().filter({ hasText: text }).count()) throw new Error(text + ' shows in the environment jobs');
  if (await page.locator('[data-page-action="Dashboard"]').count()) throw new Error('the Hangfire dashboard is offered in the environment');
  await shot('jobs-environment');
});

await step('environments open the platform jobs', async () => {
  await page.goto(base + '/admin/environments');
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor();
  await page.locator('[data-page-action-menu="Navigation"]').click();
  await page.getByRole('menuitem', { name: 'Operations' }).click();
  await page.getByRole('heading', { name: 'Operations', level: 1 }).waitFor();
  if (!page.url().endsWith('/admin/operations')) throw new Error('unexpected address ' + page.url());
});

await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
process.exit(failed ? 1 : 0);
