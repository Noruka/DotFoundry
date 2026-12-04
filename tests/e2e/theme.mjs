import { chromium } from 'playwright';
import { signIn } from './signin.mjs';

// Theme screenshots in light and dark: home, list, card, Ctrl+K palette and extensions. Fails on any console error.
// Run smoke.mjs first; it leaves customers in acme_customers.customer.
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const errors = [];
let failed = false;
for (const dark of [false, true]) {
  const mode = dark ? 'dark' : 'light';
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1366, height: 860 } });
  await signIn(page, base); // the platform requires a session
  page.setDefaultTimeout(8000);
  page.on('console', m => { if (m.type() === 'error') errors.push(`${mode} console: ${m.text()}`); });
  page.on('pageerror', e => errors.push(`${mode} pageerror: ${e.message}`));
  // Same key ThemeService stores (bb-theme); theme-init.js applies it before the first render.
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  const shot = (name) => page.screenshot({ path: `${out}/theme-${name}-${mode}.png` });
  const step = async (name, fn) => { try { await fn(); console.log('ok  ', mode, name); } catch (e) { failed = true; console.log('FAIL', mode, name, e.message.split('\n')[0]); await shot('fail-' + name); } };

  await step('home', async () => { await page.goto(base + '/'); await page.getByRole('heading', { level: 1 }).waitFor(); await page.waitForTimeout(800); await shot('home'); });
  await step('palette', async () => {
    await page.keyboard.press('Control+K');
    const dialog = page.getByRole('dialog');
    await dialog.waitFor(); await page.waitForTimeout(500);
    // The dialog must have an opaque background; without theme.css it rendered transparent over the overlay.
    const bg = await dialog.evaluate(e => getComputedStyle(e).backgroundColor);
    if (bg === 'rgba(0, 0, 0, 0)' || bg === 'transparent') throw new Error('command dialog has no background: ' + bg);
    const overlay = await page.evaluate(() => { const o = document.querySelector('.blazorblueprint-portal [data-state=open]:not([role])'); if (!o) return null; const cs = getComputedStyle(o); return { bg: cs.backgroundColor, opacity: cs.opacity, z: cs.zIndex }; });
    console.log('    overlay', JSON.stringify(overlay), 'dialog bg', bg);
    await page.keyboard.type('cust');
    await page.waitForTimeout(400);
    await shot('palette');
    await page.keyboard.press('Escape');
    await dialog.waitFor({ state: 'detached' });
  });
  await step('list', async () => { await page.goto(base + '/customers'); await page.getByRole('heading', { name: 'Customers' }).waitFor(); await page.waitForTimeout(1500); await shot('list'); });
  await step('card', async () => {
    // Clicking the row only selects it: the card opens from the key link, at its own address.
    await page.getByRole('row').nth(1).locator('td').nth(1).getByText(/\S/).first().click();
    await page.locator('[data-card] #field-No').waitFor(); await page.waitForTimeout(600);
    await shot('card');
  });
  await step('extensions', async () => { await page.goto(base + '/extensions'); await page.getByRole('heading', { name: 'Extensions', level: 1 }).waitFor(); await page.waitForTimeout(1000); await shot('extensions'); });
  await page.close();
}
await browser.close();
if (errors.length) { console.log('ERRORS'); for (const e of errors) console.log(' ', e); failed = true; }
process.exit(failed ? 1 : 0);
