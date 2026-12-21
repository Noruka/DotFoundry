import { chromium } from 'playwright';
import { signIn, signOut, admin } from './signin.mjs';
import { createPermissionSet, createRole, createUser, createApiClient } from './platform.mjs';
import { psql, platformDb } from './db.mjs';
const base = 'https://localhost:7501';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
// Expected 401: the API and /jobs without a session; any other 4xx/5xx is a failure.
page.on('response', r => { if (r.status() >= 400 && !(r.status() === 401 && /\/(api|jobs|connect)/.test(r.url()))) errors.push(`http ${r.status()} ${r.url()}`); });
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const stamp = Date.now().toString(36);
const reader = { email: `reader-${stamp}@example.com`, password: 'Reader1234567', name: 'Rita Reader' };
// Leftovers from previous runs (readers, roles and permission sets with their stamp): with more than one page of
// permission sets, the new one would not show on the first page.
psql(`delete from dotfoundry_security."user" where "Email" like 'reader-%@example.com'; delete from dotfoundry_security.role where "Name" like 'Readers %'; delete from dotfoundry_security.permission_set where "Code" like 'READ-%' and not "IsSystem"`, platformDb);
await step('anonymous is sent to sign in', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Sign in' }).waitFor();
  if (!page.url().includes('/account/login')) throw new Error('not at login: ' + page.url());
  await shot('auth-01-login');
});
await step('wrong password is rejected', async () => {
  await page.getByLabel('Email').fill(admin.email);
  await page.getByLabel('Password').fill('nope-nope');
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.getByText('The email or the password is not right.').waitFor();
});
await step('sign in as administrator returns to the page asked', async () => {
  await page.getByLabel('Password').fill(admin.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  if (!page.url().endsWith('/customers')) throw new Error('return url lost: ' + page.url());
});
await step('user menu shows name and roles; system pages are in the palette', async () => {
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByText('Administrator').first().waitFor();
  await shot('auth-02-user-menu');
  await page.keyboard.press('Escape');
  await page.keyboard.press('Control+K');
  await page.getByPlaceholder('Type a page name or a command…').fill('users');
  await page.getByRole('option', { name: /^Users/ }).first().waitFor();
  await page.keyboard.press('Escape');
});
await step('jobs dashboard opens for an administrator', async () => {
  const r = await page.request.get(base + '/jobs');
  if (r.status() !== 200) throw new Error('jobs status ' + r.status());
});
await step('create a read-only permission set', async () => {
  await createPermissionSet(page, base, `READ-${stamp}`.toUpperCase(), 'Read customers', [
    { type: 'Table', object: 'acme_customers.customer', caption: 'Customer', permissions: ['Read'] },
    { type: 'Page', object: 'Acme.Customers.CustomerList', caption: 'Customers', permissions: ['Execute'] },
  ]);
  await shot('auth-03-permission-set');
});
await step('create a role with that set', async () => {
  await createRole(page, base, `Readers ${stamp}`, [`READ-${stamp}`.toUpperCase()]);
  await shot('auth-04-roles');
});
await step('create a user with the role', async () => {
  await createUser(page, base, reader, [`Readers ${stamp}`]);
  // With no code typed, one is suggested from the email.
  if ((await page.locator('#field-UserCode').inputValue()) !== reader.email.split('@')[0].toUpperCase()) throw new Error('no user code proposed');
  await shot('auth-05-users');
});
let credentials, token;
await step('create an M2M client and read its secret once', async () => {
  credentials = await createApiClient(page, base, `Integration ${stamp}`, [`Readers ${stamp}`]);
  if (!credentials.secret || credentials.secret.length < 20) throw new Error('secret not shown');
  await shot('auth-06-client-secret');
  // On reopening, the secret is no longer shown.
  await page.reload();
  await page.locator('#field-ClientId').waitFor();
  await page.waitForTimeout(600);
  if (await page.locator('#field-Secret').count()) throw new Error('secret shown again');
});
await step('client credentials token reaches /api/me with the role permissions', async () => {
  const body = new URLSearchParams({ grant_type: 'client_credentials', client_id: credentials.id, client_secret: credentials.secret, scope: 'dotfoundry' });
  const response = await page.request.post(base + '/connect/token', { form: Object.fromEntries(body) });
  if (response.status() !== 200) throw new Error('token ' + response.status() + ' ' + await response.text());
  const { access_token } = await response.json();
  token = access_token;
  const me = await page.request.get(base + '/api/me', { headers: { Authorization: 'Bearer ' + access_token } });
  if (me.status() !== 200) throw new Error('me ' + me.status());
  const json = await me.json();
  if (!json.roles.includes(`Readers ${stamp}`)) throw new Error('roles: ' + JSON.stringify(json.roles));
  if (json.isSuper) throw new Error('client should not be super');
  if (!json.tables.some(t => t.name === 'acme_customers.customer') || json.tables.length !== 1) throw new Error('tables: ' + JSON.stringify(json.tables));
  const wrong = await page.request.post(base + '/connect/token', { form: { grant_type: 'client_credentials', client_id: credentials.id, client_secret: 'bad', scope: 'dotfoundry' } });
  if (wrong.status() === 200) throw new Error('bad secret accepted');
  const noToken = await page.request.get(base + '/api/me', { headers: { Authorization: 'Bearer nope' } });
  if (noToken.status() !== 401) throw new Error('garbage token status ' + noToken.status());
});
await step('M2M clients only use client_credentials; the web signs in with code and PKCE', async () => {
  const code = await page.request.post(base + '/connect/token', { form: { grant_type: 'authorization_code', client_id: credentials.id, client_secret: credentials.secret, code: 'x', redirect_uri: 'https://example.test/cb' } });
  if (code.status() !== 400) throw new Error('authorization_code status ' + code.status());
  const refresh = await page.request.post(base + '/connect/token', { form: { grant_type: 'refresh_token', client_id: credentials.id, client_secret: credentials.secret, refresh_token: 'x' } });
  if (refresh.status() !== 400) throw new Error('refresh_token status ' + refresh.status());
  // An M2M client cannot use /connect/authorize, and the web client cannot redirect anywhere but itself.
  const m2m = await page.request.get(base + '/connect/authorize?response_type=code&scope=openid&code_challenge_method=S256&code_challenge=' + 'a'.repeat(43) + '&redirect_uri=https%3A%2F%2Fexample.test%2Fcb&client_id=' + credentials.id, { maxRedirects: 0 });
  if (m2m.status() !== 400) throw new Error('authorize with an M2M client: ' + m2m.status());
  const foreign = await page.request.get(base + '/connect/authorize?response_type=code&scope=openid&code_challenge_method=S256&code_challenge=' + 'a'.repeat(43) + '&redirect_uri=https%3A%2F%2Fevil.test%2Fsignin-oidc&client_id=dotfoundry-web', { maxRedirects: 0 });
  if (foreign.status() !== 400) throw new Error('authorize to another site: ' + foreign.status());
  const plain = await page.request.get(base + '/connect/authorize?response_type=code&scope=openid&code_challenge_method=plain&code_challenge=' + 'a'.repeat(43) + '&redirect_uri=' + encodeURIComponent(base + '/signin-oidc') + '&client_id=dotfoundry-web', { maxRedirects: 0 });
  if (plain.status() !== 400) throw new Error('PKCE plain accepted: ' + plain.status());
  const discovery = await (await page.request.get(base + '/.well-known/openid-configuration')).json();
  if (discovery.grant_types_supported.join() !== 'client_credentials,authorization_code') throw new Error('grants: ' + discovery.grant_types_supported);
  if (discovery.code_challenge_methods_supported.join() !== 'S256') throw new Error('PKCE methods: ' + discovery.code_challenge_methods_supported);
  const jwks = await (await page.request.get(discovery.jwks_uri)).json();
  if (!jwks.keys?.length) throw new Error('no signing keys');
  // The access token is a signed (not encrypted) JWT validated with those keys.
  const header = JSON.parse(Buffer.from(token.split('.')[0], 'base64url').toString());
  const payload = JSON.parse(Buffer.from(token.split('.')[1], 'base64url').toString());
  if (token.split('.').length !== 3 || header.alg !== 'RS256' || !jwks.keys.some(k => k.kid === header.kid)) throw new Error('not a signed JWT: ' + JSON.stringify(header));
  if (payload.iss !== base + '/' || payload['dotfoundry:client_id'] !== credentials.id) throw new Error('claims: ' + JSON.stringify(payload));
});
await step('sign out', async () => { await signOut(page); });
await step('reader sees only what the role allows', async () => {
  await signIn(page, base, reader);
  await page.goto(base + '/');
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByText(reader.name).first().waitFor();
  if (await page.getByRole('menuitem', { name: 'Manage environments' }).count()) throw new Error('admin menu visible to a reader');
  await page.keyboard.press('Escape');
  if (await page.getByRole('link', { name: 'Manage extensions' }).count()) throw new Error('Manage extensions visible to a reader');
  await page.getByRole('button', { name: 'Search pages' }).click();
  const search = page.getByPlaceholder('Type a page name or a command…');
  // The palette lists pages only once something is typed.
  await search.fill('Customers');
  await page.getByRole('option', { name: /^Customers Acme Customers$/ }).waitFor();
  await search.fill('scroll');
  await page.waitForTimeout(400);
  if (await page.getByRole('option', { name: /scroll/i }).count()) throw new Error('scroll list visible without permission');
  await search.fill('Users');
  await page.waitForTimeout(400);
  if (await page.getByRole('option', { name: /Users/ }).count()) throw new Error('system pages visible to a reader');
  await search.fill('Customers');
  await shot('auth-07-reader-palette');
  await page.keyboard.press('Escape');
});
await step('reader can list but not create or delete', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForTimeout(1200);
  if (await page.getByRole('button', { name: 'New', exact: true }).count()) throw new Error('New visible without insert');
  if (await page.getByRole('button', { name: /^Delete/ }).count()) throw new Error('Delete visible without permission');
  if (await page.getByRole('button', { name: 'Edit list' }).count()) throw new Error('Edit list visible without modify');
  await shot('auth-08-reader-list');
});
await step('reader cannot open a page without execute', async () => {
  await page.goto(base + '/customers-scroll');
  await page.getByText('No permission to open').waitFor();
  await shot('auth-09-reader-denied');
});
await step('reader cannot open system pages or the jobs dashboard', async () => {
  await page.goto(base + '/users');
  await page.getByText('No permission to open').waitFor();
  await page.goto(base + '/system/users');   // the old address leads to the same page
  await page.getByText('No permission to open').waitFor();
  const r = await page.request.get(base + '/jobs', { maxRedirects: 0 });
  if (r.status() !== 302 && r.status() !== 403) throw new Error('jobs status for reader ' + r.status());
});
await step('sign out as reader', async () => { await signOut(page); });

await browser.close();
if (errors.length) { console.log('\nERRORS:\n' + errors.join('\n')); process.exit(1); }
console.log('\nall good');
