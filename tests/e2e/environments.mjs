// Recorrido de multiempresa y centro de administración: crear una empresa y ver que cada empresa tiene sus propios
// clientes, crear una organización en el centro de administración (/admin, 26/11/2026) y su entorno sandbox, abrirlo, copiar producción a un sandbox y borrar los
// sandbox, y copiar una empresa (20/11/2026). Empresas, clientes de la plataforma y entornos son páginas normales (15/10/2026): lista, ficha con guardado
// automático y acciones. Capturas en claro y oscuro. Parte de un host arrancado con el entorno «production» por defecto.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const switcher = () => page.locator('[data-session-switcher]');
// Los entornos están en el menú de usuario (26/11/2026): el selector de la cabecera solo tiene empresas.
const openAccount = async () => {
  await page.getByRole('button', { name: 'Account' }).click();
  await page.locator('[data-environment-switcher]').waitFor();
};
const currentEnvironment = async () => {
  await openAccount();
  const checked = page.locator('[data-environment-switcher] [role="menuitemcheckbox"][aria-checked="true"]');
  const text = (await checked.count()) ? await checked.first().innerText() : '';
  await page.keyboard.press('Escape');
  return text;
};
const stamp = Date.now().toString(36).slice(-4);
const mainName = 'Main Only ' + stamp, secondName = 'Second Only ' + stamp, acmeName = 'Acme Corp ' + stamp, companyName = 'Second ' + stamp;
const list = base + '/customers';
// El código del cliente nuevo es un GUID (17/10/2026); se escribe en mayúsculas
// y la plataforma lo guarda en minúsculas.
const tenantId = crypto.randomUUID();
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
const row = (text) => page.locator('tbody tr').filter({ hasText: text }).first();
// Marca la fila (la selección es de las casillas) para que las acciones de la barra corran sobre ella.
const select = async (text) => {
  const box = row(text).getByRole('checkbox');
  if ((await box.getAttribute('aria-checked')) !== 'true' && (await box.getAttribute('data-state')) !== 'checked') await box.click();
};
// Elige un valor en un desplegable con búsqueda (una relación).
const lookup = async (name, text) => {
  await page.getByRole('combobox', { name, exact: true }).click();
  await page.getByPlaceholder('Search…').fill(text);
  await page.getByRole('option', { name: new RegExp(text) }).first().click();
};
const waitState = async (name, state) => {
  for (let i = 0; i < 60; i++) {
    const row = page.locator('tbody tr').filter({ hasText: name });
    if ((await row.count()) === 0 && state === 'gone') return;
    if ((await row.count()) > 0 && (await row.innerText()).includes(state)) return;
    await page.waitForTimeout(1000);
  }
  throw new Error(`${name} never reached ${state}`);
};

// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs), que además es quien puede abrir /admin.
await signIn(page, base);

await step('home shows the default environment and company', async () => {
  await page.goto(base + '/');
  await page.getByRole('heading', { level: 1 }).waitFor();
  await switcher().waitFor();
  const text = await switcher().innerText();
  if (!text.includes('Main') || text.includes('production')) throw new Error('switcher: ' + text);
  await switcher().click();
  if (await page.getByText('Environments', { exact: true }).count()) throw new Error('environments in the company switcher');
  await page.keyboard.press('Escape');
  const environment = await currentEnvironment();
  if (!environment.includes('production')) throw new Error('account menu environment: ' + environment);
});
await step('a customer row in company Main', async () => {
  await page.goto(list);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('button', { name: 'New' }).click();
  await page.locator('[data-card]').getByRole('heading', { name: 'New customer' }).waitFor();
  await page.waitForTimeout(300);
  await fillField('No', 'M' + stamp);
  await page.getByText('Row created.').waitFor();
  await fillField('Name', mainName);
  await page.locator('[data-save-state="pending"]').waitFor();   // se escribe al salir
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByText(mainName).waitFor();
});
await step('create company Second from the Companies page', async () => {
  await page.goto(base + '/companies');
  await page.getByRole('heading', { level: 1, name: 'Companies' }).waitFor();
  await page.getByRole('button', { name: 'New', exact: true }).click();
  await page.waitForURL(/companies\/new$/);
  await page.waitForTimeout(400);
  await fillField('Name', companyName);
  await page.getByText('Row created.').waitFor();
  await fillField('DisplayName', 'Second Company Ltd.');
  await page.locator('[data-save-state="pending"]').waitFor();   // se escribe al salir
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await row(companyName).waitFor();
  await shot('companies-light');
});
await step('switch to Second: the customer list is empty there', async () => {
  await select(companyName);
  await action('Open').click();
  // Recarga completa: se espera a que el selector de la cabecera muestre la empresa nueva.
  await page.locator('[data-session-switcher]', { hasText: companyName }).waitFor();
  await page.goto(list);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.waitForTimeout(800);
  if (await page.getByText(mainName).count()) throw new Error('row from Main visible in Second');
  await page.getByRole('button', { name: 'New' }).click();
  await page.locator('[data-card]').getByRole('heading', { name: 'New customer' }).waitFor();
  await page.waitForTimeout(300);
  await fillField('No', 'S' + stamp);
  await page.getByText('Row created.').waitFor();
  await fillField('Name', secondName);
  await page.locator('[data-save-state="pending"]').waitFor();   // se escribe al salir
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByText(secondName).waitFor();
  await shot('company-second-list');
});
await step('switch back to Main from the app bar', async () => {
  await switcher().click();
  await page.getByRole('menuitemcheckbox', { name: 'Main', exact: true }).click();
  await page.locator('[data-session-switcher]', { hasText: 'Main' }).waitFor();
  await page.getByText(mainName).waitFor();
  if (await page.getByText(secondName).count()) throw new Error('row from Second visible in Main');
});
// Copiar empresa (20/11/2026): «Copy» pide el nombre, la empresa nueva sale en «Copying» y pasa sola a «Active» con los
// clientes de la original; se abre y se borra.
const copyName = 'Copy ' + stamp;
await step('copy company Second: the copy has its customers', async () => {
  await page.goto(base + '/companies');
  await row(companyName).waitFor();
  await select(companyName);
  await action('Copy').click();
  const options = page.locator('[data-action-options="Copy"]');
  await options.waitFor();
  await options.locator('#field-NewName').fill(copyName);
  await options.locator('#field-NewName').press('Tab');
  await page.waitForTimeout(300);
  await shot('companies-copy-dialog');
  await page.locator('[data-action-options-ok="Copy"]').click();
  await waitState(copyName, 'Active');
  await shot('companies-copied');
  await page.goto(list + '?company=' + encodeURIComponent(copyName));
  await page.locator('[data-session-switcher]', { hasText: copyName }).waitFor();
  await page.getByText(secondName).waitFor();
  if (await page.getByText(mainName).count()) throw new Error('row from Main visible in the copy of Second');
});
await step('delete the copy and go back to Main', async () => {
  await page.goto(base + '/companies?company=Main');
  await row(copyName).waitFor();
  await select(copyName);
  await page.getByRole('button', { name: /^Delete/ }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: /^Delete/ }).click();
  await waitState(copyName, 'gone');
});
await step('environments page lists production; /admin opens it in the admin center', async () => {
  await page.goto(base + '/admin');
  await page.waitForURL(/\/admin\/environments$/);
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor();
  await row('production').waitFor();
  await shot('admin-environments-light');
});
await step('new organization acme with a GUID code', async () => {
  await page.goto(base + '/admin/organizations/new');
  await page.getByRole('heading', { name: 'New organization' }).waitFor();
  await page.waitForTimeout(400);
  await fillField('Code', tenantId.toUpperCase());
  await page.getByText('Row created.').waitFor();
  await page.waitForTimeout(500);
  await fillField('Name', acmeName);
  await fillField('ContactEmail', 'it@acme.example');
  await page.locator('[data-save-state="pending"]').waitFor();
  // Back escribe lo pendiente (un page.goto recargaría la página y lo perdería).
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await row(acmeName).waitFor();
  if (!(await row(acmeName).innerText()).includes(tenantId)) throw new Error('row: ' + await row(acmeName).innerText());
  await shot('admin-customers-light');
});
await step('new sandbox environment for acme becomes active', async () => {
  await page.goto(base + '/admin/environments/new');
  await page.getByRole('heading', { name: 'New environment' }).waitFor();
  await page.waitForTimeout(400);
  await lookup('Organization', tenantId);
  await page.getByRole('combobox', { name: 'Type', exact: true }).click();
  await page.getByRole('option', { name: 'Sandbox' }).click();
  await fillField('FirstCompany', 'CRONUS');
  // El nombre va el último: al completarlo se crea el entorno.
  await fillField('Name', 'acme-' + stamp + '-sandbox');
  await page.getByText('Row created.').waitFor();
  await page.goto(base + '/admin/environments');
  await waitState('acme-' + stamp + '-sandbox', 'Active');
  await shot('admin-environment-created');
});
await step('copy production to a sandbox', async () => {
  await select(/^production/);
  await action('Copy').click();
  await page.getByRole('heading', { name: 'New environment' }).waitFor();
  await page.waitForTimeout(400);
  if ((await page.locator('#field-CopiedFrom').inputValue().catch(() => '')) !== 'production' && !(await page.getByText('production').count())) throw new Error('copy source not filled');
  await fillField('Name', 'production-copy-' + stamp);
  await page.getByText('Row created.').waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await waitState('production-copy-' + stamp, 'Active');
  if (!(await row('production-copy-' + stamp).innerText()).includes('production')) throw new Error('row: ' + await row('production-copy-' + stamp).innerText());
});
await step('open the copy: it has the companies and rows of production', async () => {
  for (const name of ['production', /^production/]) {
    const box = row(name).getByRole('checkbox');
    if ((await box.getAttribute('aria-checked')) === 'true' || (await box.getAttribute('data-state')) === 'checked') await box.click();
  }
  await select('production-copy-' + stamp);
  await action('Open').click();
  await page.waitForURL(new RegExp('/production-copy-' + stamp + '/'));
  await page.locator('[data-session-switcher]').waitFor();
  if (!(await currentEnvironment()).includes('production-copy-' + stamp)) throw new Error('account menu: not in the copy');
  await page.goto(list);
  await page.getByText(mainName).waitFor();
  await shot('copy-opened');
});
await step('open the new acme sandbox: company CRONUS, no customers', async () => {
  await openAccount();
  await shot('account-menu-environments');
  await page.getByRole('menuitemcheckbox', { name: 'acme-' + stamp + '-sandbox' }).click();
  await page.locator('[data-session-switcher]', { hasText: 'CRONUS' }).waitFor();
  if (!page.url().includes(`/${tenantId}/acme-${stamp}-sandbox/`)) throw new Error('address: ' + page.url());
  await page.goto(list);
  // Un entorno nuevo no trae las muestras (25/11/2026): sin Acme instalado, la dirección no es de ninguna página.
  await page.getByRole('heading', { name: 'Customers' }).or(page.getByText('Page not found')).first().waitFor();
  await page.waitForTimeout(800);
  if (await page.getByText(mainName).count()) throw new Error('row from production visible in the sandbox');
});
await step('dark mode environments', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(base + '/admin/environments');
  await page.getByRole('heading', { name: 'Environments', level: 1 }).waitFor();
  await row('production-copy-' + stamp).waitFor();
  await page.waitForTimeout(500);
  await shot('admin-environments-dark');
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: false })));
});
await step('delete both sandboxes', async () => {
  for (const name of ['production-copy-' + stamp, 'acme-' + stamp + '-sandbox']) {
    await page.goto(base + '/admin/environments');
    await row(name).waitFor();
    await select(name);
    await page.getByRole('button', { name: /^Delete/ }).first().click();
    await page.getByRole('alertdialog').getByRole('button', { name: /^Delete/ }).click();
    await waitState(name, 'gone');
  }
});
await step('back in production (the session environment was deleted)', async () => {
  await page.goto(base + '/');
  await switcher().waitFor();
  const environment = await currentEnvironment();
  if (!/^production\b/.test(environment) || environment.startsWith('production-')) throw new Error('account menu environment: ' + environment);
});

await browser.close();
const serious = errors.filter(e => !e.includes('favicon'));
if (serious.length) { failed++; console.log('ERRORS\n  ' + serious.join('\n  ')); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
