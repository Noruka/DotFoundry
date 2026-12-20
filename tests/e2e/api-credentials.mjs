// Several credentials per API client: a new client gets an "Initial" credential; "New credential" asks how long it
// lasts and shows its secret once; both secrets get tokens; "Revoke" in the Credentials part stops the old secret at
// once and its token within 30 seconds (403, DF0556), while the new one keeps working. Screenshots api-credentials-*.png.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { createApiClient, clientToken } from './platform.mjs';
import { selectRow } from './rows.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const credentials = () => page.locator('[data-list="DotFoundry.Security.Platform.PlatformApiClientCredentialPart"]');
const me = (token) => page.request.get(base + '/api/me', { headers: { Authorization: 'Bearer ' + token } });

await signIn(page, base);
let first, second, oldToken;

await step('a new client has an Initial credential that gets a token', async () => {
  first = await createApiClient(page, base, `Rotation ${Date.now().toString(36)}`, []);
  await credentials().getByText('Initial', { exact: true }).waitFor();
  oldToken = await clientToken(page, base, first);
  if ((await me(oldToken)).status() !== 200) throw new Error('first token rejected');
});

await step('New credential asks the lifetime and shows the secret once', async () => {
  await page.locator('[data-page-action="NewCredential"]').first().click();
  await page.getByRole('dialog').getByText('How long does the new credential last?').waitFor();
  await page.locator('[data-question] [data-option="0"]').click();
  await page.locator('[data-question-ok]').click();
  const text = page.locator('[data-action-dialog] [data-testid="action-dialog-text"]');
  await text.waitFor();
  second = { id: first.id, secret: (await text.innerText()).trim() };
  await shot('api-credentials-secret');
  await page.locator('[data-action-dialog]').getByRole('button', { name: 'Close' }).click();
  if (second.secret.length < 20 || second.secret === first.secret) throw new Error('no new secret: ' + second.secret);
  await clientToken(page, base, second);
  await clientToken(page, base, first);
});

await step('Revoke stops the old secret and its token; the new one keeps working', async () => {
  await page.reload();
  await credentials().locator('tbody tr').filter({ hasText: 'Initial' }).waitFor();
  await selectRow(credentials().locator('tbody tr').filter({ hasText: 'Initial' }));
  await credentials().locator('[data-page-action="Revoke"]').click();
  await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: /Revoke|Yes|OK/ }).last().click();
  await credentials().locator('tbody tr').filter({ hasText: 'Initial' }).getByText('Revoked').first().waitFor();
  await shot('api-credentials-revoked');
  const refused = await page.request.post(base + '/connect/token', { form: { grant_type: 'client_credentials', client_id: first.id, client_secret: first.secret, scope: 'dotfoundry' } });
  if (refused.status() === 200) throw new Error('revoked secret still gets tokens');
  const fresh = await clientToken(page, base, second);
  if ((await me(fresh)).status() !== 200) throw new Error('new credential token rejected');
  const deadline = Date.now() + 40000;
  let status;
  while (Date.now() < deadline && (status = (await me(oldToken)).status()) === 200) await page.waitForTimeout(2000);
  if (status !== 403) throw new Error('old token status ' + status);
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); failed++; }
if (failed) { console.log(`${failed} failed`); process.exit(1); }
console.log('api-credentials: all ok');
