// Sign-in Settings in the Admin center: turning passkeys off hides "Sign in with a passkey"; requiring two-step
// verification for staff makes the administrator set it up on the sign-in screen (QR code, first code, recovery codes)
// before going on. Everything is put back at the end. Screenshots sign-in-settings-*.png.
import { chromium } from 'playwright';
import crypto from 'node:crypto';
import { admin, signIn, signOut } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const circuit = () => page.waitForTimeout(700);

// RFC 6238, what an authenticator app shows for a base32 key.
const totp = (key) => {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of key.replace(/\s/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const bytes = Buffer.from(bits.match(/.{8}/g).map(b => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const hash = crypto.createHmac('sha1', bytes).update(counter).digest();
  const offset = hash[hash.length - 1] & 0x0f;
  return String((hash.readUInt32BE(offset) & 0x7fffffff) % 1000000).padStart(6, '0');
};

/** Sets a switch of the card by its label. */
const setSwitch = async (label, on) => {
  const field = page.getByRole('switch', { name: label });
  if ((await field.getAttribute('aria-checked')) !== String(on)) {
    await field.click();
    await page.waitForTimeout(1200);
  }
  if ((await field.getAttribute('aria-checked')) !== String(on)) throw new Error(`${label} did not change`);
};
// The card writes its changes on leaving it, so "Back" saves them.
const leaveSettings = async () => {
  await page.getByRole('button', { name: 'Back' }).click();
  await page.waitForURL(url => !url.pathname.endsWith('/sign-in-settings'));
  await page.waitForTimeout(500);
};
const openSettings = async () => {
  await page.goto(base + '/admin/sign-in-settings');
  await page.getByRole('switch', { name: 'Allow Passkeys' }).waitFor();
  await circuit();
};

await signIn(page, base);

await step('turning passkeys off hides them on the sign-in screen', async () => {
  await openSettings();
  await setSwitch('Allow Passkeys', false);
  await shot('sign-in-settings-card');
  await leaveSettings();
  await signOut(page);
  await circuit();
  await page.waitForTimeout(1000);
  if (await page.getByRole('button', { name: 'Sign in with a passkey' }).count()) throw new Error('the passkey button is still offered');
  await signIn(page, base);
  await openSettings();
  await setSwitch('Allow Passkeys', true);
  await leaveSettings();
});

await step('staff without two-step verification set it up at sign-in', async () => {
  await openSettings();
  await setSwitch('Require Two-Step Verification for Staff', true);
  await leaveSettings();
  await signOut(page);
  await page.getByLabel('Email').waitFor();
  await page.waitForTimeout(700);
  await page.getByLabel('Email').fill(admin.email);
  await page.getByLabel('Password').fill(admin.password);
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.getByText('Set up two-step verification').waitFor();
  await shot('sign-in-settings-setup');
  const key = await page.locator('main').getByText(/^([a-z2-7]{4} )+[a-z2-7]{1,4}$/).innerText();
  await page.getByLabel('Verification code').fill(totp(key));
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: 'Verify' }).click();
  await page.getByText('Recovery codes').waitFor();
  await shot('sign-in-settings-recovery');
  await page.getByRole('button', { name: 'Continue' }).click();
  await page.getByRole('button', { name: 'Account' }).waitFor({ timeout: 15000 });
});

// Back to how it was: the requirement off, then two-step verification off for the development user.
await step('settings and the administrator are put back', async () => {
  await openSettings();
  await setSwitch('Require Two-Step Verification for Staff', false);
  await leaveSettings();
  await page.goto(env + '/my-settings');
  await page.getByRole('button', { name: 'Actions' }).click();
  await page.getByRole('menuitem', { name: 'Two-step verification' }).hover();
  await page.getByRole('menuitem', { name: 'Turn off two-step verification' }).click();
  const dialog = page.locator('[role="dialog"], [role="alertdialog"]');
  await dialog.getByRole('button').filter({ hasNotText: 'Cancel' }).last().click();
  await page.waitForTimeout(1000);
  await signOut(page);
  await signIn(page, base);
});

await browser.close();
const unexpected = errors.filter(e => !e.includes('/account/'));
if (unexpected.length) { console.log(unexpected.join('\n')); failed++; }
if (failed) { console.log(`${failed} failed`); process.exit(1); }
console.log('sign-in-settings: all ok');
