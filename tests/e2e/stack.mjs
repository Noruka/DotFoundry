// URL navigation: a row's card is a readable address (/customers/C001), the browser back button returns to the list,
// old addresses (/page/…) redirect, a new row inserts itself once the key is complete and its address becomes the
// row's, pending changes are saved when leaving the page, and "Edit list" mode edits cell by cell. Screenshots in light
// and dark. Requires at least one row in Customers.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const layers = () => page.locator('[data-card]');
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const list = base + '/customers';

// The platform requires a session: sign in as the development administrator (signin.mjs).
await signIn(page, base);

await step('old address redirects to the readable one', async () => {
  await page.goto(base + '/page/Acme.Customers.CustomerList');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForURL(/\/customers$/);
  await page.locator('tbody tr').first().waitFor();
});
await step('a row click opens its card; shift and ctrl clicks select instead; the key and Detail still open', async () => {
  const row = page.locator('tbody tr').first();
  const first = (await row.locator('td').nth(1).innerText()).trim();
  // A plain click on the row opens its card.
  await row.locator('td').nth(3).click();
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  if (!page.url().endsWith('/customers/' + encodeURIComponent(first))) throw new Error('row click opened ' + page.url());
  await page.waitForTimeout(600);
  await shot('stack-card-light');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  // Shift+click selects (without opening); Ctrl+click adds another row.
  await page.keyboard.down('Shift');
  await page.locator('tbody tr').nth(1).locator('td').nth(3).click();
  await page.keyboard.up('Shift');
  await page.getByRole('button', { name: 'Delete 1', exact: true }).waitFor();
  await page.keyboard.down('Control');
  await page.locator('tbody tr').nth(2).locator('td').nth(3).click();
  await page.keyboard.up('Control');
  await page.getByRole('button', { name: 'Delete 2', exact: true }).waitFor();
  if (!page.url().endsWith('/customers')) throw new Error('shift or ctrl click navigated to ' + page.url());
  await page.getByRole('button', { name: 'Clear selection' }).click();
  // Detail opens the selected line (the checked one), from a fresh list load.
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  // The checkbox does not open the card: it only selects.
  await page.locator('tbody tr').first().getByRole('checkbox').click();
  await page.waitForTimeout(300);
  if (!page.url().endsWith('/customers')) throw new Error('checkbox click navigated to ' + page.url());
  // The list bar's button (the first on the page; FactBox parts also have Detail).
  await page.locator('[data-action="detail"]').first().click();   // bar icon, with its tooltip
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  if (!page.url().endsWith('/customers/' + encodeURIComponent(first))) throw new Error('Detail opened ' + page.url());
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.locator('tbody tr').first().getByRole('checkbox').click();   // deselect
});
await step('browser back returns to the list, Back too', async () => {
  await page.locator('tbody tr').first().locator('td').nth(1).getByRole('button').click();
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').first().locator('td').nth(1).getByRole('button').click();
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await layers().first().waitFor({ state: 'detached' });
  await page.waitForURL(/\/customers$/);
});
await step('a direct link to a card opens it and Back goes to its list', async () => {
  const first = (await page.locator('tbody tr').first().locator('td').nth(1).innerText()).trim();
  await page.goto(base + '/customers/' + encodeURIComponent(first));
  await layers().first().getByRole('heading', { name: first }).waitFor();
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForURL(/\/customers$/);
});
await step('new row is inserted when its key is complete and the address follows', async () => {
  // A previous run that failed before deleting C900 leaves it behind: remove it before creating it.
  psql("delete from acme_customers.customer where no = 'C900'");
  await page.getByRole('button', { name: 'New' }).first().click();  // the first: the list's, not the contacts FactBox's
  await page.waitForURL(/\/customers\/new$/);
  await layers().first().getByRole('heading', { name: 'New customer' }).waitFor();
  await page.waitForTimeout(300);
  await fillField('No', 'C900');
  await page.getByText('Row created.').waitFor();
  await page.waitForURL(/\/customers\/C900$/);
  // The card stays mounted with focus on the next field, so typing just continues.
  if ((await page.evaluate(() => document.activeElement?.id)) !== 'field-Name') throw new Error('focus lost after the insert');
  await fillField('Name', 'Stacked Ltd');
  // The change stays on the record and is written when leaving the page or when needed.
  await layers().first().locator('[data-save-state="pending"]').waitFor();
  await layers().first().getByRole('heading', { name: 'C900' }).waitFor();
});
// On focus the numeric field strips formatting and re-renders the value: Ctrl+A right after the click could select
// nothing (leaving "1000.00" before the typed text). Wait a moment before selecting.
await step('a field validation error keeps what was typed and the row unsaved', async () => {
  const credit = page.getByLabel('Credit Limit', { exact: true });
  await credit.click(); await page.waitForTimeout(300); await credit.press('Control+A'); await credit.pressSequentially('-5', { delay: 40 }); await page.waitForTimeout(800); await credit.press('Tab'); await page.waitForTimeout(400);
  await page.getByText('The credit limit cannot be negative.').waitFor();
  if (!(await credit.inputValue()).startsWith('-5')) throw new Error('typed value lost: ' + await credit.inputValue());
  await credit.click(); await page.waitForTimeout(300); await credit.press('Control+A'); await credit.pressSequentially('2500', { delay: 40 }); await page.waitForTimeout(800); await credit.press('Tab'); await page.waitForTimeout(400);
  await page.getByText('The credit limit cannot be negative.').waitFor({ state: 'detached' });
  await layers().first().locator('[data-save-state="pending"]').waitFor();
});
await step('reload writes the pending changes first', async () => {
  await layers().first().getByRole('button', { name: 'Reload', exact: true }).click();
  await layers().first().locator('[data-save-state="saved"]').waitFor();
  if (await page.getByLabel('Name', { exact: true }).inputValue() !== 'Stacked Ltd') throw new Error('name lost on reload');
  if (!(await page.getByLabel('Credit Limit', { exact: true }).inputValue()).includes('2')) throw new Error('credit limit lost on reload');
});
await step('leaving the page saves the pending change', async () => {
  // Without leaving the field (no blur): Back saves pending changes before leaving.
  await page.locator('#field-Email').fill('stacked@example.com');
  await layers().first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Stacked Ltd' }).getByText('stacked@example.com').waitFor();
});
await step('edit list: a cell opens on click and saves on Enter', async () => {
  await page.locator('[data-list="Acme.Customers.CustomerList"] [data-toggle="edit"]').first().click();
  const target = page.locator('tbody tr').filter({ hasText: 'C900' });
  await target.locator('td').nth(2).click();                      // the Name cell, not the row
  const name = target.locator('#field-Name');
  await name.waitFor();
  await page.waitForTimeout(300);   // the grid moves focus to the editor as soon as it renders
  if (await page.evaluate(() => document.activeElement?.id) !== 'field-Name') throw new Error('focus is not in the cell editor');
  await shot('stack-edit-list-light');
  await name.fill('Stacked Inline Ltd'); await name.press('Enter');   // Enter accepts the cell; the row is written when leaving it
  await page.locator('tbody tr').filter({ hasText: 'Stacked Inline Ltd' }).waitFor();
  await page.waitForTimeout(400);
  if (psql("select name from acme_customers.customer where no = 'C900'") !== 'Stacked Ltd') throw new Error('the row was written before leaving it');
  // Moving to another cell opens it and keeps the previous one; Escape closes it without changes.
  await target.locator('td').nth(4).click();
  await target.locator('#field-CreditLimit').waitFor();
  await page.keyboard.press('Escape');
  await target.locator('#field-CreditLimit').waitFor({ state: 'detached' });
  await page.locator('[data-list="Acme.Customers.CustomerList"] [data-toggle="edit"]').first().click();   // the same button returns to read-only
  await page.waitForTimeout(300);
  if (await target.locator('#field-Name').count()) throw new Error('still editing after View');
  if (psql("select name from acme_customers.customer where no = 'C900'") !== 'Stacked Inline Ltd') throw new Error('leaving the row did not write it');
  await page.reload();
  await page.locator('tbody tr').filter({ hasText: 'Stacked Inline Ltd' }).waitFor();   // persisted
});
await step('dark mode card', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: 'Stacked Inline' }).locator('td').nth(1).getByRole('button').click();   // the key opens the card
  await layers().first().getByRole('heading', { name: 'C900' }).waitFor();
  await page.waitForTimeout(600);
  await shot('stack-card-dark');
  await page.goBack();
  await layers().first().waitFor({ state: 'detached' });
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: false })));
});
await step('delete from the card returns to the list', async () => {
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: 'Stacked Inline' }).locator('td').nth(1).getByRole('button').click();   // the key opens the card
  await layers().first().getByRole('button', { name: 'Delete', exact: true }).first().click();  // the card's, not the contacts part's
  await page.getByRole('alertdialog').filter({ hasText: 'Delete C900?' }).getByRole('button', { name: 'Delete' }).click();
  await page.getByText('Row deleted.').waitFor();
  await layers().first().waitFor({ state: 'detached' });
  await page.waitForURL(/\/customers$/);
  await page.getByText('Stacked Inline').waitFor({ state: 'detached' });
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
process.exit(failed ? 1 : 0);
