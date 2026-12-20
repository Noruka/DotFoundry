// Profiles and their Role Center: a profile left over from an uninstalled extension is gone once home loads; the profile
// list and card show Role Centers by caption only, and the card picks one from a dropdown of the installed Role Centers
// (extensions included); the development administrator, platform staff and not a member of the organization, is on
// the Users page because they entered the environment; a profile chosen in "My settings" opens its Role Center at home
// and shows on the user's card; the administrator changes it from the user card and "My settings" follows. Requires
// Acme and Northwind (install-samples.mjs). Leaves profiles and the administrator's profile as they were.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { psql } from './db.mjs';
import { openRow } from './rows.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };

const adminId = () => psql(`select "Id" from dotfoundry_security."user" where "NormalizedEmail" = 'ADMIN@DOTFOUNDRY.LOCAL'`, 'dotfoundry');
const savedProfile = () => psql(`select coalesce((select profile_code from dotfoundry.user_profile where user_id = '${adminId()}'), '')`);
const card = () => page.locator('[data-card]');
const open = async (path) => { await page.goto(base + path); await card().waitFor(); await page.waitForTimeout(1500); };
// Picks an option of a searchable dropdown; the card writes it when it is left ("Back").
const choose = async (label, option) => {
  await card().getByRole('combobox', { name: label }).click();
  await page.getByRole('option', { name: option }).click();
  await page.getByText('Unsaved changes').waitFor();
};
const leave = async () => {
  await page.getByRole('button', { name: 'Back' }).click();
  await card().waitFor({ state: 'detached' }).catch(() => {});
  await page.waitForTimeout(1500);
};

psql(`insert into dotfoundry.profile (code, caption, role_center, is_default, system_id) values ('E2E GONE', 'Gone', 'Removed.Sample.GoneRoleCenter', false, gen_random_uuid()) on conflict do nothing`);
await signIn(page, base);
const originalRoleCenter = psql(`select role_center from dotfoundry.profile where code = 'NW SALES'`);
const originalProfile = savedProfile();

await step('a profile whose role center is no longer installed is removed', async () => {
  await page.goto(base + '/');
  await page.locator('[data-role-center]').waitFor();
  const left = psql(`select count(*) from dotfoundry.profile where code = 'E2E GONE'`);
  if (left !== '0') throw new Error('the orphaned profile is still there');
});

await step('the profile list shows role centers by caption', async () => {
  await page.goto(base + '/profiles');
  const row = page.locator('tbody tr').filter({ hasText: 'NW SALES' });
  await row.getByText('Sales Representative', { exact: true }).waitFor();
  if ((await page.locator('tbody').innerText()).includes('Northwind.')) throw new Error('a type name is shown');
  await shot('profiles-list');
});

await step('the profile card offers every installed role center', async () => {
  await open('/profiles/NW%20SALES');
  const box = card().getByRole('combobox', { name: 'Role Center' });
  if ((await box.innerText()).trim() !== 'Sales Representative') throw new Error('the card shows ' + await box.innerText());
  await box.click();
  await page.getByRole('option', { name: /Billing Manager/ }).waitFor();
  const options = await page.getByRole('option').allInnerTexts();
  if (options.some(o => o.includes('.'))) throw new Error('an option shows a type name: ' + options.join(' | '));
  for (const expected of ['Sales Manager', 'Platform Administrator', 'Sales Representative', 'Support Agent', 'Billing Manager'])
    if (!options.some(o => o.includes(expected))) throw new Error(`missing ${expected} in ${options.join(' | ')}`);
  // Only role centers: an ordinary page such as the customer list is not offered.
  if (options.some(o => o.includes('CustomerList'))) throw new Error('a list page is offered');
  await shot('profiles-role-center-dropdown');
  await page.getByRole('option', { name: /Support Agent/ }).click();
  await page.getByText('Unsaved changes').waitFor();
  await leave();
  const saved = psql(`select role_center from dotfoundry.profile where code = 'NW SALES'`);
  if (saved !== 'Northwind.Helpdesk.SupportAgentRoleCenter') throw new Error('saved ' + saved);
});
psql(`update dotfoundry.profile set role_center = '${originalRoleCenter}' where code = 'NW SALES'`);

await step('platform staff who entered the environment are on the Users page', async () => {
  await page.goto(base + '/users');
  const row = page.locator('tbody tr').filter({ hasText: 'admin@dotfoundry.local' });
  await row.waitFor();
  if (!(await row.innerText()).includes('No')) throw new Error('the administrator is listed as a member: ' + await row.innerText());
  const entered = psql(`select count(*) from dotfoundry.environment_user where user_id = '${adminId()}'`);
  if (entered !== '1') throw new Error('environment_user rows: ' + entered);
  await shot('profiles-users-list');
});

await step('"My settings" changes the profile and home follows', async () => {
  await open('/my-settings');
  await choose('Profile', /Sales Manager/);
  await shot('profiles-my-settings');
  await leave();
  if (savedProfile() !== 'SALES MANAGER') throw new Error('saved ' + savedProfile());
  await page.goto(base + '/');
  await page.locator('[data-role-center]').waitFor();
  await page.getByRole('heading', { level: 1, name: 'Sales Manager' }).waitFor();
});

await step('the user card shows and changes the same profile', async () => {
  await page.goto(base + '/users');
  await page.locator('tbody tr').filter({ hasText: 'admin@dotfoundry.local' }).waitFor();
  await page.waitForTimeout(1500);
  await openRow(page.locator('tbody tr').filter({ hasText: 'admin@dotfoundry.local' }));
  await card().waitFor();
  await page.waitForTimeout(1500);
  const profile = card().getByRole('combobox', { name: 'Profile' });
  if (!(await profile.innerText()).includes('Sales Manager')) throw new Error('card shows ' + await profile.innerText());
  await choose('Profile', /Platform Administrator/);
  await shot('profiles-user-card');
  await leave();
  if (savedProfile() !== 'ADMINISTRATOR') throw new Error('saved ' + savedProfile());
  await open('/my-settings');
  if (!(await card().getByRole('combobox', { name: 'Profile' }).innerText()).includes('Platform Administrator')) throw new Error('"My settings" did not follow');
});

if (originalProfile) psql(`insert into dotfoundry.user_profile (user_id, profile_code) values ('${adminId()}', '${originalProfile}') on conflict (user_id) do update set profile_code = excluded.profile_code`);
else psql(`delete from dotfoundry.user_profile where user_id = '${adminId()}'`);

if (errors.length) { failed++; console.log('FAIL browser errors\n  ' + errors.join('\n  ')); }
await browser.close();
process.exit(failed ? 1 : 0);
