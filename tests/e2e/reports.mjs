// Recorrido de los informes (13/11/2026) sobre las muestras Northwind (DotFoundry:SampleExtensions=true): Ctrl+K los lista,
// la petición pinta opciones y filtros, «Vista previa» enseña el PDF en el iframe, «PDF» y «Excel» descargan, el
// segundo plano deja el informe en la bandeja y el trabajo lo termina, y una ficha abre su informe con su fila.
// Falla si la consola o la red dan errores. Las muestras no traen facturas: sin una en subscription_invoice (por
// ejemplo, «Bill now» en una suscripción a la que ya le toca facturar) el paso de la factura se salta.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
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
  // El kanban de oportunidades también se llama así: el informe es el del grupo «Reports and analysis», el último.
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
  // La lista se relee mientras haya informes en cola o en curso (RefreshWhile).
  await page.getByText('Completed', { exact: true }).first().waitFor({ timeout: 30000 });
  await page.locator('[data-media]').first().waitFor();
  await shot('reports-inbox');
});

await step('an invoice card prints its own invoice', async () => {
  await page.goto(base + '/subscription-invoices');
  await page.getByRole('heading', { name: 'Subscription Invoices', exact: true }).waitFor();
  await page.waitForTimeout(800);
  const firstRow = page.locator('tbody tr').filter({ has: page.getByRole('checkbox') }).first();
  if (await firstRow.count() === 0) { console.log('     (no invoices in the sample data, skipped)'); return; }
  await firstRow.locator('td').nth(2).click();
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
  const rows = page.locator('tbody tr').filter({ has: page.getByRole('checkbox') });
  await rows.nth(0).getByRole('checkbox').click();
  await rows.nth(1).getByRole('checkbox').click();
  await page.locator('[data-page-action-menu="Reports"]').click();
  await page.locator('[data-page-report="sales-pipeline"]').click();
  await page.waitForURL(/reports\/sales-pipeline\?records=/);
  await page.locator('[data-report-records="2"]').waitFor();
});

console.log(errors.length ? errors.join('\n') : 'no console or network errors');
await browser.close();
process.exit(failed || errors.length ? 1 : 0);
