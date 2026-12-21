// Instance branding from the Admin center: name, icon and primary color change the header, the tab icon and the theme
// without redeploying; a bad icon or theme variable is rejected next to its field; "Reset to defaults" puts the host
// configuration back. Starts from the development host (no samples needed) and leaves the branding empty.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); await page.waitForTimeout(600); };
const primary = () => page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--primary').trim());
// Apply reloads the page: wait for the new document, not the card that is still on screen.
const apply = async () => {
  await Promise.all([page.waitForEvent('framenavigated'), page.locator('[data-page-action="Apply"]').click()]);
  await page.waitForLoadState('load');
  await page.locator('[data-card]').waitFor();
};

await signIn(page, base);
// The diagram assets are not served by a host started from its build output; that is not this walkthrough's concern.
page.on('console', m => { if (m.type() === 'error' && !m.text().includes('Z.Blazor.Diagrams')) errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });

await step('Branding is in the admin center sidebar and shows the configuration', async () => {
  await page.goto(base + '/admin/environments');
  await page.locator('[data-admin-section="branding"]').click();
  await page.waitForURL(/\/admin\/branding/);
  if (await page.locator('#field-ConfiguredAppName').inputValue() !== 'DotFoundry') throw new Error('configured name not shown');
  await page.locator('#field-PrimaryColor [data-color-empty]').waitFor();
});

// The card saves when it is left or an action runs: Apply saves first, so a bad value stops it with the error.
await step('an icon that does not exist is rejected', async () => {
  await fillField('Icon', 'no-such-icon');
  await page.locator('[data-page-action="Apply"]').click();
  await page.getByText('is not a Lucide icon').first().waitFor();
  await fillField('Icon', 'rocket');
});

await step('a theme variable outside :root and .dark is rejected', async () => {
  await fillField('ThemeVariables', 'body { color: red; }');
  await page.locator('[data-page-action="Apply"]').click();
  await page.getByText('Only :root and .dark blocks are accepted').first().waitFor();
  await fillField('ThemeVariables', ':root { --chart-2: #0f766e; }');
});

await step('name, primary color and variables apply after Apply', async () => {
  await fillField('AppName', 'Fabrikam Cloud');
  await page.locator('#field-PrimaryColor button').first().click();
  const hex = page.getByRole('dialog').locator('input[placeholder="#000000"]');
  await hex.fill('#1e40af'); await hex.press('Enter');
  await page.getByRole('heading', { level: 1, name: 'Branding' }).click();
  await page.waitForTimeout(800);
  await page.locator('#field-PrimaryColor [data-action="clear-color"]').waitFor();
  await apply();
  if (await primary() !== '#1e40af') throw new Error('--primary is ' + await primary());
  const chart = await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--chart-2').trim());
  if (chart !== '#0f766e') throw new Error('--chart-2 is ' + chart);
  await page.getByText('Fabrikam Cloud', { exact: true }).first().waitFor();
  await shot('branding-admin-light');
});

await step('the environment header, tab title and drawn tab icon follow', async () => {
  await page.goto(base + '/default/production/');
  await page.getByText('Fabrikam Cloud').first().waitFor();
  await page.waitForFunction(() => document.title.length > 0);
  const icon = await page.locator('link[rel="icon"][type="image/svg+xml"]').getAttribute('href');
  if (!/\?v=/.test(icon)) throw new Error('icon without version: ' + icon);
  const svg = await (await page.request.get(base + icon)).text();
  if (!svg.includes('fill="#1e40af"')) throw new Error('icon not in the primary color');
  if (await primary() !== '#1e40af') throw new Error('environment --primary is ' + await primary());
  await page.waitForTimeout(500);
  await shot('branding-environment-light');
  // Dark mode is the saved preference of the theme service, read before the first paint.
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.reload();
  await page.getByText('Fabrikam Cloud').first().waitFor();
  if (!(await page.evaluate(() => document.documentElement.classList.contains('dark')))) throw new Error('not in dark mode');
  // Dark blue does not read as link text on the dark page: dark mode lightens it.
  const dark = await primary();
  if (dark === '#1e40af' || !/^#[0-9a-f]{6}$/.test(dark)) throw new Error('dark --primary is ' + dark);
  await page.waitForTimeout(500);
  await shot('branding-environment-dark');
  await page.evaluate(() => localStorage.removeItem('bb-theme'));
});

await step('Reset to defaults puts the configuration back', async () => {
  await page.goto(base + '/admin/branding');
  await page.locator('[data-card]').waitFor();
  await page.getByRole('button', { name: 'Actions' }).click();
  await page.getByRole('menuitem', { name: 'Reset to defaults' }).click();
  await Promise.all([page.waitForEvent('framenavigated'), page.getByRole('alertdialog').getByRole('button', { name: /Reset to defaults|Yes|OK|Continue/ }).click()]);
  await page.waitForLoadState('load');
  await page.locator('[data-card]').waitFor();
  if (await page.locator('#field-AppName').inputValue() !== '') throw new Error('name not cleared');
  if (await page.locator('link[href^="/branding/theme.css"]').count()) throw new Error('theme still linked');
  if (await primary() === '#1e40af') throw new Error('primary still set');
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); failed++; }
process.exit(failed ? 1 : 0);
