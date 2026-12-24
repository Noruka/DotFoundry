// Animations and save status on the CRM accounts: the Personalize panel slides out before leaving the page, and what is
// being written says so. A trigger slows the writes down so that the states can be seen; it is dropped at the end and
// the accounts get their values back.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { psql } from './db.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const cardState = (s) => page.locator(`[data-card] [data-save-state="${s}"]`).first();
const listState = (s) => page.locator(`[data-rows-save-state="${s}"]`).first();
const openList = async () => {
  await page.goto(env + '/accounts');
  await page.getByRole('columnheader', { name: 'City' }).waitFor();
  await page.waitForTimeout(600);
};
const editCity = async (index, value) => {
  await page.locator('[data-edit-cell="City"]').nth(index).click();
  const input = page.locator('[data-bb-cell-editor] input').first();
  await input.fill(value);
  await input.press('Enter');
};
const dropTrigger = () => psql('drop trigger if exists activity_slow on northwind_crm.account; drop function if exists public.activity_slow()');
// Deletes and the city "Rejected" fail after the wait.
const addTrigger = () => psql(`create or replace function public.activity_slow() returns trigger language plpgsql as $$
  begin
    perform pg_sleep(1.2);
    if tg_op = 'DELETE' then raise exception 'activity: not deleted'; end if;
    if new.city = 'Rejected' then raise exception 'activity: rejected'; end if;
    return new;
  end $$;
  create trigger activity_slow before update or delete on northwind_crm.account for each row execute function public.activity_slow()`);

await signIn(page, base);
await step('the Personalize panel slides out', async () => {
  await openList();
  await page.locator('[data-action="personalize"]').click();
  const panel = page.locator('[data-personalize]');
  await panel.waitFor();
  await page.waitForTimeout(500);
  const open = (await panel.boundingBox()).x;
  await page.evaluate(() => {
    window.positions = [];
    const sample = () => {
      const panel = document.querySelector('[data-personalize]');
      if (!panel) return;
      window.positions.push(panel.getBoundingClientRect().x);
      requestAnimationFrame(sample);
    };
    sample();
  });
  await page.keyboard.press('Escape');
  await panel.waitFor({ state: 'detached' });
  const positions = await page.evaluate(() => window.positions);
  expect(positions.some(x => x > open + 20), 'the panel left without moving');
});

dropTrigger();
psql('drop table if exists public.activity_backup; create table public.activity_backup as select system_id, city from northwind_crm.account');
addTrigger();
try {
  await step('the card says it is saving on Back', async () => {
    await page.goto(env + '/accounts/NW-1010');
    const city = page.getByLabel('City').first();
    await city.waitFor();
    await page.waitForTimeout(600);
    await city.fill('Activity');
    await city.press('Tab');
    await cardState('pending').waitFor();
    await page.getByRole('button', { name: 'Back', exact: true }).click();
    await cardState('saving').waitFor({ timeout: 1000 });
    await shot('activity-card-saving');
    await page.waitForURL(/accounts$/);
  });
  await step('the list says pending, saving and saved', async () => {
    await openList();
    await page.locator('[data-toggle="edit"]').first().click();
    await page.waitForTimeout(500);
    await editCity(0, 'Activity list');
    await listState('pending').waitFor();
    await page.locator('[data-edit-cell="City"]').nth(2).click();
    await listState('saving').waitFor({ timeout: 1000 });
    await shot('activity-list-saving');
    await listState('saved').waitFor();
    await page.keyboard.press('Escape');
  });
  await step('a rejected row says it is not saved', async () => {
    await editCity(0, 'Rejected');
    await page.locator('[data-edit-cell="City"]').nth(2).click();
    await listState('error').waitFor();
    await editCity(0, 'Accepted');
    await page.locator('[data-toggle="edit"]').first().click();
    await listState('saved').waitFor();
  });
  await step('Delete shows a spinner while it runs', async () => {
    await openList();
    await page.getByRole('row').nth(3).click();
    await page.getByRole('button', { name: /^Delete/ }).first().click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
    await page.locator('[data-busy]').first().waitFor({ timeout: 1000 });
    await page.locator('[data-busy]').first().waitFor({ state: 'detached' });
  });
} finally {
  dropTrigger();
  psql('update northwind_crm.account a set city = b.city from public.activity_backup b where b.system_id = a.system_id and a.city is distinct from b.city; drop table public.activity_backup');
}

await browser.close();
if (errors.length) { console.log('ERRORS:\n' + errors.join('\n')); process.exit(1); }
console.log('activity: all good');
