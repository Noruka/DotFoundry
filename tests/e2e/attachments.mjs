// Environment files on the sample helpdesk (installed by install-samples.mjs): the "Attachments" FactBox of ticket 1
// (upload two files, download them via /files/{id} with the session, delete one with confirmation), the same FactBox
// in the list following the selected row, and an agent's [Media] "Photo" field (upload an image, see it on the card and
// in the list, remove it). Leaves the data as it was. Fails on console or network errors.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const box = () => page.locator('[data-factbox="attachments"]');
// A relative page link resolved against its <base> (the environment prefix), as the browser would.
const absolute = (href) => page.evaluate(h => new URL(h, document.baseURI).href, href);
// A 1x1 pixel PNG.
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64');

await step('a ticket card attaches files and downloads them', async () => {
  await page.goto(base + '/tickets/1');
  await box().waitFor();
  await box().locator('[data-attachments]').waitFor();
  await box().locator('input[type=file]').setInputFiles([
    { name: 'e2e-notes.txt', mimeType: 'text/plain', buffer: Buffer.from('walkthrough notes') },
    { name: 'e2e-screen.png', mimeType: 'image/png', buffer: png },
  ]);
  await box().locator('[data-attachment="e2e-notes.txt"]').waitFor();
  await box().locator('[data-attachment="e2e-screen.png"]').waitFor();
  const href = await box().locator('[data-attachment="e2e-notes.txt"] [data-action="download-attachment"]').getAttribute('href');
  // Relative to the page base, so it is under the environment prefix (/default/production/files/{id}).
  if (!/^files\/[0-9a-f-]{36}$/.test(href)) throw new Error('download link: ' + href);
  const response = await page.request.get(await absolute(href));
  if (response.status() !== 200) throw new Error('download status ' + response.status());
  if (await response.text() !== 'walkthrough notes') throw new Error('download content');
  if (!/attachment; filename="?e2e-notes.txt/.test(response.headers()['content-disposition'] ?? '')) throw new Error('content-disposition: ' + response.headers()['content-disposition']);
  // The link downloads without the Blazor router intercepting it.
  const [download] = await Promise.all([page.waitForEvent('download'), box().locator('[data-attachment="e2e-notes.txt"] [data-action="download-attachment"]').click()]);
  if (download.suggestedFilename() !== 'e2e-notes.txt') throw new Error('suggested name: ' + download.suggestedFilename());
  await page.waitForTimeout(300);
  await shot('attachments-ticket-card');
});

await step('without a session the download goes to sign in', async () => {
  const href = await box().locator('[data-attachment="e2e-notes.txt"] [data-action="download-attachment"]').getAttribute('href');
  const anonymous = await browser.newContext({ ignoreHTTPSErrors: true });
  const response = await anonymous.request.get(await absolute(href), { maxRedirects: 0 });
  await anonymous.close();
  if (response.status() !== 302 || !/account\/(login|challenge)/i.test(response.headers()['location'] ?? '')) throw new Error(`anonymous download: ${response.status()} ${response.headers()['location']}`);
});

await step('the ticket list shows the attachments of the selected row', async () => {
  await page.goto(base + '/tickets');
  await page.getByRole('heading', { name: 'Tickets', exact: true }).waitFor();
  await box().getByText('Select a row').waitFor();
  const row = page.locator('tbody tr').filter({ hasText: 'Cannot export the monthly report' });
  await row.locator('td').nth(2).click();
  await box().locator('[data-attachment="e2e-notes.txt"]').waitFor();
});

await step('attachments are deleted after confirming', async () => {
  await page.goto(base + '/tickets/1');
  for (const name of ['e2e-notes.txt', 'e2e-screen.png']) {
    await box().locator(`[data-attachment="${name}"] [data-action="delete-attachment"]`).click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
    await box().locator(`[data-attachment="${name}"]`).waitFor({ state: 'detached' });
  }
  await box().getByText('No attachments.').waitFor();
});

await step('a [Media] field uploads an image to the storage and shows it', async () => {
  await page.goto(base + '/agents/EVA');
  const field = page.locator('[data-control="media"]');
  await field.waitFor();
  await field.locator('input[type=file]').setInputFiles({ name: 'eva.png', mimeType: 'image/png', buffer: png });
  const image = field.locator('img[data-media]');
  await image.waitFor();
  const src = await image.getAttribute('src');
  const response = await page.request.get(await absolute(src));
  // Without ?inline=1 every file goes as an opaque download (FileEndpoints); the browser still draws it in an <img>.
  if (response.status() !== 200) throw new Error(`image: ${response.status()}`);
  if (await image.evaluate(i => i.naturalWidth) !== 1) throw new Error('the photo is not drawn');
  await page.locator('[data-save-state="pending"]').waitFor();   // the value stays on the record; Back writes it
  await shot('attachments-agent-photo');
  await page.locator('[data-card]').getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByRole('heading', { name: 'Agents' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'EVA' }).locator('img[data-media]').waitFor();
});

await step('removing the [Media] value clears the field', async () => {
  await page.goto(base + '/agents/EVA');
  const field = page.locator('[data-control="media"]');
  await field.locator('img[data-media]').waitFor();
  await field.locator('[data-action="clear-file"]').click();
  await field.locator('img[data-media]').waitFor({ state: 'detached' });
  // Reloading from the bar writes pending changes; a full reload then verifies them.
  await page.locator('[data-card]').getByRole('button', { name: 'Reload', exact: true }).click();
  await page.locator('[data-save-state="saved"]').waitFor();
  await page.reload();
  await page.locator('[data-control="media"]').waitFor();
  if (await page.locator('[data-control="media"] img[data-media]').count()) throw new Error('the photo is still there after reload');
});

if (errors.length) { failed++; console.log('errors:\n  ' + [...new Set(errors)].join('\n  ')); }
await browser.close();
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
