// Progress window and keyboard shortcuts of page actions on the sample CRM (run install-samples.mjs first). On the
// opportunity list, F9 ("Reset probabilities") opens the progress window: the count grows, Escape does not close it,
// Cancel stops the work with DF0644 and undoes it, and a second run ends, closes the window and keeps its changes; F9
// pressed twice runs once. The menu entry and the button's tooltip show the key. F8 does nothing without a selected row
// and advances the selected one. On the card, F9 first saves the amount still being typed and marks the opportunity as
// won; on a closed one it does nothing; a question on screen keeps the keys from the page behind. Screenshots
// progress-*.png and shortcuts-*.png. Seeds 3,000 opportunities with psql and deletes them at the end.
import { chromium } from 'playwright';
import { psql } from './db.mjs';
import { signIn } from './signin.mjs';
import { selectRow } from './rows.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, what, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 100)); } throw new Error('timed out: ' + what); };
const cleanup = () => psql(`delete from northwind_crm.opportunity where no like 'PSC-%'`);
cleanup();
// The samples' own opportunities are changed by the walkthrough too: keep their probabilities to put them back.
const before = psql(`select no, probability, weighted_amount from northwind_crm.opportunity where not closed`).trim().split('\n').filter(Boolean).map(l => l.split('|'));
// The first one closes long before any other, so it is the first row; the rest only make the work long.
psql(`insert into northwind_crm.opportunity (company_name, no, title, account_no, stage, amount, probability, weighted_amount, expected_close, closed, system_id, system_created_at, system_modified_at)
  select 'Main', 'PSC-' || lpad(i::text, 4, '0'), 'Progress walk ' || i, 'NW-1010', 0, case when i = 1 then 0 else 100 end, 33, 33, date '2001-01-01' + i, false, gen_random_uuid(), now(), now()
  from generate_series(1, 3000) i`);
const untouched = () => Number(psql(`select count(*) from northwind_crm.opportunity where no like 'PSC-%' and probability = 33`));
const first = () => psql(`select stage, amount, closed from northwind_crm.opportunity where no = 'PSC-0001'`).trim().split('|');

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
const window = () => page.locator('[data-progress-window]');
const count = async () => Number((await page.locator('[data-progress-count]').innerText()).split(' of ')[0].replace(/\D/g, ''));
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
const card = () => page.locator('[data-card]').first();
const question = () => page.locator('[data-question]');
const row = (no) => page.locator('tbody tr').filter({ hasText: no }).first();
const openList = async () => {
  await page.goto(base + '/opportunities');
  await row('PSC-0001').waitFor();
  await page.waitForTimeout(500);
};
const openCard = async () => {
  await page.goto(base + '/opportunities/PSC-0001');
  await card().locator('#field-Title').waitFor();
  await page.waitForTimeout(500);
};

await step('F9 opens the progress window, its count grows and Escape does not close it', async () => {
  await openList();
  await page.keyboard.press('F9');
  await window().waitFor();
  const start = await count();
  await until(async () => await count() > start, 'the count did not grow');
  await page.keyboard.press('Escape');
  await page.waitForTimeout(300);
  expect(await window().count() === 1, 'Escape closed the window');
  await page.locator('[data-progress-text]').waitFor();
  await shot('progress-window');
});

await step('Cancel stops the work, says so and undoes it', async () => {
  await page.locator('[data-progress-cancel]').click();
  await window().waitFor({ state: 'detached' });
  await page.getByText(/was cancelled by the user/).first().waitFor();
  await shot('progress-cancelled');
  expect(untouched() === 3000, `${3000 - untouched()} rows kept their change`);
});

await step('the page works again after Cancel, and F9 pressed twice runs once to the end', async () => {
  await page.keyboard.press('F9');
  await page.keyboard.press('F9');
  await window().waitFor();
  await page.waitForTimeout(500);
  expect(await window().count() === 1, 'two progress windows');
  await window().waitFor({ state: 'detached', timeout: 60000 });
  await page.getByText(/opportunities updated\./).first().waitFor();
  await page.waitForTimeout(800);
  expect(await window().count() === 0, 'the action ran a second time');
  expect(untouched() === 0, `${untouched()} rows without the change`);
});

await step('the key shows in the menu and in the tooltip of a promoted button', async () => {
  await page.locator('[data-page-action-menu="Process"]').first().click();
  await action('ResetProbabilities').locator('[data-action-shortcut="F9"]').waitFor();
  expect(await action('ResetProbabilities').getAttribute('aria-keyshortcuts') === 'F9', 'no aria-keyshortcuts on the menu entry');
  await shot('shortcuts-menu');
  await page.keyboard.press('Escape');
  await selectRow(row('PSC-0001'));
  await action('Advance').hover();
  await page.locator('[data-action-shortcut="F8"]').first().waitFor();
  await shot('shortcuts-tooltip');
});

await step('F8 does nothing without a selected row and advances the selected one', async () => {
  await openList();
  await page.keyboard.press('F8');
  await page.waitForTimeout(800);
  expect(first()[0] === '0', 'advanced with no row selected');
  await selectRow(row('PSC-0001'));
  await page.keyboard.press('F8');
  await until(() => first()[0] === '1', 'the selected row did not advance');
});

await step('a question on screen keeps the keys from the page behind', async () => {
  await openCard();
  await page.keyboard.press('F8');
  await question().waitFor();
  await page.keyboard.press('F9');
  await page.waitForTimeout(800);
  expect(await question().count() === 1, 'the key ran an action behind the question');
  await page.keyboard.press('Escape');
  await question().waitFor({ state: 'detached' });
  expect(first()[2] === 'f', 'closed from behind the question');
});

await step('F9 on the card saves the amount being typed and then runs', async () => {
  await openCard();
  const amount = card().locator('#field-Amount');
  await amount.click();
  await amount.press('Control+a');
  await amount.pressSequentially('1234');
  await page.keyboard.press('F9');
  await until(async () => first()[2] === 't' || await question().count() > 0, 'F9 did nothing');
  expect(await question().count() === 0, 'asked about an empty amount: the typed one was not saved first');
  expect(Number(first()[1]) === 1234, 'amount ' + first()[1]);
  await shot('shortcuts-card-won');
});

await step('F9 does nothing on a closed opportunity, nor on a page without that action', async () => {
  await openCard();
  await page.keyboard.press('F9');
  await page.waitForTimeout(800);
  expect(await question().count() === 0 && await page.getByText(/won\. Congratulations/).count() === 0, 'ran a disabled action');
  await page.goto(base + '/accounts');
  await page.locator('tbody tr').first().waitFor();
  await page.keyboard.press('F9');
  await page.waitForTimeout(500);
  expect(await window().count() === 0, 'ran the action of another page');
});

cleanup();
for (const [no, probability, weighted] of before)
  psql(`update northwind_crm.opportunity set probability = ${Number(probability)}, weighted_amount = ${Number(weighted)} where no = '${no}'`);
await browser.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { failed++; console.log('errors:\n' + relevant.join('\n')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
