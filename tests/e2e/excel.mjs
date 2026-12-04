// Recorrido de Excel desde las listas (20/11/2026): la lista de clientes filtrada por la dirección (?No=XL*) se exporta
// con su vista (solo las filas del filtro, cabecera con los captions y la hoja oculta _dotfoundry), un libro con un nombre
// demasiado largo no importa nada y ofrece el mismo libro con la columna «Error», «Only check, do not import» no escribe y el libro
// corregido añade una fila y cambia otra. Los libros se leen y se cambian con Python y openpyxl (en el contenedor de
// desarrollo). Siembra con psql sus clientes XL1…XL3 (empresa Main) y los borra al terminar con el XL4 que importa.
// Falla con cualquier error de consola o respuesta 4xx/5xx.
import { chromium } from 'playwright';
import { execSync, execFileSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -v ON_ERROR_STOP=1 -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
// openpyxl: lee o cambia un libro. `edits` son [cabecera, fila, valor] (la fila 2 es la primera de datos).
const python = (code, ...args) => execFileSync('python3', ['-I', '-c', code, ...args]).toString().trim();
const readBook = (path) => JSON.parse(python(`
import json, sys, openpyxl
book = openpyxl.load_workbook(sys.argv[1])
data = book.worksheets[0]
rows = [[c for c in r] for r in data.iter_rows(values_only=True)]
print(json.dumps({"sheets": [[s.title, s.sheet_state] for s in book.worksheets], "rows": rows}, default=str))`, path));
const editBook = (from, to, edits) => python(`
import json, sys, openpyxl
book = openpyxl.load_workbook(sys.argv[1])
data = book.worksheets[0]
headers = [c.value for c in data[1]]
for header, row, value in json.loads(sys.argv[3]):
    data.cell(row=row, column=headers.index(header) + 1, value=value)
book.save(sys.argv[2])`, from, to, JSON.stringify(edits));

const cleanup = "delete from acme_customers.customer where company_name = 'Main' and no in ('XL1', 'XL2', 'XL3', 'XL4')";
psql(cleanup);
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) "
  + "select 'Main', 'XL' || n, 'Excel customer ' || n, 100 * n, false, 0, gen_random_uuid(), now(), gen_random_uuid(), now(), gen_random_uuid() from generate_series(1, 3) n");

const browser = await chromium.launch();
const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, acceptDownloads: true });
const page = await context.newPage();
page.setDefaultTimeout(15000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const menu = async (item) => {
  await page.locator('[data-action="excel"]').click();
  await page.locator(`[data-action="${item}"]`).click();
};
const dialog = () => page.getByRole('dialog');
// Importa un libro con las opciones por defecto («Add and update»); `validateOnly` marca la casilla del diálogo.
const importBook = async (path, validateOnly = false) => {
  await menu('excel-import');
  await dialog().locator('[data-action-file="excel-import"] input[type=file]').setInputFiles(path);
  await dialog().locator('[data-action-options="excel-import"]').waitFor();
  if (validateOnly) await dialog().getByRole('switch', { name: 'Only check, do not import' }).click();
  await page.waitForTimeout(500);
  await shot(validateOnly ? 'excel-import-validate' : 'excel-import-options');
  await dialog().locator('[data-action-options-ok="excel-import"]').click();
};
const exported = `${out}/excel-customers.xlsx`, wrong = `${out}/excel-customers-wrong.xlsx`, fixed = `${out}/excel-customers-fixed.xlsx`;

await step('the list exports its filtered view with typed cells and the hidden _dotfoundry sheet', async () => {
  await page.goto(base + '/customers?No=XL*');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'XL3' }).waitFor();
  await page.locator('[data-action="excel"]').click();
  await page.locator('[data-action="excel-export"]').waitFor();
  await shot('excel-menu');
  const [file] = await Promise.all([page.waitForEvent('download'), page.locator('[data-action="excel-export"]').click()]);
  if (!file.suggestedFilename().endsWith('.xlsx')) throw new Error('unexpected file ' + file.suggestedFilename());
  await file.saveAs(exported);
  const book = readBook(exported);
  if (JSON.stringify(book.sheets) !== JSON.stringify([['Customers', 'visible'], ['_dotfoundry', 'veryHidden']])) throw new Error('sheets ' + JSON.stringify(book.sheets));
  const [headers, ...rows] = book.rows;
  if (headers[0] !== 'No.' || !headers.includes('Credit Limit')) throw new Error('headers ' + headers);
  if (rows.length !== 3 || rows.map(r => r[0]).join() !== 'XL1,XL2,XL3') throw new Error('rows ' + JSON.stringify(rows));
  if (rows[1][headers.indexOf('Credit Limit')] !== 200) throw new Error('credit limit is not a number: ' + rows[1][headers.indexOf('Credit Limit')]);
});

await step('a workbook with an error imports nothing and offers the file with the Error column', async () => {
  editBook(exported, wrong, [['Name', 3, 'Renamed XL2'], ['Name', 4, 'x'.repeat(101)], ['No.', 5, 'XL4'], ['Name', 5, 'Excel customer 4']]);
  await importBook(wrong);
  await page.getByText('Nothing was imported').waitFor();
  await page.getByText(/Row 4: Name/).waitFor();
  await page.waitForTimeout(500);   // la animación del diálogo
  await shot('excel-import-errors');
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Download the file with errors' }).click()]);
  const errorsFile = `${out}/excel-customers-errors.xlsx`;
  await file.saveAs(errorsFile);
  const [headers, ...rows] = readBook(errorsFile).rows;
  if (headers.at(-1) !== 'Error' || !rows[2].at(-1) || rows[1].at(-1)) throw new Error('error column ' + JSON.stringify(rows.map(r => r.at(-1))));
  if (psql("select count(*) from acme_customers.customer where company_name = 'Main' and (no = 'XL4' or name = 'Renamed XL2')") !== '0') throw new Error('rows were written');
  await page.goto(base + '/customers?No=XL*');
  await page.locator('tbody tr').filter({ hasText: 'XL3' }).waitFor();
});

await step('Validate only checks the corrected workbook without writing', async () => {
  editBook(exported, fixed, [['Name', 3, 'Renamed XL2'], ['No.', 5, 'XL4'], ['Name', 5, 'Excel customer 4'], ['Credit Limit', 5, 450.5]]);
  await importBook(fixed, true);
  await page.getByText('The file is correct: 1 rows would be added, 1 updated and 2 left unchanged.').waitFor();
  if (psql("select count(*) from acme_customers.customer where company_name = 'Main' and no = 'XL4'") !== '0') throw new Error('validate only wrote XL4');
});

await step('the corrected workbook adds one row and updates another', async () => {
  await importBook(fixed);
  await page.getByText('1 added, 1 updated, 2 unchanged.').waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Excel customer 4' }).waitFor();
  await page.locator('tbody tr').filter({ hasText: 'Renamed XL2' }).waitFor();
  await shot('excel-imported');
  const saved = psql("select name || '|' || (credit_limit = 450.5) from acme_customers.customer where company_name = 'Main' and no = 'XL4'");
  if (saved !== 'Excel customer 4|true') throw new Error('XL4 saved as ' + saved);
});

psql(cleanup);
await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
console.log(failed ? `${failed} failed` : 'all ok');
process.exit(failed ? 1 : 0);
