// Las API OData (páginas API de Northwind.Crm) con el token de un cliente M2M: consultas, escritura con etag, acciones,
// permisos, $batch y suscripciones a cambios (webhooks) con un receptor local (el host de desarrollo admite redes privadas).
import { chromium } from 'playwright';
import http from 'node:http';
import { signIn } from './signin.mjs';
import { createApiClient, clientToken, createRole } from './platform.mjs';
const base = 'https://localhost:7501';
const api = base + '/default/production/api/northwind/crm/v1.0';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const stamp = Date.now().toString(36);
const expect = (cond, message) => { if (!cond) throw new Error(message); };

// Un cliente M2M con un rol, creado en su página; devuelve su token.
const client = async (name, role) => clientToken(page, base, await createApiClient(page, base, name, [role]));
const call = (token, method, path, data, headers = {}) => page.request.fetch(api + path, {
  method, data, headers: { Authorization: 'Bearer ' + token, ...headers },
});

await signIn(page, base);
let writer, reader, company;
await step('create a full and a read-only M2M client', async () => {
  writer = await client(`OData ${stamp}`, 'Administrator');
  await createRole(page, base, `CRM readers ${stamp}`, ['NW-CRM-READ']);
  reader = await client(`OData reader ${stamp}`, `CRM readers ${stamp}`);
});
await step('without a token the API answers 401', async () => {
  const r = await page.request.get(api + '/companies', { headers: { Cookie: '' } , maxRedirects: 0 });
  expect(r.status() === 401, 'status ' + r.status());
});
await step('service document, $metadata and companies', async () => {
  const doc = await (await call(writer, 'GET', '/')).json();
  expect(doc.value.map(v => v.name).join() === 'companies,accounts,contacts,opportunities', JSON.stringify(doc.value));
  const metadata = await call(writer, 'GET', '/$metadata');
  expect((await metadata.text()).includes('<Action Name="markWon" IsBound="true">'), 'markWon missing');
  const companies = await (await call(writer, 'GET', '/companies')).json();
  company = `/companies(${companies.value.find(c => c.name === 'Main').id})`;
});
await step('query with $filter, $orderby, $select, $count and $expand', async () => {
  const r = await call(writer, 'GET', `${company}/accounts?$filter=startswith(number,'NW-10')&$orderby=number&$select=number,displayName&$count=true&$expand=contacts`);
  expect(r.status() === 200, 'status ' + r.status());
  expect(r.headers()['odata-version'] === '4.0', 'OData-Version header');
  const body = await r.json();
  expect(body['@odata.count'] === 3, 'count ' + body['@odata.count']);
  expect(body.value[1].contacts[0].displayName === 'Maria Garcia', JSON.stringify(body.value[1]));
});
let opportunity;
await step('create, change with If-Match and run a bound action', async () => {
  const created = await call(writer, 'POST', `${company}/opportunities`, { title: `API deal ${stamp}`, accountNumber: 'FB-3000', amount: 5000 });
  expect(created.status() === 201, 'create ' + created.status() + ' ' + await created.text());
  opportunity = await created.json();
  const stale = await call(writer, 'PATCH', `${company}/opportunities(${opportunity.id})`, { amount: 6000 }, { 'If-Match': 'W/"1"' });
  expect(stale.status() === 412, 'stale ' + stale.status());
  const changed = await call(writer, 'PATCH', `${company}/opportunities(${opportunity.id})`, { amount: 6000 }, { 'If-Match': opportunity['@odata.etag'] });
  expect(changed.status() === 200 && (await changed.json()).amount === 6000, 'patch ' + changed.status());
  const won = await call(writer, 'POST', `${company}/opportunities(${opportunity.id})/DotFoundry.markWon`);
  expect(won.status() === 204, 'markWon ' + won.status() + ' ' + await won.text());
  const after = await (await call(writer, 'GET', `${company}/opportunities(${opportunity.id})`)).json();
  expect(after.stage === 'Won' && after.closed === true, JSON.stringify(after));
});
await step('the API change shows in the app', async () => {
  await page.goto(base + `/opportunities/${opportunity.number}`);
  await page.getByRole('heading', { name: opportunity.number }).waitFor();
  expect(await page.getByLabel('Title').inputValue() === `API deal ${stamp}`, 'title');
  await page.getByText('This opportunity is closed').waitFor();
  await shot('api-01-opportunity-from-api');
});
await step('a read-only client reads but cannot write', async () => {
  const list = await call(reader, 'GET', `${company}/accounts?$top=1`);
  expect(list.status() === 200, 'read ' + list.status());
  const denied = await call(reader, 'POST', `${company}/accounts`, { displayName: 'Nope' });
  expect(denied.status() === 403, 'write ' + denied.status());
  expect((await denied.json()).error.code === 'Forbidden', 'error body');
});

let account;
await step('$batch: an atomic group with a deep reference, and a group that rolls back', async () => {
  const r = await call(writer, 'POST', '/$batch', { requests: [
    { id: '1', atomicityGroup: 'g1', method: 'POST', url: `${company.slice(1)}/accounts`, headers: { 'Content-Type': 'application/json' }, body: { displayName: `Batch ${stamp}` } },
    { id: '2', atomicityGroup: 'g1', method: 'POST', url: '$1/contacts', headers: { 'Content-Type': 'application/json' }, body: { displayName: `Batch contact ${stamp}` } },
    { id: '3', dependsOn: ['g1'], method: 'GET', url: `${company.slice(1)}/accounts?$filter=displayName eq 'Batch ${stamp}'&$expand=contacts` },
  ] });
  expect(r.status() === 200, 'batch ' + r.status() + ' ' + await r.text());
  const { responses } = await r.json();
  expect(responses.map(x => x.status).join() === '201,201,200', JSON.stringify(responses));
  account = responses[2].body.value[0];
  expect(account.contacts[0].displayName === `Batch contact ${stamp}`, JSON.stringify(account));
  const failed = await (await call(writer, 'POST', '/$batch', { requests: [
    { id: 'a', atomicityGroup: 'g', method: 'POST', url: `${company.slice(1)}/accounts`, body: { displayName: `Rolled back ${stamp}` } },
    { id: 'b', atomicityGroup: 'g', method: 'POST', url: '$a/contacts', body: { unknownProperty: 1 } },
  ] })).json();
  expect(failed.responses.every(x => x.status === 400), JSON.stringify(failed.responses));
  const none = await (await call(writer, 'GET', `${company}/accounts?$filter=displayName eq 'Rolled back ${stamp}'&$count=true`)).json();
  expect(none['@odata.count'] === 0, 'the rolled back account exists');
});

// Receptor local: responde al handshake con el token y apunta los avisos.
const received = [];
const receiver = http.createServer((req, res) => {
  const token = new URL(req.url, 'http://x').searchParams.get('validationToken');
  if (token) { res.writeHead(200, { 'Content-Type': 'text/plain' }); res.end(token); return; }
  let data = '';
  req.on('data', c => data += c);
  req.on('end', () => { try { received.push(...JSON.parse(data).value); } catch { } res.writeHead(202); res.end(); });
});
await new Promise(ok => receiver.listen(0, '127.0.0.1', ok));
const hook = `http://127.0.0.1:${receiver.address().port}/hook`;
const subscriptions = base + '/default/production/api/v1.0/subscriptions';
const subscribe = (token, method, path, data, headers = {}) => page.request.fetch(subscriptions + path, {
  method, data, headers: { Authorization: 'Bearer ' + token, ...headers },
});
const waitFor = async (what, test, seconds = 30) => {
  for (let i = 0; i < seconds * 2; i++) { if (test()) return; await page.waitForTimeout(500); }
  throw new Error('no notification for ' + what + ': ' + JSON.stringify(received));
};
let subscription;
await step('subscribe to accounts: handshake, read-only client cannot see it', async () => {
  const resource = `/api/northwind/crm/v1.0${company}/accounts`;
  const created = await subscribe(writer, 'POST', '', { notificationUrl: hook, resource, clientState: `state-${stamp}` });
  expect(created.status() === 201, 'subscribe ' + created.status() + ' ' + await created.text());
  subscription = await created.json();
  const bad = await subscribe(writer, 'POST', '', { notificationUrl: base + '/nowhere', resource });
  expect(bad.status() === 400, 'a receiver that fails the handshake ' + bad.status());
  const others = await (await subscribe(reader, 'GET', '')).json();
  expect(!others.value.some(s => s.subscriptionId === subscription.subscriptionId), 'the other client sees it');
});
await step('a change in the app reaches the receiver', async () => {
  await page.goto(base + `/default/production/accounts/${account.number}`);
  await page.getByRole('heading', { name: account.number }).waitFor();
  await page.getByLabel('City', { exact: true }).fill(`Webhook City ${stamp}`);
  await page.getByLabel('City', { exact: true }).press('Tab');
  await page.locator('[data-card]').getByRole('button', { name: 'Back', exact: true }).click();
  await page.waitForURL(/\/accounts(\?|$)/);
  await waitFor('the account', () => received.some(n => n.resource.endsWith(`accounts(${account.id})`) && n.changeType === 'updated'));
  const n = received.find(n => n.resource.endsWith(`accounts(${account.id})`));
  expect(n.subscriptionId === subscription.subscriptionId && n.clientState === `state-${stamp}`, JSON.stringify(n));
});
await step('the API subscriptions page lists it, and the client deletes it', async () => {
  await page.goto(base + '/default/production/api-subscriptions');
  await page.getByText(hook).waitFor();
  await shot('api-02-subscriptions');
  const stale = await subscribe(writer, 'DELETE', `('${subscription.subscriptionId}')`);
  expect(stale.status() === 428, 'delete without If-Match ' + stale.status());
  const deleted = await subscribe(writer, 'DELETE', `('${subscription.subscriptionId}')`, undefined, { 'If-Match': subscription['@odata.etag'] });
  expect(deleted.status() === 204, 'delete ' + deleted.status());
});
receiver.close();

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('api: all good');
