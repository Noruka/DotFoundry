// Oidc identity mode against the fake provider in oidc-provider.mjs, which this script starts on port 5599. The
// development host must run in Oidc mode:
//   DotFoundry__Identity__Mode=Oidc DotFoundry__Identity__Oidc__Authority=http://localhost:5599
//   DotFoundry__Identity__Oidc__ClientId=dotfoundry-web DotFoundry__Identity__Oidc__ClientSecret=fake-secret
//   DotFoundry__Identity__Oidc__DisplayName="Fake provider"
// The development administrator (admin@dotfoundry.local) is linked by verified email; a person without a user cannot
// sign in (DF0362), nor can another identity with the same email (DF0363); sign-out goes through the provider's
// end_session and returns to the screen with the provider button; the admin center shows no password but offers the
// "Unlink sign-in" action. Screenshots oidc-*.png in light mode.
// Rerunnable: the administrator stays linked to the fake provider's "fake-admin" identity (to undo, use "Unlink
// sign-in" or update dotfoundry_security."user" set "ExternalSubject" = null where "Email" = 'admin@dotfoundry.local').
import { execSync } from 'node:child_process';
import { chromium } from 'playwright';
import { startProvider } from './oidc-provider.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const provider = await startProvider();
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(15000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const account = () => page.getByRole('button', { name: 'Account' });
const choose = async (person) => {
  await page.getByRole('link', { name: `Continue as ${person}` }).click();
};

await step('without a session the app goes straight to the provider', async () => {
  await page.goto(base + '/');
  await page.waitForURL(/localhost:5599\/authorize/);
  if (!/code_challenge_method=S256/.test(page.url())) throw new Error('no PKCE S256 in ' + page.url());
  await page.getByRole('heading', { name: 'Fake provider' }).waitFor();
});

await step('the development administrator is linked by the verified e-mail', async () => {
  await choose('admin');
  await account().waitFor();
  if (!provider.log.includes('POST /token')) throw new Error('the code was not redeemed at the provider');
  await page.waitForTimeout(800);
  await shot('oidc-signed-in');
  await account().click();
  await page.getByRole('menuitem', { name: 'Switch account' }).waitFor();
  await page.keyboard.press('Escape');
});

await step('the admin center shows the link and no password field', async () => {
  const id = execSync(`psql -h localhost -U postgres -d dotfoundry -tAc "select \\"Id\\" from dotfoundry_security.\\"user\\" where \\"Email\\" = 'admin@dotfoundry.local'"`,
    { env: { ...process.env, PGPASSWORD: process.env.PGPASSWORD ?? 'postgres' } }).toString().trim();
  await page.goto(`${base}/admin/platform-users/${id}`);
  const card = page.locator('[data-card]');
  await card.waitFor();
  await card.getByText('Full name').first().waitFor();
  if (await page.locator('#field-Password').count()) throw new Error('the password field is shown with an external sign-in');
  await page.waitForTimeout(500);
  await shot('oidc-platform-user');
  await card.getByRole('button', { name: 'Actions' }).click();
  await page.getByRole('menuitem', { name: 'Unlink sign-in' }).waitFor();
  await page.keyboard.press('Escape');
});

await step('signing out ends the provider session and shows the provider button', async () => {
  const before = provider.log.length;
  await page.goto(base + '/');
  await account().click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await page.getByRole('button', { name: 'Sign in with Fake provider' }).waitFor();
  if (!provider.log.slice(before).includes('GET /logout')) throw new Error('the provider end_session was not called');
  await page.waitForTimeout(500);
  await shot('oidc-signed-out');
});

await step('a person without a user cannot sign in (DF0362)', async () => {
  await page.getByRole('button', { name: 'Sign in with Fake provider' }).click();
  await choose('stranger');
  await page.waitForURL(/\/account\/login\?failed=DF0362/);
  await page.getByText('Could not sign in').waitFor();
  await page.getByText(/ask an administrator to add you with this e-mail\. \(DF0362\)/).waitFor();
  await page.waitForTimeout(500);
  await shot('oidc-not-allowed');
});

await step('another identity with the same e-mail is not linked (DF0363)', async () => {
  await page.getByRole('button', { name: 'Try again' }).click();
  await choose('impostor');
  await page.waitForURL(/\/account\/login\?failed=DF0363/);
  await page.getByText(/linked to another sign-in/).waitFor();
});

await step('the administrator signs in again with the same identity', async () => {
  await page.getByRole('button', { name: 'Try again' }).click();
  await choose('admin');
  await account().waitFor();
});

await browser.close();
await provider.close();
// The error screen responds with 200; the expected 4xx come from the fake provider's resources, which are not watched.
const unexpected = errors.filter(e => !/favicon/.test(e));
if (unexpected.length) { console.log(unexpected.join('\n')); failed++; }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
