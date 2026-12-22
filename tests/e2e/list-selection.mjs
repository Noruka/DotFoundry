// List selection, links and editing: a plain row click selects only that row and opens nothing (not even on the blank
// part of the key cell), Ctrl+click adds rows
// and the checkbox column appears from two selected rows; the card opens from the key column's link; "Edit list"
// draws the cells as a sheet, without an edit button per cell, and a click opens one, selects its row and keeps the row's
// height; a column header's filter menu
// opens the filter pane on that column ("Filter…") or filters by the selected row's value; page inspection is a pane
// beside the list that follows the selected row. Creates its own customers LS01…LS04 and deletes them at the end.
// Screenshots: list-selection-*.png.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
psql("delete from acme_customers.customer where no like 'LS0%'");
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values " +
  ['LS01', 'LS02', 'LS03', 'LS04'].map((n, i) => `('Main', '${n}', 'Selection ${n}', ${(i + 1) * 100}, false, 0, gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead')`).join(','));
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1600, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const row = (no) => page.locator('tbody tr').filter({ hasText: no }).first();
// The Name cell: not the key column, so a click on it selects the row.
const nameCell = (no) => row(no).locator('td').filter({ hasText: 'Selection ' + no }).first();
const selected = async (no) => (await row(no).getAttribute('aria-selected')) === 'true';
const checkboxes = () => page.locator('tbody [role="checkbox"]:visible');
const list = base + '/customers?No=LS01..LS04';

await signIn(page, base);
await page.goto(list);
await page.getByRole('heading', { name: 'Customers' }).waitFor();
await row('LS04').waitFor();

await step('a plain click selects one row and opens nothing', async () => {
  await nameCell('LS02').click();
  await page.waitForTimeout(400);
  if (!page.url().includes('/customers?')) throw new Error('a row click navigated to ' + page.url());
  if (!(await selected('LS02'))) throw new Error('LS02 not selected');
  if (await checkboxes().count()) throw new Error('checkboxes shown with one row selected');
  await nameCell('LS03').click();
  await page.waitForTimeout(400);
  if (await selected('LS02') || !(await selected('LS03'))) throw new Error('a plain click did not replace the selection');
});
await step('a click on the blank part of the key cell only selects', async () => {
  const cell = row('LS02').locator('td').filter({ has: page.locator('[data-row-link]') });
  const { width, height } = await cell.boundingBox();
  await cell.click({ position: { x: width - 6, y: height / 2 } });
  await page.waitForTimeout(400);
  if (!page.url().includes('/customers?')) throw new Error('the key cell navigated to ' + page.url());
  if (!(await selected('LS02'))) throw new Error('LS02 not selected');
  await nameCell('LS03').click();
});
await step('ctrl+click adds rows and shows the checkbox column', async () => {
  await nameCell('LS04').click({ modifiers: ['Control'] });
  await page.getByRole('button', { name: 'Delete 2', exact: true }).waitFor();
  await checkboxes().first().waitFor();
  await shot('list-selection-multi-light');
  await nameCell('LS01').click();
  await page.getByRole('button', { name: 'Delete 1', exact: true }).waitFor();
  await page.waitForTimeout(300);
  if (await checkboxes().count()) throw new Error('checkboxes still shown with one row selected');
});
await step('the key column link opens the card', async () => {
  await row('LS02').getByRole('button', { name: 'LS02' }).click();
  await page.waitForURL(/\/customers\/LS02$/);
  await page.goBack();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await row('LS04').waitFor();
});
await step('edit list opens a cell in place without edit buttons', async () => {
  await page.waitForTimeout(500);   // the list read after coming back
  await page.locator('[data-toggle="edit"]').first().click();
  await page.locator('[data-toggle="edit"][aria-pressed="true"]').first().waitFor();
  await page.waitForTimeout(400);
  const pencils = await page.locator('tbody td > button').evaluateAll(b => b.filter(x => x.offsetParent !== null).length);
  if (pencils) throw new Error(`${pencils} visible edit buttons in the cells`);
  await shot('list-selection-edit-light');
  const before = (await row('LS03').boundingBox()).height;
  await nameCell('LS03').click();
  await row('LS03').locator('#field-Name').waitFor();
  if (!(await selected('LS03'))) throw new Error('the row being edited is not selected');
  if (Math.abs((await row('LS03').boundingBox()).height - before) > 1) throw new Error('the row changed height');
  await row('LS03').locator('#field-Name').press('Escape');
  await page.locator('[data-toggle="edit"]').first().click();
  await page.locator('[data-toggle="edit"][aria-pressed="false"]').first().waitFor();
});
await step('filter by this value filters the column by the selected row', async () => {
  // The cell opened before left LS03 selected; a second click on the only selected row clears the selection.
  if (!(await selected('LS03'))) await nameCell('LS03').click();
  await page.locator('[data-column-filter="Name"]').click();
  await shot('list-selection-column-menu-light');
  await page.locator('[data-action="filter-by-value"]').click();
  await page.locator('[data-filter-pane]').waitFor();
  await row('LS04').waitFor({ state: 'detached' });
  if (!(await row('LS03').count()) || await row('LS02').count()) throw new Error('the list is not filtered to LS03');
  const box = page.getByLabel('Filter by Name', { exact: true });
  if (!(await box.inputValue()).includes('Selection LS03')) throw new Error('pane filter: ' + await box.inputValue());
  await shot('list-selection-filtered-light');
  await page.getByRole('button', { name: 'Remove filter Name', exact: true }).click();
  await row('LS04').waitFor();
});
await step('filter opens the pane on the column with focus', async () => {
  await page.locator('[data-column-filter="CreditLimit"]').click();
  await page.locator('[data-action="filter-column"]').click();
  const box = page.getByLabel('Filter by Credit Limit', { exact: true });
  await box.waitFor();
  await page.waitForTimeout(400);
  if (!(await box.evaluate(e => e === document.activeElement))) throw new Error('the column box is not focused');
  await box.fill('200..300'); await box.press('Enter');
  await row('LS01').waitFor({ state: 'detached' });
  if (!(await row('LS02').count()) || !(await row('LS03').count()) || await row('LS04').count()) throw new Error('credit limit filter not applied');
  await page.getByRole('button', { name: 'Remove filter Credit Limit', exact: true }).click();
  await row('LS04').waitFor();
  await page.locator('[data-toggle="filters"]').click();
});
await step('page inspection is a pane beside the list that follows the selected row', async () => {
  await nameCell('LS01').click();
  await page.keyboard.press('Control+Alt+F1');
  const pane = page.locator('[data-page-inspector]');
  await pane.waitFor();
  if (await page.locator('[role="dialog"] [data-page-inspector]').count()) throw new Error('inspection opened in a dialog');
  await pane.getByText('Selection LS01', { exact: true }).waitFor();
  await nameCell('LS02').click();
  await pane.getByText('Selection LS02', { exact: true }).waitFor();
  await shot('list-selection-inspector-light');
  await page.locator('[data-action="close-inspector"]').click();
  await page.locator('[data-side-pane="closed"] [data-page-inspector], [data-side-pane="closed"]:not(:has(*))').first().waitFor({ state: 'attached' });
});

psql("delete from acme_customers.customer where no like 'LS0%'");
await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
process.exit(failed ? 1 : 0);
