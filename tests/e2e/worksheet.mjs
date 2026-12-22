// Worksheets on the Projects 1.2 time journal (run install-samples.mjs first): with no batch in the URL it opens the
// user's last batch or the first one (DEFAULT, created by the journal if none exists); always in edit mode, "New" adds a
// line at the end with today's date and the batch, inserted when leaving it; the total hours sum the batch; "Post"
// first writes the current line, creates one timesheet entry per line and empties the batch; with wrong lines it posts
// nothing and lists every error in a side sheet, whose "Delete line" fix deletes that line and reloads the journal; picking another batch
// changes the URL and is remembered. Screenshots worksheet-*.png. Creates batch WALK and "Journal walk…" entries and
// deletes them. Fails on console or network errors.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };
const cleanup = () => {
  psql(`delete from northwind_projects.time_entry where description like 'Journal walk%'`);
  psql(`delete from northwind_projects.time_journal_line`);
  psql(`delete from northwind_projects.time_journal_batch where name = 'WALK'`);
  psql(`delete from dotfoundry.worksheet_state where page = 'Northwind.Projects.TimeJournal'`);
};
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
const grid = page.locator('[data-list="Northwind.Projects.TimeJournal"]');
const rows = () => grid.locator('tbody tr');
const lines = () => Number(psql(`select count(*) from northwind_projects.time_journal_line`));
const openCell = (scope, title) => scope.locator(`[data-edit-cell="${title}"]`).first().click();
const typeCell = async (scope, id, text) => {
  const input = scope.locator('#field-' + id);
  await input.waitFor();
  await input.fill(text);
  await input.press('Enter');
  await input.waitFor({ state: 'detached' });
};
const chooseProject = async (scope, code) => {
  await scope.getByRole('combobox', { name: 'Project' }).click();
  await page.getByPlaceholder('Search…').fill(code);
  await page.getByRole('option', { name: new RegExp(code) }).click();
  await page.getByRole('option').first().waitFor({ state: 'detached' });
};
const newLine = async (hours, text) => {
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  const line = rows().last();
  // The first cell (the date, already today) opens by itself: leave it as is.
  await line.locator('#field-Date').waitFor();
  await page.keyboard.press('Escape');
  await openCell(line, 'Project');
  await chooseProject(line, 'WEB-2026');
  await line.getByRole('button', { name: 'Save', exact: true }).press('Enter');
  await openCell(line, 'Hours');
  await typeCell(line, 'Hours', hours);
  await openCell(line, 'Description');
  await typeCell(line, 'Description', text);
};

await step('without a batch the journal opens DEFAULT, always editing', async () => {
  await page.goto(base + '/time-journal');
  await until(() => page.url().includes('BatchName=DEFAULT'));
  await grid.waitFor();
  await page.waitForTimeout(1500);   // the circuit for the batch URL finishes mounting
  expect(await grid.locator('[data-toggle="edit"]').count() === 0, 'a worksheet has no Edit list toggle');
  expect((await grid.locator('[data-batch]').getAttribute('data-batch')) === 'DEFAULT', 'the batch selector does not show DEFAULT');
});

await step('New adds a line at the end, inserted when leaving it', async () => {
  await newLine('2.5', 'Journal walk one');
  expect(lines() === 0, 'inserted before leaving the line');
  const today = new Date().toISOString().slice(0, 10);
  expect(psql(`select 1`) === '1', 'psql');
  await newLine('1.5', 'Journal walk two');
  await until(() => lines() === 1);
  expect(psql(`select batch_name || '|' || date from northwind_projects.time_journal_line`) === `DEFAULT|${today}`, 'the line has no batch or date');
  expect((await rows().last().innerText()).includes('Journal walk two'), 'the new line is not the last one');
  await shot('worksheet-lines');
});

await step('Post writes the pending line, posts the batch and empties it', async () => {
  await page.locator('[data-page-action="Post"]').first().click();
  const confirm = page.getByRole('alertdialog').or(page.getByRole('dialog'));
  await confirm.getByRole('button', { name: 'Post' }).click();
  await page.getByText('2 line(s) posted, 4.00 hours.').waitFor();
  expect(psql(`select count(*) from northwind_projects.time_entry where description like 'Journal walk%'`) === '2', 'no time entries');
  expect(lines() === 0, 'the batch was not emptied');
  await shot('worksheet-posted');
});

await step('Post with wrong lines posts nothing and lists every error with its fix', async () => {
  const sys = `gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead'`;
  psql(`insert into northwind_projects.time_journal_line (company_name, batch_name, line_no, date, project_code, hours, description, billable, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values
    ('Main', 'DEFAULT', 9001, current_date, 'WEB-2026', 1, 'Journal walk good', true, ${sys}),
    ('Main', 'DEFAULT', 9002, current_date, 'WEB-2026', 0, 'Journal walk bad one', true, ${sys}),
    ('Main', 'DEFAULT', 9003, current_date, 'WEB-2026', 0, 'Journal walk bad two', true, ${sys})`);
  await page.reload();
  await until(async () => (await rows().count()) === 3);
  await page.locator('[data-page-action="Post"]').first().click();
  const confirm = page.getByRole('alertdialog').or(page.getByRole('dialog'));
  await confirm.getByRole('button', { name: 'Post' }).click();
  const sheet = page.locator('[data-errors-sheet]');
  await sheet.waitFor();
  expect(await sheet.locator('[data-error]').count() === 2, 'the sheet does not list the two wrong lines');
  expect((await sheet.innerText()).includes('Line 9002 has no hours.'), 'the first error is missing');
  expect((await sheet.innerText()).includes('Hours'), 'the error does not name its field');
  expect(lines() === 3, 'something was posted or deleted');
  expect(psql(`select count(*) from northwind_projects.time_entry where description like 'Journal walk%'`) === '2', 'a time entry was created');
  await shot('worksheet-errors');
  const fix = sheet.locator('[data-error="0"] [data-error-action="Delete line"]');
  await fix.click();
  await until(() => lines() === 2);
  await until(() => fix.isDisabled());
  expect(psql(`select count(*) from northwind_projects.time_journal_line where line_no = 9002`) === '0', 'the fix deleted another line');
  await until(async () => (await rows().count()) === 2);
  await shot('worksheet-error-fixed');
  await page.keyboard.press('Escape');
  await sheet.waitFor({ state: 'detached' });
  psql(`delete from northwind_projects.time_journal_line where line_no = 9003`);
});

await step('choosing another batch changes the address and is remembered', async () => {
  psql(`insert into northwind_projects.time_journal_batch (company_name, name, description, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values ('Main', 'WALK', 'Walk', gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead')`);
  await page.reload();
  await grid.locator('[data-batch]').getByRole('combobox').click();
  await page.getByRole('option', { name: 'WALK' }).click();
  await until(() => page.url().includes('BatchName=WALK'));
  await page.goto(base + '/time-journal');
  await until(() => page.url().includes('BatchName=WALK'));
  await shot('worksheet-batch');
});

cleanup();
if (errors.length) { failed++; console.log('FAIL errors\n' + errors.join('\n')); }
await browser.close();
process.exit(failed ? 1 : 0);
