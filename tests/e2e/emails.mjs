// Correo saliente (03/12/2026): con las muestras instaladas (install-samples.mjs), arranca un servidor SMTP falso en este
// proceso y da de alta (por psql) un buzón por defecto que apunta a él. «Send test email» manda ya un correo al
// administrador y apunta el resultado; «Send welcome email» de la cuenta NW-1010 del CRM lo encola y la bandeja lo envía en
// segundo plano (se ve como Sent; la cuenta recibe una dirección mientras dura); con el servidor rechazando destinatarios, el siguiente queda Failed con DF0247 en la vista
// *Failed* (`?Status=Failed`) y «Retry» en su ficha lo envía. Deja el buzón deshabilitado y sin ser el por defecto al terminar (se puede
// volver a pasar). Capturas emails-*.png.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import net from 'node:net';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await fn()) return; await new Promise(r => setTimeout(r, 250)); } throw new Error('timed out'); };

// Servidor SMTP mínimo: sin TLS ni autenticación; rcptReply simula un rechazo.
const received = [];
let rcptReply = '250 OK';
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
      else if (command === 'RCPT') socket.write(rcptReply + '\r\n');
      else if (command === 'DATA') { data = ''; socket.write('354 Go ahead\r\n'); }
      else if (command === 'QUIT') { socket.end('221 Bye\r\n'); }
      else socket.write('250 OK\r\n');
    }
  });
  socket.on('error', () => {});
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
const port = server.address().port;

const code = 'E2E-SMTP';
psql(`update dotfoundry.email_account set is_default = false`);
psql(`delete from dotfoundry.email_account where code = '${code}' and not exists (select 1 from dotfoundry.email_outbox o where o.account_code = '${code}')`);
psql(`insert into dotfoundry.email_account (code, name, connector, from_address, from_name, is_default, enabled, smtp_host, smtp_port, smtp_security, system_id, system_created_at, system_modified_at)
      values ('${code}', 'E2E test server', 0, 'noreply@example.com', 'DotFoundry e2e', true, true, '127.0.0.1', ${port}, 0, gen_random_uuid(), now(), now())
      on conflict (code) do update set is_default = true, enabled = true, smtp_host = '127.0.0.1', smtp_port = ${port}, smtp_security = 0`);
psql(`update northwind_crm.crm_setup set email_account = null`);
const originalEmail = psql(`select coalesce(email, '') from northwind_crm.account where no = 'NW-1010'`);
psql(`update northwind_crm.account set email = 'europe@northwind.example' where no = 'NW-1010'`);
const lastEntry = () => Number(psql(`select coalesce(max(entry_no), 0) from dotfoundry.email_outbox`));
const status = (no) => Number(psql(`select status from dotfoundry.email_outbox where entry_no = ${no}`));
const Sent = 2, Failed = 3;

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

await step('the account list and card show the mailbox', async () => {
  await page.goto(base + '/email-accounts');
  await page.getByText('E2E test server').first().waitFor();
  await shot('emails-accounts');
  await page.goto(base + '/email-accounts/' + code);
  await card().locator('#field-SmtpHost').waitFor();
  expect(!(await page.getByText('Tenant ID').isVisible()), 'the Graph group is visible for an SMTP account');
});

await step('Send test email sends now and records the result', async () => {
  const before = received.length;
  await page.getByRole('button', { name: 'Send test email' }).click();
  await until(() => received.length > before);
  expect(received.at(-1).includes('to check its settings'), 'the test email does not look right');
  await until(() => psql(`select last_test_result from dotfoundry.email_account where code = '${code}'`) !== '');
  await page.reload();
  await card().locator('#field-LastTestResult').waitFor();
  await shot('emails-account-card');
});

let welcome = 0;
await step('Send welcome email queues it and the outbox sends it', async () => {
  const before = received.length;
  welcome = lastEntry() + 1;
  await page.goto(base + '/accounts/NW-1010');
  await page.getByRole('button', { name: 'Send welcome email' }).click();
  await page.getByText(/Welcome email \d+ queued/).waitFor();
  await until(() => received.length > before);
  expect(received.at(-1).includes('Welcome to Northwind'), 'the welcome email did not arrive');
  await until(() => status(welcome) === Sent);
  await page.goto(base + '/email-outbox');
  await page.getByText('Welcome to Northwind').first().waitFor();
  await shot('emails-outbox');
});

let rejected = 0;
await step('a rejected recipient fails at once and shows in the Failed view', async () => {
  rcptReply = '550 No such user';
  rejected = lastEntry() + 1;
  await page.goto(base + '/accounts/NW-1010');
  await page.getByRole('button', { name: 'Send welcome email' }).click();
  await page.getByText(/Welcome email \d+ queued/).waitFor();
  await until(() => status(rejected) === Failed);
  // Lo mismo que la vista «Failed»: su filtro en la dirección.
  await page.goto(base + '/email-outbox?Status=Failed');
  await page.getByText('DF0247').first().waitFor();
  await shot('emails-failed');
});

await step('Retry on the entry sends it', async () => {
  rcptReply = '250 OK';
  const before = received.length;
  await page.goto(base + '/email-outbox/' + rejected);
  await card().locator('#field-LastError').waitFor();
  await shot('emails-entry');
  await page.getByRole('button', { name: 'Retry' }).click();
  await until(() => received.length > before);
  await until(() => status(rejected) === Sent);
});

await step('the administrator home shows the failed emails cue', async () => {
  await page.goto(base + '/');
  await page.getByText('Failed emails').first().waitFor();
});

psql(`update dotfoundry.email_account set is_default = false, enabled = false where code = '${code}'`);
psql(`update northwind_crm.account set email = ${originalEmail ? `'${originalEmail}'` : 'null'} where no = 'NW-1010'`);
await browser.close();
server.close();
const relevant = errors.filter(e => !e.includes('favicon'));
if (relevant.length) { failed++; console.log('errors:\n' + relevant.join('\n')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
