// Extension galleries: a private NuGet feed with a token at /admin/package-feeds, "Test connection", the environment's
// extension gallery with its versions, installing from it (validation and installation happen automatically),
// publishing a new version, "Check for updates" and "Update".
// First: `FEED_PASSWORD=feed-secret node fake-feed.mjs <folder> 8098` with acme.customers.1.0.0.nupkg in the folder, and
// NEXT=<acme.customers.1.1.0.nupkg> with the version the script publishes (copied to FEED=<folder>; build it by changing
// <Version> in the sample project, not with -p:Version, which would also bump the DotFoundry.Sdk dependency). Starts
// from an environment without acme.customers or the "e2e-feed" gallery, and a folder with only 1.0.0. Screenshots in
// light mode.
import { copyFileSync } from 'node:fs';
import { basename, join } from 'node:path';
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const feedUrl = process.env.FEED_URL ?? 'http://localhost:8098/v3/index.json';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
page.setDefaultTimeout(15000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
const row = (text) => page.locator('tbody tr').filter({ hasText: text }).first();
const select = async (r) => { const box = r.getByRole('checkbox'); if ((await box.getAttribute('aria-checked')) !== 'true') await box.click(); };

await signIn(page, base);

await step('the admin center has the package feeds section', async () => {
  await page.goto(base + '/admin/package-feeds');
  await page.getByRole('heading', { level: 1, name: 'Package feeds' }).waitFor();
  await page.locator('[data-admin-section="package-feeds"]').waitFor();
});

await step('add a private feed with a token', async () => {
  await page.goto(base + '/admin/package-feeds/new');
  await page.waitForTimeout(600);
  await fillField('Url', feedUrl);
  await fillField('UserName', 'pat');
  await fillField('Password', 'wrong-token');
  await fillField('Name', 'e2e-feed');
  await page.getByText('Row created.').waitFor();
  await shot('gallery-feed-card');
});

await step('a wrong token is explained, the right one is accepted', async () => {
  await action('Test').click();
  await page.getByText(/rejected the credentials.*DF0372/).waitFor();
  await fillField('Password', 'feed-secret');
  await page.waitForTimeout(800);
  await action('Test').click();
  await page.getByText('e2e-feed answers and accepts the credentials.').waitFor();
  await page.goto(base + '/admin/package-feeds');
  await row('e2e-feed').waitFor();
  if (await page.getByText('feed-secret').count()) throw new Error('the token is shown');
  await shot('gallery-feeds');
});

await step('the environment gallery lists the extension of the feed', async () => {
  await page.goto(base + '/default/production/extension-gallery');
  await page.getByRole('heading', { level: 1, name: 'Extension gallery' }).waitFor();
  await row('acme.customers').getByText('Available', { exact: true }).waitFor();
  await shot('gallery-list');
});

await step('the card lists the versions', async () => {
  await page.goto(base + '/default/production/extension-gallery/e2e-feed/acme.customers');
  await page.locator('[data-card]').waitFor();
  await row('1.0.0').waitFor();
  await page.waitForTimeout(400);
  await shot('gallery-card');
});

await step('install from the gallery: validated and installed alone', async () => {
  await page.goto(base + '/default/production/extension-gallery');
  await select(row('acme.customers'));
  await action('Install').click();
  await page.getByText(/acme\.customers 1\.0\.0 downloaded from e2e-feed/).waitFor({ timeout: 30000 });
  await page.goto(base + '/default/production/extensions');
  await row('acme.customers').getByText('Installed', { exact: true }).waitFor({ timeout: 90000 });
  await row('acme.customers').getByText('e2e-feed').waitFor();
  await page.goto(base + '/default/production/extension-gallery');
  await row('acme.customers').getByText('Installed', { exact: true }).first().waitFor();
});

await step('a new version in the feed is found and installed with Update', async () => {
  copyFileSync(process.env.NEXT, join(process.env.FEED, basename(process.env.NEXT)));
  await page.goto(base + '/default/production/extension-gallery');
  await page.getByRole('button', { name: 'Actions' }).click();
  await page.getByRole('menuitem', { name: 'Refresh gallery' }).click();
  await page.getByText('e2e-feed: 1 extension(s).').waitFor();
  await page.keyboard.press('Escape');
  await page.goto(base + '/default/production/extensions');
  await page.getByRole('button', { name: 'Actions' }).click();
  await page.getByRole('menuitem', { name: 'Check for updates' }).click();
  await page.getByText(/Updates available: acme\.customers 1\.0\.0 → 1\.1\.0/).waitFor({ timeout: 30000 });
  await page.goto(base + '/default/production/extensions');
  await row('1.1.0').waitFor();
  await page.waitForTimeout(400);
  await shot('gallery-update-available');
  await select(row('acme.customers'));
  await action('Update').click();
  await page.getByText(/acme\.customers 1\.1\.0 downloaded from e2e-feed/).waitFor({ timeout: 30000 });
  await page.locator('tbody tr').filter({ hasText: '1.1.0' }).filter({ hasText: 'Installed' }).first().waitFor({ timeout: 90000 });
  await page.locator('tbody tr').filter({ hasText: '1.0.0' }).filter({ hasText: 'Uninstalled' }).first().waitFor();
  await shot('gallery-updated');
});

await browser.close();
for (const e of errors) console.log('ERR ', e);
if (failed || errors.length) process.exit(1);
