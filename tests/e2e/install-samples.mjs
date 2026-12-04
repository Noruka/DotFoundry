// Instala las extensiones de ejemplo en el entorno por defecto, como lo haría cualquiera: empaqueta cada muestra con
// `dotnet pack` y la sube e instala desde la página Extensions (25/11/2026: el host ya no las trae compiladas).
// Va antes de los recorridos que las usan (smoke, relations, samples, filters…). Las que ya están instaladas se saltan.
// SAMPLES=acme.customers,northwind.crm limita cuáles; PKGS=<carpeta> usa paquetes ya hechos en lugar de empaquetar.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';

const base = 'https://localhost:7501';
const root = resolve(import.meta.dirname, '../..');
// En orden de dependencias: el helpdesk y las suscripciones dependen del CRM. Fabrikam (sobre Acme) lo instala extensions.mjs.
const all = [
  ['acme.customers', 'tests/Fixtures/Acme.Customers'],
  ['fabrikam.vehicles', 'tests/Fixtures/Fabrikam.Vehicles'],
  ['northwind.crm', 'tests/Fixtures/Northwind.Crm'],
  ['northwind.helpdesk', 'tests/Fixtures/Northwind.Helpdesk'],
  ['northwind.projects', 'tests/Fixtures/Northwind.Projects'],
  ['northwind.bookings', 'tests/Fixtures/Northwind.Bookings'],
  ['northwind.subscriptions', 'tests/Fixtures/Northwind.Subscriptions'],
];
const wanted = process.env.SAMPLES?.split(',').map(s => s.trim()).filter(Boolean);
const samples = wanted ? all.filter(([id]) => wanted.includes(id)) : all;

const pkgs = process.env.PKGS ?? mkdtempSync(join(tmpdir(), 'dotfoundry-samples-'));
// El paquete de una muestra, sea cual sea su versión (Projects va por la 1.1.0).
const packageOf = (id) => readdirSync(pkgs).filter(f => f.startsWith(id + '.') && /^\d/.test(f.slice(id.length + 1)) && f.endsWith('.nupkg')).sort().pop();
for (const [id, project] of samples) {
  if (packageOf(id)) continue;
  // Compilar antes y empaquetar sin compilar: con GeneratePackageOnBuild, `dotnet pack` a secas no encuentra el ensamblado.
  execFileSync('dotnet', ['build', join(root, project), '-c', 'Release', '-v', 'q', '-nologo'], { stdio: 'inherit' });
  execFileSync('dotnet', ['pack', join(root, project), '-c', 'Release', '--no-build', '-o', pkgs, '-v', 'q', '-nologo'], { stdio: 'inherit' });
}

const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(15000);
let failed = false;
await signIn(page, base);
const action = (name) => page.locator(`[data-page-action="${name}"]`).first();
const dialog = () => page.locator('[role="dialog"], [role="alertdialog"]');
const row = (id) => page.locator('tbody tr').filter({ hasText: id }).first();

for (const [id] of samples) {
  try {
    await page.goto(base + '/extensions');
    await page.getByRole('heading', { name: 'Extensions', level: 1 }).waitFor();
    await page.waitForTimeout(600);
    if (await row(id).getByText('Installed', { exact: true }).count()) { console.log('skip', id, '(installed)'); continue; }
    if (!(await row(id).count())) {
      await action('Upload').click();
      await dialog().locator('input[type=file]').setInputFiles(join(pkgs, packageOf(id)));
      await page.getByText('uploaded; validating in the background').waitFor({ timeout: 30000 });
    }
    // La lista se relee sola mientras el paquete se valida (RefreshWhile).
    await row(id).getByText(/^(Valid|Uninstalled|Failed)$/).waitFor({ timeout: 60000 });
    const box = row(id).getByRole('checkbox');
    if ((await box.getAttribute('aria-checked')) !== 'true' && !(await box.isChecked().catch(() => false))) await box.click();
    await action('Install').click();
    await page.getByText('Extension installed.').waitFor({ timeout: 60000 });
    console.log('ok  ', id);
  } catch (e) {
    failed = true;
    console.log('FAIL', id, e.message.split('\n')[0]);
  }
}
await browser.close();
if (failed) process.exit(1);
