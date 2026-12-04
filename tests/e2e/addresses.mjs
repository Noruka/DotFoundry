// Tenant y entorno en la dirección y páginas públicas (punto 2): las páginas de un entorno viven bajo /{tenant}/{entorno}/,
// una dirección sin prefijo redirige al entorno recordado, las de la plataforma no llevan prefijo y ?company= abre una
// empresa. Las páginas públicas de las muestras (formulario «Open a ticket» de Helpdesk, catálogo «Our services» de
// Bookings) se abren sin sesión con el rol Anonymous una vez que el administrador le da sus conjuntos. Necesita las
// extensiones de ejemplo (host de desarrollo); deja el rol Anonymous sin conjuntos y borra el ticket que crea.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
import { setRoleSets } from './platform.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -v ON_ERROR_STOP=1 -qAt -c "${sql}"`, { encoding: 'utf8' }).trim();
const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.setDefaultTimeout(10000);
const errors = [];
const watch = (p) => {
  p.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  p.on('pageerror', e => errors.push('pageerror: ' + e.message));
  p.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
};
watch(page);
let failed = 0;
let visitor;
const shot = (p, n) => p.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot(page, 'fail-' + name.replace(/\W+/g, '_')); if (visitor) await shot(visitor, 'fail-visitor-' + name.replace(/\W+/g, '_')); } };
// Deja los conjuntos públicos de las muestras dados (on) o quitados (off) al rol Anonymous, desde su ficha.
const PUBLIC_SETS = ['NW-HELPDESK-PUBLIC', 'NW-BOOKINGS-PUBLIC'];
const anonymousSets = (on) => setRoleSets(page, env, 'Anonymous', PUBLIC_SETS, on);

await signIn(page, base);

await step('the start page and an old address go to the remembered environment', async () => {
  await page.goto(base + '/');
  await page.waitForURL(env + '/');
  await page.goto(base + '/customers?Blocked=No');
  await page.waitForURL(env + '/customers?Blocked=No');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  // Los enlaces de la app son relativos a <base>: la ficha nueva queda dentro del entorno.
  const baseHref = await page.evaluate(() => document.baseURI);
  if (baseHref !== env + '/') throw new Error('base is ' + baseHref);
  await page.getByRole('button', { name: 'New', exact: true }).click();
  await page.waitForURL(u => u.href.startsWith(env + '/customers/new'));
});

await step('platform pages are normal pages of the environment; old addresses redirect', async () => {
  await page.goto(base + '/system/users');
  await page.waitForURL(env + '/users');
  await page.getByRole('heading', { name: 'Users', exact: true }).first().waitFor();
  if (await page.evaluate(() => document.baseURI) !== env + '/') throw new Error('base is not the environment');
});

await step('?company= opens that company and leaves the address clean', async () => {
  await page.goto(env + '/customers?company=Main');
  await page.waitForURL(env + '/customers');
  const cookie = (await context.cookies()).find(c => c.name === 'dotfoundry-company');
  if (cookie?.value !== 'Main') throw new Error('company cookie: ' + cookie?.value);
});

await step('the administrator gives the public sets to the Anonymous role', async () => {
  await anonymousSets(true);
});

visitor = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
visitor.setDefaultTimeout(10000);
watch(visitor);

await step('a visitor without a session sends the public ticket form', async () => {
  await visitor.goto(env + '/public/open-a-ticket');
  await visitor.locator('[data-public-page]').getByText('Open a ticket').first().waitFor();
  await visitor.waitForTimeout(400);   // como en las fichas: los editores se enlazan tras el primer pintado
  // Sin cabecera de la app: ni buscador ni selector de entorno.
  if (await visitor.getByText('Search pages…').count()) throw new Error('the app shell is shown to visitors');
  await visitor.locator('#field-Subject').fill('Public form e2e');
  await visitor.locator('#field-Subject').press('Tab');
  // La cuenta es texto: el visitante no puede leer las cuentas; la clave foránea la comprueba al enviar.
  await visitor.locator('#field-AccountNo').fill('NOPE');
  await visitor.locator('#field-AccountNo').press('Tab');
  await visitor.locator('[data-public-submit]').click();
  await visitor.getByText(/does not exist/).first().waitFor();
  await visitor.locator('#field-AccountNo').fill('NW-1000');
  await visitor.locator('#field-AccountNo').press('Tab');
  await visitor.locator('#field-Description').fill('Sent from the public page.');
  await visitor.locator('#field-Description').press('Tab');
  await shot(visitor, 'addresses-public-form');
  await visitor.locator('[data-public-submit]').click();
  await visitor.locator('[data-public-sent]').waitFor();
  await shot(visitor, 'addresses-public-sent');
  const saved = psql("select account_no || '|' || status from northwind_helpdesk.ticket where subject = 'Public form e2e'");
  if (saved !== 'NW-1000|0') throw new Error('ticket row: ' + saved);
});

await step('the public service list shows only the services bookable online', async () => {
  await visitor.goto(env + '/public/our-services');
  await visitor.getByText('Room for one hour').waitFor();
  if (await visitor.getByText('Private event').count()) throw new Error('an offline service is public');
  await shot(visitor, 'addresses-public-list');
});

await step('the rest of the app still asks to sign in', async () => {
  const response = await visitor.request.get(env + '/customers', { maxRedirects: 0 });
  if (response.status() !== 302 || !/account\/(login|challenge)/.test(response.headers().location ?? '')) throw new Error('customers: ' + response.status() + ' ' + response.headers().location);
});

await step('without the sets the public pages are not available', async () => {
  await anonymousSets(false);
  await visitor.goto(env + '/public/open-a-ticket');
  await visitor.getByText('This page is not available').waitFor();
});

psql("delete from northwind_helpdesk.ticket where subject = 'Public form e2e'");
// El login de la página protegida responde 302: no es un error.
const relevant = errors.filter(e => !/http 302/.test(e));
console.log(relevant.length ? 'ERRORS:\n' + relevant.join('\n') : 'no console/http errors');
console.log(failed ? `addresses: ${failed} failed` : 'addresses: all good');
await browser.close();
