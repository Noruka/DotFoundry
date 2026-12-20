// Passkeys with Chromium's virtual authenticator (internal, resident keys, user verification): from My settings,
// "My passkeys" and "Add a passkey" create one with a name; the list shows it; after signing out, "Sign in with a
// passkey" signs in without email or password; deleting it from the list leaves the authenticator's passkey unusable
// (DF0554). Screenshots passkeys-*.png.
import { chromium } from 'playwright';
import { signIn, signOut } from './signin.mjs';
import { selectRow } from './rows.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(10000);
const cdp = await page.context().newCDPSession(page);
await cdp.send('WebAuthn.enable');
await cdp.send('WebAuthn.addVirtualAuthenticator', {
  options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
});
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const name = `E2E key ${Date.now()}`;
const circuit = () => page.waitForTimeout(700);

await signIn(page, base);

await step('My settings opens My passkeys and Add a passkey creates one', async () => {
  await page.goto(env + '/my-settings');
  await page.getByRole('button', { name: 'My passkeys' }).click();
  await page.waitForURL(/my-passkeys/);
  await page.getByRole('button', { name: 'Add a passkey' }).click();
  await page.waitForURL(/account\/passkeys\/new/);
  await page.getByLabel('Name').waitFor();
  await circuit();
  await page.getByLabel('Name').fill(name);
  await page.getByRole('button', { name: 'Create passkey' }).click();
  await page.getByText('Passkey added').waitFor();
  await shot('passkeys-added');
  await page.getByRole('button', { name: 'Back' }).click();
  await page.waitForURL(/my-passkeys/);
  await page.getByText(name).waitFor();
  await shot('passkeys-list');
});

await step('Sign in with a passkey needs no email or password', async () => {
  await signOut(page);
  await page.getByRole('button', { name: 'Sign in with a passkey' }).waitFor();
  await circuit();
  await shot('passkeys-login');
  await page.getByRole('button', { name: 'Sign in with a passkey' }).click();
  await page.getByRole('button', { name: 'Account' }).waitFor({ timeout: 15000 });
});

await step('a removed passkey no longer signs in', async () => {
  await page.goto(env + '/my-passkeys');
  await selectRow(page.locator('tbody tr').filter({ hasText: name }));
  await page.getByRole('button', { name: /Delete 1/ }).click();
  await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: 'Delete' }).click();
  await page.getByText('1 row deleted.').waitFor();
  await signOut(page);
  await page.getByRole('button', { name: 'Sign in with a passkey' }).waitFor();
  await circuit();
  await page.getByRole('button', { name: 'Sign in with a passkey' }).click();
  await page.getByText('DF0554').waitFor();
  await shot('passkeys-removed');
});

await browser.close();
const unexpected = errors.filter(e => !e.includes('/account/'));
if (unexpected.length) { console.log(unexpected.join('\n')); failed++; }
if (failed) { console.log(`${failed} failed`); process.exit(1); }
console.log('passkeys: all ok');
