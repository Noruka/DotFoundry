// La barra de acciones: una sola fila con los botones centrados, secciones separadas por una
// línea solo cuando hay otra visible delante (nunca un separador al principio ni dos seguidos), sin grupos vacíos
// cuando el usuario no puede insertar ni borrar, y las acciones no permitidas fuera de la barra. Crea sus propias
// filas (AB01…AB03), un conjunto de permisos de solo lectura con un rol y un usuario, y lo borra todo al final.
// Capturas: actionbar-*.png en claro y oscuro (lista, lista con selección, ficha, subpágina ListPart, lector).
import { chromium } from 'playwright';
import { signIn, signOut } from './signin.mjs';
import { createPermissionSet, createRole, createUser } from './platform.mjs';
import { execSync } from 'node:child_process';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const db = process.env.DOTFOUNDRY_E2E_DB ?? 'dotfoundry_env_default_production';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d ${db} -Atc "${sql.replace(/"/g, '\\"')}"`).toString().trim();
const stamp = Date.now().toString(36);
const reader = { email: `bar-reader-${stamp}@example.com`, password: 'Reader1234567', name: 'Barra Lectora' };
// Lo que dejó una ejecución anterior que no llegó al final.
execSync(`psql -h localhost -U postgres -d dotfoundry -qc "delete from dotfoundry_security.\\"user\\" where \\"Email\\" like 'bar-reader-%@example.com'; delete from dotfoundry_security.role where \\"Name\\" like 'Bar readers %'; delete from dotfoundry_security.permission_set where \\"Code\\" like 'BAR-%' and not \\"IsSystem\\""`);
psql("delete from acme_customers.customer where no like 'AB0%'");
psql("insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values " +
  ['AB01', 'AB02', 'AB03'].map(n => `('Main', '${n}', 'Barra ${n}', 100, false, 0, gen_random_uuid(), now(), '00000000-0000-0000-0000-00000000dead', now(), '00000000-0000-0000-0000-00000000dead')`).join(','));
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 800 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
// El tema se lee de localStorage al cargar (como en theme.mjs): el modo oscuro exige recargar la página.
const setTheme = async (dark) => { await page.evaluate(d => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark); };
const layers = () => page.locator('[data-card]');
const row = (no) => page.locator('tbody tr').filter({ hasText: no });
const list = base + '/customers';

// Comprueba la forma de una barra: una fila, botones centrados verticalmente, separadores solo entre secciones visibles.
const checkBar = async (bar, { groups }) => {
  const shape = await bar.evaluate((g) => {
    const box = (e) => e.getBoundingClientRect();
    const b = box(g);
    const kids = [...g.children].filter(k => box(k).width > 0 || box(k).height > 0);
    const types = kids.map(k => k.matches('[data-slot=separator]') ? '|' : (k.dataset.actionGroup ?? (k.matches('.ms-auto') ? '>' : '?')));
    const buttons = [...g.querySelectorAll('button')].filter(x => box(x).width > 0).map(x => box(x));
    const centers = buttons.map(x => Math.round(x.top + x.height / 2));
    const barCenter = Math.round(b.top + b.height / 2);
    return { height: Math.round(b.height), types, offCenter: centers.filter(c => Math.abs(c - barCenter) > 2).length, rows: new Set(centers).size };
  });
  if (shape.rows !== 1 || shape.height > 56) throw new Error(`bar is not a single row: ${JSON.stringify(shape)}`);
  if (shape.offCenter) throw new Error(`buttons not vertically centred: ${JSON.stringify(shape)}`);
  const seq = shape.types.join(' ');
  if (seq.startsWith('|') || seq.includes('| |') || seq.endsWith('|') || seq.includes('| >')) throw new Error('stray separator: ' + seq);
  const expected = groups.join(' | ');
  const actual = shape.types.filter(t => t !== '>').join(' ');
  if (actual !== expected) throw new Error(`sections: expected "${expected}", got "${actual}"`);
  for (const t of shape.types) if (t === '?') throw new Error('unexpected child in the bar: ' + seq);
};
const bar = (name) => page.getByRole('group', { name });

await step('list bar: filters, new, delete, promoted actions and menus in one row', async () => {
  await page.goto(list);
  await row('AB01').waitFor();
  await page.waitForTimeout(400);
  await checkBar(bar('Customers actions'), { groups: ['filters', 'new', 'selection', 'promoted', 'menus'] });
  if (await bar('Customers actions').getByRole('button', { name: 'Refresh' }).count() !== 1) throw new Error('Refresh icon missing on the right');
  // Excel va a la derecha como icono con menú (03/12/2026): con texto en el centro, la barra se partía a 1280 px.
  if (await bar('Customers actions').locator('.ms-auto [data-action="excel"]').count() !== 1) throw new Error('Excel icon missing on the right');
  await shot('actionbar-list-light');
});
await step('the filter pane slides open and closed', async () => {
  const pane = page.locator('[data-side-pane]').first();
  await page.locator('[data-toggle="filters"]').first().click();
  // Anchura intermedia durante la transición y la completa al final; al cerrar, el contenido se desmonta al terminar.
  const widths = [];
  for (let i = 0; i < 8; i++) { widths.push((await pane.boundingBox()).width); await page.waitForTimeout(40); }
  await page.waitForTimeout(400);
  const open = (await pane.boundingBox()).width;
  if (open < 280 || !widths.some(w => w > 4 && w < open - 4)) throw new Error('no opening animation: ' + widths.join(','));
  await page.locator('[data-filter-pane]').waitFor();
  await page.locator('[data-toggle="filters"]').first().click();
  await page.waitForTimeout(120);
  const mid = (await pane.boundingBox()).width;
  if (!(mid > 4 && mid < open - 4) || !(await page.locator('[data-filter-pane]').count())) throw new Error('no closing animation: ' + mid);
  await page.locator('[data-filter-pane]').waitFor({ state: 'detached' });
  if ((await pane.boundingBox()).width > 1) throw new Error('pane keeps its width when closed');
  await shot('actionbar-filters-closing');
});
await step('selecting rows keeps a single row and adds the selection tools', async () => {
  await row('AB01').getByRole('checkbox').click();
  await row('AB02').getByRole('checkbox').click();
  await page.getByRole('button', { name: 'Delete 2' }).waitFor();
  await page.getByRole('button', { name: /^Select all \d+$/ }).waitFor();
  await checkBar(bar('Customers actions'), { groups: ['filters', 'new', 'selection', 'promoted', 'menus'] });
  await shot('actionbar-list-selected-light');
  await page.getByRole('button', { name: 'Clear selection' }).click();
});
await step('card bar: delete, actions, menus and back; reload and FactBoxes on the right', async () => {
  await row('AB01').locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  const layer = layers().last();
  await layer.getByRole('heading', { name: 'AB01' }).waitFor();
  await page.waitForTimeout(500);
  // Sin botón Save: la ficha se guarda sola (Shiruka, 10/10/2026).
  await checkBar(layer.getByRole('group', { name: 'Customer Card actions' }), { groups: ['record', 'promoted', 'menus', 'back'] });
  if (await layer.getByRole('button', { name: 'Reload' }).count() !== 1) throw new Error('Reload icon missing');
  if (await layer.getByRole('button', { name: 'FactBoxes' }).count() !== 1) throw new Error('FactBoxes icon missing');
  await shot('actionbar-card-light');
});
await step('ListPart bar inside the card has no filters and no stray separators', async () => {
  const part = page.locator('[data-part="Acme.Customers.CustomerContactsPart"]');
  await part.scrollIntoViewIfNeeded();
  await checkBar(part.getByRole('group', { name: 'Contacts actions' }), { groups: ['new', 'selection'] });
  await shot('actionbar-part-light');
  await page.goBack();
  await layers().last().waitFor({ state: 'detached' });
});
await step('dark mode', async () => {
  await setTheme(true);
  await page.goto(list);
  await row('AB01').waitFor();
  await page.waitForTimeout(400);
  await shot('actionbar-list-dark');
  await row('AB01').getByRole('checkbox').click();
  await row('AB02').getByRole('checkbox').click();
  await page.getByRole('button', { name: 'Delete 2' }).waitFor();
  await checkBar(bar('Customers actions'), { groups: ['filters', 'new', 'selection', 'promoted', 'menus'] });
  await shot('actionbar-list-selected-dark');
  await page.getByRole('button', { name: 'Clear selection' }).click();
  await row('AB01').locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  const layer = layers().last();
  await layer.getByRole('heading', { name: 'AB01' }).waitFor();
  await page.waitForTimeout(500);
  await shot('actionbar-card-dark');
  const part = page.locator('[data-part="Acme.Customers.CustomerContactsPart"]');
  await part.scrollIntoViewIfNeeded();
  await shot('actionbar-part-dark');
  await page.goBack();
  await layers().last().waitFor({ state: 'detached' });
  await setTheme(false);
});

// Un lector: permiso de leer clientes y ejecutar la lista y la ficha, nada más.
await step('create a read-only role and user', async () => {
  await createPermissionSet(page, base, `BAR-${stamp}`.toUpperCase(), 'Bar readers', [
    { type: 'Table', object: 'acme_customers.customer', permissions: ['Read'] },
    { type: 'Page', object: 'Acme.Customers.CustomerList', permissions: ['Execute'] },
    { type: 'Page', object: 'Acme.Customers.CustomerCard', permissions: ['Execute'] },
  ]);
  await createRole(page, base, `Bar readers ${stamp}`, [`BAR-${stamp}`.toUpperCase()]);
  await createUser(page, base, reader, [`Bar readers ${stamp}`]);
  await signOut(page);
});
await step('a reader sees neither New nor Delete nor their separators, only filters and permitted actions', async () => {
  await signIn(page, base, reader);
  await page.goto(list);
  await row('AB01').waitFor();
  await page.waitForTimeout(600);
  const b = bar('Customers actions');
  if (await b.getByRole('button', { name: 'New', exact: true }).count()) throw new Error('New visible without insert');
  if (await b.getByRole('button', { name: /^Delete/ }).count()) throw new Error('Delete visible without delete permission');
  // Las acciones de página que el lector no puede ejecutar no se ofrecen: sin permiso declarado, las de Process piden
  // Modify (03/12/2026), así que no ve ninguna promocionada; las de Reports y Navigation (Read) siguen en los menús.
  if (await b.getByRole('button', { name: 'Edit list' }).count()) throw new Error('Edit list visible without modify');
  if (await b.getByRole('button', { name: 'Unblock' }).count()) throw new Error('Unblock visible without modify');
  await checkBar(b, { groups: ['filters', 'menus'] });
  await shot('actionbar-reader-list-light');
  await row('AB01').locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  const layer = layers().last();
  await layer.getByRole('heading', { name: 'AB01' }).waitFor();
  await page.waitForTimeout(500);
  const cb = layer.getByRole('group', { name: 'Customer Card actions' });
  if (await cb.getByRole('button', { name: 'Save' }).count()) throw new Error('Save visible without modify');
  if (await cb.getByRole('button', { name: 'Delete', exact: true }).count()) throw new Error('Delete visible without delete permission');
  await checkBar(cb, { groups: ['menus', 'back'] });
  await shot('actionbar-reader-card-light');
  await page.goBack();
  await layers().last().waitFor({ state: 'detached' });
  await setTheme(true);
  await page.goto(list);
  await row('AB01').waitFor();
  await page.waitForTimeout(400);
  await shot('actionbar-reader-list-dark');
  await setTheme(false);
  await page.reload();
  await row('AB01').waitFor();
  await signOut(page);
});

await browser.close();
psql("delete from acme_customers.customer where no like 'AB0%'");
if (errors.length) { console.log('browser errors:'); for (const e of errors) console.log('  ' + e); }
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed || errors.length ? 1 : 0);
