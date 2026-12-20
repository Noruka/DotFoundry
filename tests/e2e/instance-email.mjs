// Instance email and account recovery: starts a fake SMTP server in this process and points the instance email account
// (control plane, code SYSTEM) at it with psql. The Admin center *Instance Email* card shows it and "Send test email"
// sends at once; a staff change to the English password reset template is used by the next reset email. A user created
// without a password gets a welcome link, chooses a password with it and signs in; "Forgot your password?" sends a reset
// link that works once. Leaves the account disabled and the template restored at the end (the script can be rerun).
// Screenshots instance-email-*.png.
import { chromium } from 'playwright';
import net from 'node:net';
import { psql, platformDb } from './db.mjs';
import { signIn, signOut } from './signin.mjs';
import { createUser } from './platform.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };

// Minimal SMTP server: no TLS or authentication.
const received = [];
const server = net.createServer(socket => {
  socket.setEncoding('utf8');
  let buffer = '', data = null;
  socket.write('220 fake.test ESMTP\r\n');
  socket.on('data', chunk => {
    buffer += chunk;
    let i;
    while ((i = buffer.indexOf('\r\n')) >= 0) {
      const line = buffer.slice(0, i); buffer = buffer.slice(i + 2);
      if (data !== null) {
        if (line === '.') { received.push(data); data = null; socket.write('250 Queued\r\n'); }
        else data += line + '\n';
        continue;
      }
      const command = line.split(' ')[0].toUpperCase();
      if (command === 'EHLO') socket.write('250-fake.test\r\n250 8BITMIME\r\n');
      else if (command === 'DATA') { data = ''; socket.write('354 Go ahead\r\n'); }
      else if (command === 'QUIT') { socket.end('221 Bye\r\n'); }
      else socket.write('250 OK\r\n');
    }
  });
  socket.on('error', () => {});
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
const port = server.address().port;

// The text of a received email with its quoted-printable or base64 parts decoded.
const decode = (raw) => {
  let text = raw.replace(/=\n/g, '').replace(/=([0-9A-F]{2})/g, (_, h) => String.fromCharCode(parseInt(h, 16)));
  for (const block of raw.split(/\n\n/)) {
    const compact = block.replace(/\n/g, '');
    if (/^[A-Za-z0-9+/=]{40,}$/.test(compact)) text += '\n' + Buffer.from(compact, 'base64').toString('utf8');
  }
  return text;
};
const linkIn = (raw) => {
  const match = decode(raw).match(/href="(https?:\/\/[^"]*\/account\/reset-password\?[^"]+)"/);
  expect(match, 'the email has no password link');
  return match[1].replace(/&amp;/g, '&');
};
const mailTo = async (address, after) => {
  await until(() => received.slice(after).some(m => m.includes(address)));
  return received.slice(after).find(m => m.includes(address));
};

psql(`insert into dotfoundry.email_account (code, name, connector, from_address, from_name, is_default, enabled, smtp_host, smtp_port, smtp_security, max_per_minute, system_id, system_created_at, system_modified_at)
      values ('SYSTEM', 'Instance email', 0, 'noreply@example.com', 'DotFoundry', true, true, '127.0.0.1', ${port}, 0, 0, gen_random_uuid(), now(), now())
      on conflict (code) do update set enabled = true, smtp_host = '127.0.0.1', smtp_port = ${port}, smtp_security = 0, from_address = 'noreply@example.com'`, platformDb);
psql(`delete from dotfoundry_control.system_email_template`, platformDb);

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const card = () => page.locator('[data-card]').first();

await step('the Instance Email card shows the account and sends a test email', async () => {
  await page.goto(base + '/admin/instance-email');
  await card().locator('#field-SmtpHost').waitFor();
  expect(await card().locator('#field-SmtpHost').inputValue() === '127.0.0.1', 'the server is not shown');
  const before = received.length;
  await page.getByRole('button', { name: 'Send test email' }).click();
  await until(() => received.length > before);
  await shot('instance-email-card');
});

await step('staff change the English password reset template', async () => {
  await page.goto(base + '/admin/system-email-templates');
  await page.getByText('Password reset').first().waitFor();
  await shot('instance-email-templates');
  await page.goto(base + '/admin/system-email-templates/PasswordReset/en');
  const subject = card().locator('#field-Subject');
  await subject.waitFor();
  await subject.fill('E2E reset for {{InstanceName}}');
  await subject.press('Tab');
  // Changes are written on leaving the card.
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await until(() => psql(`select count(*) from dotfoundry_control.system_email_template where code = 'PasswordReset' and language = 'en'`, platformDb) === '1');
  await shot('instance-email-template-card');
});

const user = { email: `recover-${Date.now()}@example.com`, name: 'Recover Me', password: '' };
await step('a user created without a password gets a welcome link', async () => {
  const before = received.length;
  await createUser(page, base, user, []);
  const mail = await mailTo(user.email, before);
  const link = linkIn(mail);
  await signOut(page);
  await page.goto(link);
  // The screen is interactive: input typed before the circuit connects is lost.
  await page.getByLabel('New password', { exact: true }).waitFor();
  await page.waitForTimeout(700);
  await page.getByLabel('New password', { exact: true }).fill('Welcome-password-1');
  await page.getByLabel('Repeat the new password').fill('Welcome-password-1');
  await page.waitForTimeout(400);
  await shot('instance-email-welcome');
  await page.getByRole('button', { name: 'Save password' }).click();
  await page.getByText('Your password is ready').waitFor();
  user.password = 'Welcome-password-1';
  await signIn(page, base, user);
  await signOut(page);
});

await step('"Forgot your password?" sends a reset link that works once', async () => {
  const before = received.length;
  await page.goto(base + '/account/login');
  await page.getByRole('button', { name: 'Forgot your password?' }).click();
  await page.waitForURL(/forgot-password/);
  await page.getByLabel('Email').waitFor();
  await page.waitForTimeout(700);
  await page.getByLabel('Email').fill(user.email);
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: 'Send link' }).click();
  await page.getByText('Check your email').waitFor();
  await shot('instance-email-forgot');
  const mail = await mailTo(user.email, before);
  expect(decode(mail).includes('E2E reset for'), 'the reset email does not use the changed template');
  const link = linkIn(mail);
  await page.goto(link);
  // The screen is interactive: input typed before the circuit connects is lost.
  await page.getByLabel('New password', { exact: true }).waitFor();
  await page.waitForTimeout(700);
  await page.getByLabel('New password', { exact: true }).fill('Reset-password-12');
  await page.getByLabel('Repeat the new password').fill('Reset-password-12');
  await page.waitForTimeout(400);
  await page.getByRole('button', { name: 'Save password' }).click();
  await page.getByText('Your password is ready').waitFor();
  user.password = 'Reset-password-12';
  await page.goto(link);
  await page.getByText('DF0552').waitFor();
  await shot('instance-email-used-link');
  await signIn(page, base, user);
});

psql(`update dotfoundry.email_account set enabled = false where code = 'SYSTEM'`, platformDb);
psql(`delete from dotfoundry_control.system_email_template`, platformDb);
await browser.close();
server.close();
const unexpected = errors.filter(e => !e.includes('/account/'));
if (unexpected.length) { console.log(unexpected.join('\n')); failed++; }
if (failed) { console.log(`${failed} failed`); process.exit(1); }
console.log('instance-email: all ok');
