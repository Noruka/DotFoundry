// Recorrido del centro de administración (26/11/2026): /admin con su barra lateral, las direcciones antiguas del entorno
// que llevan a él, organizaciones con sus miembros y un propietario que solo ve lo suyo, no ve los usuarios de la
// plataforma y recibe el rol Superuser en los entornos de su organización. Parte del host de desarrollo con el entorno
// «default/production» (no necesita las muestras). Capturas en claro.
import { chromium } from 'playwright';
import { signIn, signOut } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const section = (href) => page.locator(`[data-admin-section="${href}"]`);
const stamp = Date.now().toString(36).slice(-5);
const owner = { email: `owner-${stamp}@example.com`, password: 'Owner12345678' };

await signIn(page, base);

await step('/admin opens the admin center on its environments', async () => {
  await page.goto(base + '/admin');
  await page.waitForURL(/\/admin\/environments/);
  await page.locator('[data-admin-center]').waitFor();
  await page.getByRole('heading', { level: 1, name: 'Environments' }).waitFor();
  for (const href of ['environments', 'organizations', 'members', 'api-clients', 'package-feeds', 'operations', 'platform-users'])
    if (!(await section(href).count())) throw new Error('missing section ' + href);
  await shot('admincenter-environments');
});

await step('old environment addresses lead to the admin center', async () => {
  await page.goto(base + '/default/production/environments');
  await page.waitForURL(/\/admin\/environments/);
  await page.goto(base + '/default/production/platform-customers');
  await page.waitForURL(/\/admin\/organizations/);
});

await step('the environment shell links to the admin center', async () => {
  await page.goto(base + '/default/production/');
  await page.getByRole('button', { name: 'Account' }).click();
  await page.locator('[data-admin-center-link]').waitFor();
  await page.keyboard.press('Escape');
});

await step('an organization card lists its members', async () => {
  await page.goto(base + '/admin/organizations/default');
  const card = page.locator('[data-card]');
  await card.waitFor();
  await card.getByText('Members', { exact: true }).first().waitFor();
  await card.getByText('Environments', { exact: true }).first().waitFor();
  await page.waitForTimeout(500);
  await shot('admincenter-organization');
});

await step('add an owner to organization default', async () => {
  await page.goto(base + '/admin/members/new');
  await page.waitForTimeout(500);
  // Papel y contraseña antes de la clave: la persona se crea al completar organización y correo.
  await page.getByRole('combobox', { name: 'Role', exact: true }).click();
  await page.getByRole('option', { name: 'Owner' }).click();
  await fillField('Password', owner.password);
  await page.getByRole('combobox', { name: 'Organization', exact: true }).click();
  await page.getByPlaceholder('Search…').fill('default');
  await page.getByRole('option', { name: /default/ }).first().click();
  await fillField('Email', owner.email);
  await page.getByText('Row created.').waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.locator('tbody tr').filter({ hasText: owner.email }).filter({ hasText: 'Owner' }).waitFor();
  await shot('admincenter-members');
});

await signOut(page);
await signIn(page, base, owner);

await step('the owner gets Superuser in the environments of their organization', async () => {
  await page.goto(base + '/default/production/');
  await page.getByRole('heading', { level: 1 }).waitFor();
  await page.getByRole('button', { name: 'Account' }).click();
  const roles = await page.getByRole('menu').innerText();
  if (!roles.includes('Superuser')) throw new Error('roles: ' + roles);
  await page.keyboard.press('Escape');
});

await step('the owner sees only their organization and no platform users', async () => {
  await page.goto(base + '/admin/organizations');
  await page.getByRole('heading', { level: 1, name: 'Organizations' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'default' }).first().waitFor();
  if (await section('platform-users').count()) throw new Error('platform users visible to an owner');
  if (await page.getByRole('button', { name: 'New', exact: true }).count()) throw new Error('an owner can create organizations');
  await shot('admincenter-owner');
});

await signOut(page);
console.log(errors.length ? 'errors:\n' + errors.join('\n') : 'no errors');
await browser.close();
process.exit(failed || errors.length ? 1 : 0);
