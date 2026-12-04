// Recorrido del inicio (Role Center): indicadores con cifra, un indicador abre la lista
// filtrada como capa, un tramo del gráfico abre la lista filtrada por ese grupo, una fila de la lista resumida abre su
// ficha, el modo edición quita y añade widgets y guarda la disposición por usuario (que sobrevive a recargar), se vuelve
// a la disposición por defecto y se cambia de perfil. Capturas en claro y oscuro. Requiere clientes en Customers con
// al menos uno bloqueado (smoke.mjs deja algunos; el insert de scroll.mjs también vale) y Acme instalado
// (install-samples.mjs). El perfil por defecto es el del administrador (información técnica del entorno): el recorrido
// elige «Sales Manager» al empezar y vuelve al perfil por defecto al terminar.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
// Ventana alta y capturas sin fullPage: una captura de página entera cambia el tamaño de la ventana y los gráficos se
// redibujan a medias en la imagen.
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 1200 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
// Un indicador navega a la lista (con los filtros en la dirección) y una fila del widget a su ficha (Shiruka, 10/10/2026).
const layers = () => page.locator('[data-list], [data-card]');
const dataRows = () => layers().first().locator('tbody tr').filter({ has: page.getByRole('checkbox') });
const widget = (name) => page.locator(`[data-widget="${name}"]`);
const home = async () => { await page.goto(base + '/'); await page.locator('[data-role-center]').waitFor(); await page.waitForTimeout(2500); };
// Atrás del navegador vuelve al Role Center, que recarga sus widgets: se espera a que se vuelvan a pintar antes de pulsar otro.
const closeLayer = async () => { await page.waitForTimeout(600); await page.goBack(); await page.locator('[data-role-center]').waitFor(); await page.waitForTimeout(1500); };

const chooseProfile = async (name) => {
  await page.getByRole('button', { name: 'Choose my profile' }).click();
  await page.getByRole('menuitem', { name }).click();
};
await step('home shows the Sales Manager role center with figures', async () => {
  await home();
  await page.getByRole('heading', { level: 1, name: 'Platform Administrator' }).waitFor();
  await chooseProfile(/Sales Manager/);
  await page.getByRole('heading', { level: 1, name: 'Sales Manager' }).waitFor();
  await home();
  await page.getByRole('heading', { level: 1, name: 'Sales Manager' }).waitFor();
  const cues = await page.locator('[data-cue-value]').allInnerTexts();
  if (cues.length < 4 || cues.some(c => c === '')) throw new Error('cues: ' + cues.join(','));
  if (Number(cues[0]) < 1) throw new Error('no customers: ' + cues[0]);
  await shot('rolecenter-light');
});
await step('a cue opens the list filtered, with the filter in the address', async () => {
  const expected = Number(await widget('Acme.Customers.BlockedCustomersCue').locator('[data-cue-value]').getAttribute('data-cue-value'));
  await page.getByRole('button', { name: 'Open Blocked customers' }).click();
  await layers().first().getByRole('heading', { level: 1, name: 'Customers' }).waitFor();
  await layers().first().getByText('Filtered').waitFor();
  await page.waitForTimeout(1000);
  const rows = await dataRows().count();
  if (rows !== expected) throw new Error(`rows ${rows}, cue ${expected}`);
  if (!/\/customers\?Blocked=Yes$/.test(page.url())) throw new Error('unexpected address ' + page.url());
  await shot('rolecenter-cue-list');
  await closeLayer();
});
await step('a chart slice opens the list filtered by its group', async () => {
  const chart = widget('Acme.Customers.CustomersByKindChart').locator('[data-slot="pie-chart"]');
  await chart.waitFor();
  const box = await chart.boundingBox();
  // El anillo, encima del centro: el primer tramo (el grupo mayor).
  await page.mouse.click(box.x + box.width / 2 + 10, box.y + box.height * 0.15);
  await layers().first().getByText('Filtered').waitFor();
  await page.waitForTimeout(1000);
  if (await dataRows().count() < 1) throw new Error('no rows');
  await closeLayer();
});
await step('a row of the list widget opens its card', async () => {
  const row = widget('Acme.Customers.LatestCustomersList').locator('[data-slot="item"]').first();
  await row.waitFor();
  await row.click();
  await layers().first().getByRole('heading', { level: 1 }).waitFor();
  await closeLayer();
});
await step('edit layout: remove a widget, add one, save', async () => {
  await page.getByRole('button', { name: 'Edit layout' }).click();
  await page.getByText('You are editing your home page').waitFor();
  await page.waitForTimeout(500);
  await shot('rolecenter-edit');
  const chart = widget('Acme.Customers.CreditByKindChart');
  await chart.hover();
  await chart.getByRole('button').first().click();
  await chart.waitFor({ state: 'detached' });
  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: /Installed extensions/ }).click();
  await widget('DotFoundry.Runtime.RoleCenters.InstalledExtensionsCue').waitFor();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await page.getByText('Your home page layout was saved.').waitFor();
  await page.getByText('Customized').waitFor();
});
await step('the saved layout survives a reload', async () => {
  await home();
  if (await widget('Acme.Customers.CreditByKindChart').count()) throw new Error('removed widget came back');
  await widget('DotFoundry.Runtime.RoleCenters.InstalledExtensionsCue').waitFor();
  await page.getByText('Customized').waitFor();
});
await step('restore default brings the declared layout back', async () => {
  await page.getByRole('button', { name: 'Edit layout' }).click();
  await page.getByRole('button', { name: 'Restore default' }).click();
  await page.getByRole('button', { name: 'Restore', exact: true }).click();
  await page.getByText('The default layout is back.').waitFor();
  await widget('Acme.Customers.CreditByKindChart').waitFor();
  if (await widget('DotFoundry.Runtime.RoleCenters.InstalledExtensionsCue').count()) throw new Error('added widget still there');
});
await step('switching profile changes the role center', async () => {
  await chooseProfile(/Platform Administrator/);
  await page.getByRole('heading', { level: 1, name: 'Platform Administrator' }).waitFor();
  await page.waitForTimeout(1500);
  await shot('rolecenter-admin');
  await chooseProfile(/Sales Manager/);
  await page.getByRole('heading', { level: 1, name: 'Sales Manager' }).waitFor();
});
await step('dark mode', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await home();
  await shot('rolecenter-dark');
  await page.evaluate(() => localStorage.removeItem('bb-theme'));
});
await step('the default profile is the administrator one again', async () => {
  await chooseProfile(/Use the default profile/);
  await page.getByRole('heading', { level: 1, name: 'Platform Administrator' }).waitFor();
});

if (errors.length) { failed++; console.log('errors:\n' + errors.join('\n')); }
await browser.close();
console.log(failed ? `FAILED ${failed}` : 'ALL OK');
process.exit(failed ? 1 : 0);
