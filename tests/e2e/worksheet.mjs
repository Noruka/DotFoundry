// Diarios (03/12/2026) sobre el diario de horas de Projects 1.2 (node install-samples.mjs antes): sin lote en la dirección
// abre el último del usuario o el primero (DEFAULT, que el diario crea si no hay ninguno); siempre en edición, «New» añade
// la línea al final con la fecha de hoy y el lote, y se inserta al salir de ella; el total de horas suma el lote; «Post»
// escribe antes la línea en curso, crea un parte de horas por línea y vacía el lote; elegir otro lote cambia la dirección y
// se recuerda. Capturas worksheet-*.png. Crea el lote WALK y partes «Journal walk…» y los borra. Falla si la consola o la
// red dan errores.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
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
const openCell = (scope, title) => scope.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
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
  // La primera celda (la fecha, ya con la de hoy) se abre sola: se deja como está.
  await line.locator('#field-Date').waitFor();
  await page.keyboard.press('Escape');
  await openCell(line, 'Project');
  await chooseProject(line, 'WEB-2026');
  await line.getByRole('button', { name: 'Save', exact: true }).click();
  await openCell(line, 'Hours');
  await typeCell(line, 'Hours', hours);
  await openCell(line, 'Description');
  await typeCell(line, 'Description', text);
};

await step('without a batch the journal opens DEFAULT, always editing', async () => {
  await page.goto(base + '/time-journal');
  await until(() => page.url().includes('BatchName=DEFAULT'));
  await grid.waitFor();
  await page.waitForTimeout(1500);   // el circuito de la dirección con lote termina de montarse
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
