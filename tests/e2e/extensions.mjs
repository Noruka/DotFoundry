import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const pkg = process.env.PKG;
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };

// La plataforma exige sesión: se entra con el administrador de desarrollo (signin.mjs).
await signIn(page, base);
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
const fabrikam = () => page.locator('tbody tr').filter({ hasText: 'fabrikam.vehicles' }).first();
const dialog = () => page.locator('[role="dialog"], [role="alertdialog"]');
await step('open extensions from palette', async () => {
  await page.goto(base + '/');
  await page.locator('[data-role-center]').waitFor(); // el inicio es el Role Center
  await page.waitForTimeout(600);
  await page.keyboard.press('Control+K');
  await page.getByPlaceholder('Type a page name or a command…').fill('exten');
  // Una página más, en «Administration»: ya no hay grupo «System» aparte (15/10/2026).
  if (await page.getByRole('group', { name: 'System' }).count()) throw new Error('the palette still has a System group');
  await page.getByRole('option', { name: /Extensions/ }).first().click().catch(async () => page.keyboard.press('Enter'));
  await page.waitForURL(/\/extensions$/);
  await page.getByRole('heading', { name: 'Extensions', level: 1 }).waitFor();
  await page.waitForTimeout(400);
  await shot('30-extensions-empty');
});
await step('old address redirects to the page', async () => {
  await page.goto(base + '/system/extensions');
  await page.waitForURL(/\/default\/production\/extensions$/);
  await page.getByRole('heading', { name: 'Extensions', level: 1 }).waitFor();
});
await step('upload package', async () => {
  await action('Upload').click();
  await dialog().locator('input[type=file]').setInputFiles(pkg);
  await page.getByText('uploaded; validating in the background').waitFor({ timeout: 20000 });
  await fabrikam().waitFor();
  await shot('31-uploaded');
});
await step('validated by hangfire', async () => {
  // La lista se relee sola mientras el paquete se valida (RefreshWhile).
  await fabrikam().getByText('Valid', { exact: true }).waitFor({ timeout: 30000 });
  await fabrikam().getByRole('checkbox').click();
  await page.locator('[data-page-action-menu="Reports"]').click();
  await page.getByRole('menuitem', { name: 'Validation report' }).click();
  await dialog().getByText('Metadata compiled: 2 table(s), 2 page(s)').waitFor();   // vehicle y la tabla compañera de customer
  await shot('32-validated-report');
  await dialog().getByRole('button', { name: 'Close' }).last().click(); // la X del diálogo también se llama «Close»
});
await step('install', async () => {
  await action('Install').click();
  await page.getByText('Extension installed.').waitFor({ timeout: 20000 });
  await fabrikam().getByText('Installed', { exact: true }).waitFor();
  await shot('33-installed');
});
await step('new pages in palette', async () => {
  await page.keyboard.press('Control+K');
  await page.getByPlaceholder('Type a page name or a command…').fill('vehic');
  await shot('34-palette-vehicles');
  await page.getByRole('option', { name: /^Vehicles/ }).first().click().catch(async () => page.keyboard.press('Enter'));
  await page.waitForURL(/vehicles$/);
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
});
await step('create a vehicle in the hot-loaded table', async () => {
  await page.getByRole('button', { name: 'New' }).click();
  await page.getByRole('heading', { name: 'New vehicle' }).waitFor(); await page.waitForTimeout(400);
  // Guardado: la fila se inserta al salir de la clave (Plate) y lo demás se escribe al salir de la página.
  for (const [id, v] of [['Plate', '1234ABC'], ['Model', 'Transit']]) { const f = page.locator('#field-' + id); await f.fill(v); await f.press('Tab'); }
  await page.getByText('Row created.').waitFor();
  const seats = page.locator('[data-card]').getByLabel('Seats', { exact: true });
  await seats.click(); await seats.press('Control+A'); await seats.pressSequentially('12', { delay: 40 }); await page.waitForTimeout(600); await seats.press('Tab');
  await page.getByText('A vehicle has between 1 and 9 seats.').waitFor();
  await seats.click(); await seats.press('Control+A'); await seats.pressSequentially('7', { delay: 40 }); await page.waitForTimeout(600); await seats.press('Tab');
  await page.locator('[data-save-state="pending"]').waitFor();
  await shot('35-vehicle-card');
  await page.getByRole('button', { name: 'Back' }).click();
  await page.getByText('Transit').waitFor();
  await shot('36-vehicle-list');
});
await step('uninstall and reinstall keep data', async () => {
  await page.goto(base + '/extensions');
  // La lista recuerda la selección del circuito: se marca solo si no lo está.
  const box = fabrikam().getByRole('checkbox');
  if ((await box.getAttribute('aria-checked')) !== 'true' && !(await box.isChecked().catch(() => false))) await box.click();
  await action('Uninstall').click();
  await dialog().getByRole('button', { name: 'Uninstall' }).click();
  await page.getByText('Extension uninstalled.').waitFor({ timeout: 20000 });
  await fabrikam().getByText('Uninstalled', { exact: true }).waitFor();
  await action('Install').click();
  await page.getByText('Extension installed.').waitFor({ timeout: 20000 });
  await page.goto(base + '/vehicles');
  await page.getByText('Transit').waitFor();
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
