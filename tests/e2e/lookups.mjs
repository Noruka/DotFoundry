// Field help, lookups and modal cards on Northwind Projects (run install-samples.mjs first): the project card shows its
// about text from the info button next to the title and the tooltip of Manager on its caption; the project list shows
// the tooltip of Budget (h) on its column header; "Copy tasks from…" opens the project list in a dialog without the current project, and picking
// Website relaunch copies its tasks, which the Tasks part shows without a reload; "Project details" on a task card opens its project on a card in a dialog, where
// Cancel discards a change and OK saves it. Screenshots lookups-*.png. Creates project LKW-DST and deletes it. Fails on
// console or network errors.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const cleanup = () => psql(`delete from northwind_projects.project where code = 'LKW-DST'`);
cleanup();
const sys = `gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead'`;
psql(`insert into northwind_projects.project (company_name, code, name, status, budget_hours, hourly_rate, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by)
  values ('Main', 'LKW-DST', 'Lookup walk', 0, 40, 60, ${sys})`);
const tasksOf = (code) => Number(psql(`select count(*) from northwind_projects.task where project_code = '${code}'`));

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
const openTip = () => page.locator('[role="tooltip"][data-state="open"]');
const showsTip = async (target, text) => {
  await target.waitFor();
  await until(async () => {
    await page.mouse.move(0, 0);
    await target.hover();
    try { await openTip().first().waitFor({ timeout: 1500 }); } catch { return false; }
    return (await openTip().first().innerText()).includes(text);
  });
};
const runAction = async (area, name) => {
  await page.locator(`[data-page-action-menu="${area}"]`).click();
  await page.locator(`[data-page-action="${name}"]`).first().click();
};

await step('the card shows its about text and a field tooltip', async () => {
  await page.goto(base + '/projects/LKW-DST');
  await showsTip(page.locator('[data-action="about-page"]'), 'A project with its plan');
  await shot('lookups-about');
  await page.mouse.move(0, 0);
  await showsTip(page.locator('[data-tooltip="Manager"]').first(), "Who answers for the project's dates and budget.");
  await shot('lookups-field-tooltip');
  await page.mouse.move(0, 0);
});

await step('a list column header shows the field tooltip', async () => {
  await page.goto(base + '/projects');
  await showsTip(page.locator('[data-list="Northwind.Projects.ProjectList"] [data-tooltip="BudgetHours"]').first(), 'The hours agreed with the client');
  await shot('lookups-column-tooltip');
  await page.mouse.move(0, 0);
});

await step('Copy tasks from… picks a project in a dialog and copies its tasks', async () => {
  const expected = tasksOf('WEB-2026');
  expect(expected > 0, 'Website relaunch has no tasks to copy');
  await page.goto(base + '/projects/LKW-DST');
  await runAction('Process', 'CopyTasks');
  const dialog = page.locator('[data-lookup-dialog="Northwind.Projects.ProjectList"]');
  await dialog.waitFor();
  await dialog.locator('tbody tr').filter({ hasText: 'WEB-2026' }).first().waitFor();
  expect(await dialog.locator('tbody tr').filter({ hasText: 'LKW-DST' }).count() === 0, 'the current project can be picked');
  await shot('lookups-dialog');
  await dialog.locator('tbody tr').filter({ hasText: 'WEB-2026' }).first().click();
  await dialog.locator('[data-lookup-ok]').click();
  await page.getByText(`${expected} tasks copied from Website relaunch.`).waitFor();
  expect(tasksOf('LKW-DST') === expected, 'the tasks were not copied');
  const rows = page.locator('[data-part="Northwind.Projects.ProjectTasksPart"] tbody tr[aria-selected]');
  await until(async () => await rows.count() === expected);
});

await step('Project details opens the project on a modal card: Cancel discards, OK saves', async () => {
  const no = psql(`select no from northwind_projects.task where project_code = 'LKW-DST' order by no limit 1`);
  await page.goto(base + '/tasks/' + no);
  await runAction('Related', 'ProjectDetails');
  const modal = page.locator('[data-modal-card="Northwind.Projects.ProjectCard"]');
  await modal.waitFor();
  expect(await modal.locator('#field-Code').isDisabled().catch(() => true), 'the key can be edited');
  await modal.locator('#field-Client').fill('Discarded client');
  await modal.locator('#field-Client').press('Tab');
  await modal.locator('[data-modal-cancel]').click();
  await modal.waitFor({ state: 'detached' });
  expect(psql(`select coalesce(client, '') from northwind_projects.project where code = 'LKW-DST'`) === '', 'Cancel saved the change');

  await runAction('Related', 'ProjectDetails');
  await modal.waitFor();
  await modal.locator('#field-Client').fill('Walk client');
  await modal.locator('#field-Client').press('Tab');
  await page.waitForTimeout(500);
  await shot('lookups-modal');
  await modal.locator('[data-modal-ok]').click();
  await page.getByText('Project Lookup walk saved.').waitFor();
  expect(psql(`select client from northwind_projects.project where code = 'LKW-DST'`) === 'Walk client', 'OK did not save the change');
});

cleanup();
if (errors.length) { failed++; console.log('FAIL errors\n' + errors.join('\n')); }
await browser.close();
process.exit(failed ? 1 : 0);
