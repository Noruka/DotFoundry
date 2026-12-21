// Embedded pages: an M2M client requests from the API the links to an account card and to the hierarchy; another site
// (http://localhost:8099, allowed in appsettings.Development.json) puts them in an iframe without a session. They are
// read-only, the token disappears from the URL, a link opens once, a tampered link opens nothing, and a disallowed origin cannot embed them
// (frame-ancestors). Leaves its M2M client and role.
import http from 'node:http';
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { createApiClient, clientToken, createRole } from './platform.mjs';
const base = 'https://localhost:7501';
const api = base + '/default/production/api/northwind/crm/v1.0';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
const shot = (p, n) => p.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); } };
const stamp = Date.now().toString(36);
const expect = (cond, message) => { if (!cond) throw new Error(message); };

// Two "external applications": the allowed one (8099) and another (8098), each with an iframe pointing at ?src=.
const attribute = (value) => value.replace(/[&<>"']/g, (c) => `&#${c.charCodeAt(0)};`);
const host = (port) => http.createServer((req, res) => {
  const src = new URL(req.url, 'http://x').searchParams.get('src') ?? '';
  res.writeHead(200, { 'Content-Type': 'text/html' });
  res.end(`<!doctype html><title>ERP ${port}</title><h1>ERP</h1><iframe id="embed" src="${attribute(src)}" style="width:1200px;height:760px;border:1px solid #ccc"></iframe>`);
}).listen(port);
const allowed = host(8099), other = host(8098);

await signIn(page, base);
let token, company, account;
await step('a read-only M2M client', async () => {
  await createRole(page, base, `Embed readers ${stamp}`, ['NW-CRM-READ']);
  token = await clientToken(page, base, await createApiClient(page, base, `Embed ${stamp}`, [`Embed readers ${stamp}`]));
  const call = (path) => page.request.fetch(api + path, { headers: { Authorization: 'Bearer ' + token } });
  company = `/companies(${(await (await call('/companies')).json()).value.find(c => c.name === 'Main').id})`;
  account = (await (await call(`${company}/accounts?$filter=number eq 'NW-1010'`)).json()).value[0];
});
const link = async (action) => {
  const r = await page.request.fetch(`${api}${company}/accounts(${account.id})/DotFoundry.${action}`, { method: 'POST', headers: { Authorization: 'Bearer ' + token } });
  expect(r.status() === 200, action + ' ' + r.status() + ' ' + await r.text());
  return (await r.json()).value;
};

const visitor = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
visitor.on('pageerror', e => errors.push('pageerror: ' + e.message));
await step('the account card opens read-only inside an allowed iframe, without a session', async () => {
  const url = await link('embedLink');
  expect(url.includes('/default/production/embed/account-card?t='), url);
  await visitor.goto('http://localhost:8099/?src=' + encodeURIComponent(url));
  const frame = visitor.frameLocator('#embed');
  await frame.getByText('Maria Garcia').first().waitFor({ timeout: 20000 });
  await frame.locator('[data-embed]').waitFor();
  expect(await frame.locator('[data-group="General"]').count() === 1, 'General group');
  expect(await frame.getByRole('textbox').count() === 0, 'an editor is shown');
  expect(await frame.getByRole('button', { name: 'New' }).count() === 0, 'New is shown');
  const src = await visitor.frames().find(f => f.url().includes('/embed/'))?.url();
  expect(src && !src.includes('t='), 'token still in the address: ' + src);
  await shot(visitor, 'embed-card');
});
await step('a link opens once: the same link again opens nothing', async () => {
  const url = await link('embedLink');
  await visitor.goto('http://localhost:8099/?src=' + encodeURIComponent(url));
  await visitor.frameLocator('#embed').getByText('Maria Garcia').first().waitFor({ timeout: 20000 });
  await visitor.goto('http://localhost:8099/?src=' + encodeURIComponent(url));
  await visitor.frameLocator('#embed').locator('[data-embed-invalid]').waitFor({ timeout: 20000 });
});
await step('the hierarchy diagram opens filtered and read-only', async () => {
  await visitor.goto('http://localhost:8099/?src=' + encodeURIComponent(await link('hierarchyLink')));
  const frame = visitor.frameLocator('#embed');
  await frame.locator('[data-diagram]').waitFor({ timeout: 20000 });
  await frame.locator('[data-diagram-node]').first().waitFor();
  expect(await frame.locator('[data-action="arrange"]').count() === 0, 'action bar is shown');
  await visitor.waitForTimeout(800);
  await shot(visitor, 'embed-diagram');
});
await step('a changed link opens nothing', async () => {
  const url = await link('embedLink');
  await visitor.goto('http://localhost:8099/?src=' + encodeURIComponent(url.slice(0, -6) + 'AAAAAA'));
  await visitor.frameLocator('#embed').locator('[data-embed-invalid]').waitFor({ timeout: 20000 });
});
await step('another site cannot frame it (frame-ancestors)', async () => {
  const url = await link('embedLink');
  const r = await page.request.get(url.split('?')[0] + '?t=x');
  const csp = r.headers()['content-security-policy'] ?? '';
  expect(csp.includes("frame-ancestors 'self' http://localhost:8099"), 'csp ' + csp);
  expect(!r.headers()['x-frame-options'], 'x-frame-options ' + r.headers()['x-frame-options']);
  expect(r.headers()['referrer-policy'] === 'no-referrer', 'referrer-policy');
  await visitor.goto('http://localhost:8098/?src=' + encodeURIComponent(url));
  await visitor.waitForTimeout(2500);
  const framed = visitor.frames().find(f => f.url().includes('/embed/'));
  expect(!framed || (await framed.locator('[data-embed]').count()) === 0, 'embedded under a foreign origin');
});
await step('only an API client gets a link', async () => {
  const r = await page.request.fetch(`${api}${company}/accounts(${account.id})/DotFoundry.embedLink`, { method: 'POST' });
  expect(r.status() === 401, 'cookie user ' + r.status());
});

allowed.close(); other.close();
await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('embed: all good');
