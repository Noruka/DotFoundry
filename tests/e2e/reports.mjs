// Reports on the Northwind samples (installed by install-samples.mjs): Ctrl+K lists them, the request page renders
// options and filters, "Preview" shows the PDF in the iframe, "PDF" and "Excel" download, running in the background puts
// the report in the inbox and the job finishes it, and a card opens its report with its row.
// Fails on console or network errors. The samples include no invoices: without one in subscription_invoice (for
// example, "Bill now" on a subscription that is due) the invoice step is skipped.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { selectRow, openRow } from './rows.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, acceptDownloads: true });
const page = await context.newPage();
page.setDefaultTimeout(15000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };

await step('Ctrl+K lists the reports with the pages', async () => {
  await page.goto(base + '/');
  await page.getByRole('button', { name: 'Account' }).waitFor();
  await page.waitForTimeout(800);
  await page.keyboard.press('Control+k');
  await page.getByPlaceholder('Type a page name or a command…').fill('Sales Pipeline');
  // The opportunity kanban has the same name: the report is the one in the "Reports and analysis" group, the last.
  await page.getByRole('option', { name: /Sales Pipeline/ }).nth(1).waitFor();
  await shot('reports-command');
  await page.getByRole('option', { name: /Sales Pipeline/ }).nth(1).click();
  await page.waitForURL(/reports\/sales-pipeline/);
  await page.locator('[data-report="sales-pipeline"]').waitFor();
});

await step('the request shows options and filters and previews the PDF', async () => {
  await page.locator('[data-report-options]').waitFor();
  await page.getByLabel('Include Closed').waitFor();
  await page.locator('[data-report-filter="Account.Type"]').waitFor();
  await page.locator('[data-action="preview"]').click();
  await page.locator('iframe[data-report-preview]').waitFor();
  await page.locator('[data-report-rows]').waitFor();
  await page.waitForTimeout(1200);
  await shot('reports-preview');
});

await step('a filter with a syntax error is marked and does not run', async () => {
  await page.locator('[data-report-filter="Opportunity.ExpectedClose"]').fill('..zz');
  await page.locator('[data-report-filter="Opportunity.ExpectedClose"]').press('Tab');
  await page.locator('[data-report="sales-pipeline"] [data-invalid="true"], [data-report="sales-pipeline"] [aria-invalid="true"]').first().waitFor();
  await page.locator('[data-report-filter="Opportunity.ExpectedClose"]').fill('');
  await page.locator('[data-report-filter="Opportunity.ExpectedClose"]').press('Tab');
});

await step('PDF and Excel download the file', async () => {
  for (const [action, extension] of [['pdf', '.pdf'], ['excel', '.xlsx']]) {
    const [file] = await Promise.all([page.waitForEvent('download'), page.locator(`[data-action="${action}"]`).click()]);
    if (!file.suggestedFilename().endsWith(extension)) throw new Error('unexpected file ' + file.suggestedFilename());
    await file.saveAs(`${out}/reports-${file.suggestedFilename().replace(/\s+/g, '_')}`);
    await page.goto(base + '/reports/sales-pipeline');
    await page.locator('[data-report="sales-pipeline"]').waitFor();
  }
});

await step('in the background the report goes to the inbox and finishes', async () => {
  await page.goto(base + '/reports/account-list');
  await page.locator('[data-report="account-list"]').waitFor();
  await page.waitForTimeout(500);
  await page.locator('[data-action="background"]').click();
  await page.locator('[data-action="excel"]').click();
  await page.locator('[data-report-queued]').waitFor();
  await page.locator('[data-action="open-inbox"]').click();
  await page.getByRole('heading', { name: 'Report Inbox', exact: true }).waitFor();
  // The list refreshes while reports are queued or running (RefreshWhile).
  await page.getByText('Completed', { exact: true }).first().waitFor({ timeout: 30000 });
  await page.locator('[data-media]').first().waitFor();
  await shot('reports-inbox');
});

await step('an invoice card prints its own invoice', async () => {
  await page.goto(base + '/subscription-invoices');
  await page.getByRole('heading', { name: 'Subscription Invoices', exact: true }).waitFor();
  await page.waitForTimeout(800);
  const firstRow = page.locator('tbody tr').filter({ has: page.locator('[role="checkbox"]') }).first();
  if (await firstRow.count() === 0) { console.log('     (no invoices in the sample data, skipped)'); return; }
  await openRow(firstRow);
  await page.waitForURL(/subscription-invoices\/.+/);
  await page.getByText('Subscription Invoice', { exact: true }).waitFor();
  await page.waitForTimeout(800);
  await page.locator('[data-page-report="subscription-invoice"]').click();
  await page.waitForURL(/reports\/subscription-invoice\?record=/);
  await page.locator('[data-report-records="1"]').waitFor();
  await page.locator('[data-action="preview"]').click();
  await page.locator('iframe[data-report-preview]').waitFor();
  await page.waitForTimeout(1200);
  await shot('reports-invoice');
});

await step('an account list opens the pipeline for the selected rows', async () => {
  await page.goto(base + '/accounts');
  await page.getByRole('heading', { name: 'Accounts', exact: true }).waitFor();
  await page.waitForTimeout(500);
  const rows = page.locator('tbody tr').filter({ has: page.locator('[role="checkbox"]') });
  await selectRow(rows.nth(0));
  await selectRow(rows.nth(1), { add: true });
  await page.locator('[data-page-action-menu="Reports"]').click();
  await page.locator('[data-page-report="sales-pipeline"]').click();
  await page.waitForURL(/reports\/sales-pipeline\?records=/);
  await page.locator('[data-report-records="2"]').waitFor();
});

console.log(errors.length ? errors.join('\n') : 'no console or network errors');
await browser.close();
process.exit(failed || errors.length ? 1 : 0);
