// Notifications on Northwind Projects (run install-samples.mjs first): on a task card, an estimate that takes the
// project over its budget shows a notice at the top of the page; "Raise the budget" writes the typed estimate first,
// runs the handler and the notice goes away; "Don't show again" hides that notice for the user, "My settings" lists it
// and "Show again" brings it back. The bell shows the unread messages of the user's inbox (two inserted rows, one from
// another company), "Open" opens the record and marks it read, and "Mark all as read" empties the count.
// Screenshots notifications-*.png. Creates project NTW-BUD with two tasks and inbox rows for ADMIN, and deletes them.
// Fails on console or network errors.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const noticeId = 'northwind.projects:estimates-over-budget';
const cleanup = () => {
  psql(`delete from northwind_projects.task where project_code = 'NTW-BUD'`);
  psql(`delete from northwind_projects.project where code = 'NTW-BUD'`);
  psql(`delete from dotfoundry.user_notification where user_code = 'ADMIN' and message like 'NTW %'`);
  psql(`delete from dotfoundry.hidden_notification where user_code = 'ADMIN' and notification_id = '${noticeId}'`);
};
cleanup();
const sys = `gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead'`;
psql(`insert into northwind_projects.project (company_name, code, name, status, budget_hours, hourly_rate, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by)
  values ('Main', 'NTW-BUD', 'Notice walk', 0, 20, 60, ${sys})`);
const task = (title, hours) => psql(`insert into northwind_projects.task (company_name, project_code, title, state, priority, board_order, estimate_hours, percent_complete, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by)
  values ('Main', 'NTW-BUD', '${title}', 0, 1, 10, ${hours}, 0, ${sys}) returning no`).split('\n')[0];
task('Design', 10);
const build = task('Build', 0);
const budget = () => Number(psql(`select budget_hours from northwind_projects.project where code = 'NTW-BUD'`));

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
const notice = () => page.locator(`[data-page-notification="${noticeId}"]`);
const estimate = async (hours) => {
  const input = page.locator('#field-EstimateHours');
  await input.fill(String(hours));
  await input.press('Tab');
};

await step('an estimate over the budget shows a notice whose button raises the budget', async () => {
  await page.goto(base + '/tasks/' + build);
  await page.locator('#field-EstimateHours').waitFor();
  await estimate(15);
  await notice().waitFor();
  expect((await notice().innerText()).includes('add up to 25 h, over its budget of 20 h'), 'unexpected notice: ' + await notice().innerText());
  // Typing again updates the same notice instead of adding another one.
  await estimate(18);
  await until(async () => (await notice().innerText()).includes('add up to 28 h'));
  expect(await page.locator('[data-page-notification]').count() === 1, 'the notice was not replaced');
  await shot('notifications-page-notice');
  await notice().locator('[data-notification-action="Raise the budget"]').click();
  await notice().waitFor({ state: 'detached' });
  await page.getByText('Raise the budget done.').waitFor();
  expect(budget() === 28, `the budget is ${budget()}, not the 28 h typed`);
});

await step("Don't show again hides the notice until My settings shows it again", async () => {
  await page.goto(base + '/tasks/' + build);
  await page.locator('#field-EstimateHours').waitFor();
  await estimate(30);
  await notice().waitFor();
  await notice().locator('[data-notification-hide]').click();
  await notice().waitFor({ state: 'detached' });
  await page.getByText('Notice hidden').waitFor();
  await estimate(31);
  await page.waitForTimeout(800);
  expect(await notice().count() === 0, 'a hidden notice was shown again');

  await page.goto(base + '/my-settings');
  const row = page.locator('tbody tr').filter({ hasText: 'over its budget' }).first();
  await row.waitFor();
  await shot('notifications-hidden-in-settings');
  await row.click();
  await page.locator('[data-page-action="ShowAgain"]').first().click();
  await until(() => psql(`select count(*) from dotfoundry.hidden_notification where user_code = 'ADMIN' and notification_id = '${noticeId}'`) === '0');

  await page.goto(base + '/tasks/' + build);
  await page.locator('#field-EstimateHours').waitFor();
  await estimate(32);
  await notice().waitFor();
});

await step('the bell lists the inbox, opens a message and marks them read', async () => {
  const projectId = psql(`select system_id from northwind_projects.project where code = 'NTW-BUD'`);
  const message = (text, company, read) => psql(`insert into dotfoundry.user_notification (user_code, message, detail, company, source_table, source_record, sent_at, sent_by, read_at, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by)
    values ('ADMIN', '${text}', 'From the walkthrough', ${company ? `'${company}'` : 'null'}, 'northwind_projects.project', '${projectId}', now(), 'EVA', ${read ? 'now()' : 'null'}, ${sys}) returning entry_no`).split('\n')[0];
  message('NTW older and read', 'Main', true);
  const other = message('NTW from another company', 'Branch', false);
  const mine = message('NTW look at the budget', 'Main', false);
  const unread = Number(psql(`select count(*) from dotfoundry.user_notification where user_code = 'ADMIN' and read_at is null`));

  await page.goto(base + '/projects');
  const badge = page.locator('[data-notifications] [data-unread-count]');
  await until(async () => (await badge.count()) > 0 && (await badge.innerText()).trim() === String(unread));
  await page.locator('[data-notifications]').click();
  const inbox = page.locator('[data-notification-inbox]');
  await inbox.locator(`[data-notification="${mine}"]`).waitFor();
  expect((await inbox.locator(`[data-notification="${other}"]`).innerText()).includes('Branch'), 'the other company is not shown');
  await page.waitForTimeout(400);
  await shot('notifications-inbox');

  await inbox.locator(`[data-notification="${mine}"] [data-notification-open]`).click();
  await page.waitForURL(/\/projects\/NTW-BUD/);
  expect(psql(`select read_at is not null from dotfoundry.user_notification where entry_no = ${mine}`) === 't', 'Open did not mark the message read');
  await until(async () => (await badge.count()) === 0 || (await badge.innerText()).trim() === String(unread - 1));

  await page.locator('[data-notifications]').click();
  await inbox.locator('[data-mark-all-read]').click();
  await until(async () => (await badge.count()) === 0);
  expect(psql(`select count(*) from dotfoundry.user_notification where user_code = 'ADMIN' and read_at is null`) === '0', 'messages left unread');
});

cleanup();
if (errors.length) { failed++; console.log('FAIL errors\n' + errors.join('\n')); }
await browser.close();
process.exit(failed ? 1 : 0);
