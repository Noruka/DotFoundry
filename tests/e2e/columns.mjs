// List column widths (with Northwind CRM installed by install-samples.mjs): at 1280 px the accounts list is wider than
// its card and scrolls horizontally instead of cutting columns; on a wide screen the columns stretch to fill the card;
// the Profiles list scrolls in a narrow window; dragging a header edge widens a column, the width survives a reload
// and "Restore default" brings the computed width back. Screenshots in light and dark.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const errors = [];
const expect = (cond, message) => { if (!cond) throw new Error(message); };

async function open(width, dark = false) {
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width, height: 900 } });
  page.setDefaultTimeout(10000);
  page.on('pageerror', e => errors.push('pageerror: ' + e.message));
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  await signIn(page, base);
  return page;
}

async function list(page, path) {
  await page.goto(env + path);
  await page.locator('table tbody tr').first().waitFor();
  await page.waitForTimeout(800);
}

// The grid's scroll container (the table's parent) and the table, measured.
const measure = (page) => page.evaluate(() => {
  const table = document.querySelector('[data-list] table');
  const box = table.parentElement;
  return { table: table.getBoundingClientRect().width, box: box.clientWidth, scroll: box.scrollWidth };
});
const columnWidth = (page, id) => page.evaluate((i) => Math.round(document.querySelector(`th[data-column-id="${i}"]`).getBoundingClientRect().width), id);

const step = async (page, name, fn) => {
  try { await fn(); console.log('ok  ', name); }
  catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await page.screenshot({ path: `${out}/fail-${name.replace(/\W+/g, '_')}.png` }); }
};

for (const dark of [false, true]) {
  const mode = dark ? 'dark' : 'light';
  const page = await open(1280, dark);
  await step(page, `accounts scroll horizontally at 1280 px (${mode})`, async () => {
    await list(page, '/accounts');
    const m = await measure(page);
    expect(m.scroll > m.box + 20, `the table should be wider than its container (${m.scroll} vs ${m.box})`);
    await page.screenshot({ path: `${out}/columns-1280-${mode}.png` });
    await page.evaluate(() => { const box = document.querySelector('[data-list] table').parentElement; box.scrollLeft = box.scrollWidth; });
    await page.waitForTimeout(300);
    const last = await page.evaluate(() => {
      const ths = [...document.querySelectorAll('[data-list] thead th[data-column-id]')];
      const box = document.querySelector('[data-list] table').parentElement.getBoundingClientRect();
      const r = ths[ths.length - 1].getBoundingClientRect();
      return { right: r.right, boxRight: box.right };
    });
    expect(last.right <= last.boxRight + 1, 'the last column should be reachable by scrolling');
    await page.screenshot({ path: `${out}/columns-1280-scrolled-${mode}.png` });
  });
  await page.close();
}

const wide = await open(2560);
await step(wide, 'columns stretch to fill a wide screen', async () => {
  await list(wide, '/accounts');
  const m = await measure(wide);
  expect(Math.abs(m.table - m.box) <= 2 && m.scroll <= m.box + 1, `the table should fill its container without scrolling (${m.table}/${m.scroll} vs ${m.box})`);
  await wide.screenshot({ path: `${out}/columns-2560-light.png` });
});
await wide.close();

const narrow = await open(900);
await step(narrow, 'profiles scroll in a narrow window', async () => {
  await list(narrow, '/profiles');
  const m = await measure(narrow);
  expect(m.scroll > m.box, `the profiles table should scroll (${m.scroll} vs ${m.box})`);
  await narrow.screenshot({ path: `${out}/columns-profiles-900-light.png` });
});
await narrow.close();

const page = await open(1280);
let initial = 0;
await step(page, 'dragging a header edge widens the column and is remembered', async () => {
  await list(page, '/accounts');
  initial = await columnWidth(page, 'Name');
  const handle = page.locator('[data-resize-handle="Name"]');
  const box = await handle.boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + 120, box.y + box.height / 2, { steps: 8 });
  await page.mouse.up();
  await page.waitForTimeout(800);
  const dragged = await columnWidth(page, 'Name');
  expect(dragged >= initial + 100, `the column should be about 120 px wider (${initial} -> ${dragged})`);
  await list(page, '/accounts');
  const reloaded = await columnWidth(page, 'Name');
  expect(Math.abs(reloaded - dragged) <= 2, `the width should survive a reload (${dragged} -> ${reloaded})`);
});
await step(page, 'restore default brings the computed width back', async () => {
  await page.locator('[data-action="personalize"]').first().click();
  await page.locator('[data-action="restore-personalization"]').click();
  await page.locator('[data-personalize]').waitFor({ state: 'detached' });
  await list(page, '/accounts');
  const restored = await columnWidth(page, 'Name');
  expect(Math.abs(restored - initial) <= 2, `the width should be the default again (${initial} vs ${restored})`);
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('columns: all green');
