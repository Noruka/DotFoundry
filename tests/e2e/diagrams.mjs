// Recorrido de las páginas de diagrama (Z.Blazor.Diagrams con nodos de Blueprint): la red de clientes de la muestra.
// Un nodo por cliente con su número (subtítulo), su estado (insignia y color de la franja) y sus campos, una flecha por
// fila de customer_link con el tipo como etiqueta y color; seleccionar un nodo lo lleva a la barra y al FactBox; doble
// clic navega a la ficha y atrás vuelve; arrastrar un nodo guarda su posición (sobrevive a recargar); desde el asa de un
// nodo seleccionado se crea un enlace en la tabla y Suprimir lo borra; «Arrange» olvida las posiciones; la acción de la
// página corre sobre los nodos seleccionados; la lista de clientes abre el diagrama desde «Navigate». Crea y borra sus
// propios datos (psql, clientes NET1…NET8, empresa Main).
// Capturas en claro y oscuro: diagram-network-light/dark.png, diagram-card-light.png.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const db = process.env.DOTFOUNDRY_E2E_DB ?? 'dotfoundry_env_default_production';
const sql = (q) => execSync(`psql -h localhost -U postgres -d ${db} -v ON_ERROR_STOP=1 -qAt -c "${q.replace(/"/g, '\\"')}"`, { encoding: 'utf8' }).trim();
const nos = ['NET1', 'NET2', 'NET3', 'NET4', 'NET5', 'NET6', 'NET7', 'NET8'];
const seed = () => {
  sql(`delete from acme_customers.customer_link where company_name = 'Main' and (from_no in ('${nos.join("','")}') or to_no in ('${nos.join("','")}'))`);
  sql(`delete from dotfoundry.diagram_layout where diagram = 'Acme.Customers.CustomerNetworkDiagram'`);
  sql(`delete from acme_customers.customer where company_name = 'Main' and no in ('${nos.join("','")}')`);
  const sys = `gen_random_uuid(), now(), '00000000-0000-0000-0000-000000000000', now(), '00000000-0000-0000-0000-000000000000'`;
  const names = { NET1: 'Northwind Holding', NET2: 'Contoso Parts', NET3: 'Fabrikam Retail', NET4: 'Adventure Works', NET5: 'Tailspin Toys', NET6: 'Wingtip Logistics', NET7: 'Litware Foods', NET8: 'Proseware Labs' };
  const status = { NET3: 1, NET6: 2 };
  for (const no of nos)
    sql(`insert into acme_customers.customer (company_name, no, name, credit_limit, blocked, kind, status, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values ('Main', '${no}', '${names[no]}', 1000, false, 0, ${status[no] ?? 0}, ${sys})`);
  // Tres capas: NET1 → NET2, NET3 → NET5, NET6 → NET7; NET4 enlaza con NET6 y NET8 queda suelto.
  for (const [from, to, kind] of [['NET1', 'NET2', 1], ['NET1', 'NET3', 2], ['NET2', 'NET5', 0], ['NET3', 'NET5', 3], ['NET3', 'NET6', 0], ['NET5', 'NET7', 2], ['NET4', 'NET6', 1]])
    sql(`insert into acme_customers.customer_link (company_name, from_no, to_no, kind, system_id, system_created_at, system_created_by, system_modified_at, system_modified_by) values ('Main', '${from}', '${to}', ${kind}, ${sys})`);
};
seed();

const browser = await chromium.launch();
const errors = [];
let failed = 0;
let current = 'start';
const diagramUrl = base + '/customer-network';
const makePage = async (dark) => {
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
  page.setDefaultTimeout(8000);
  page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
  page.on('pageerror', e => errors.push(`pageerror (${current}): ` + e.message));
  page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
  await page.addInitScript((d) => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: d })), dark);
  await signIn(page, base);
  return page;
};
const page = await makePage(false);
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { current = name; try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const card = () => page.locator('[data-card]');
const diagram = () => page.locator('[data-diagram="Acme.Customers.CustomerNetworkDiagram"]');
const node = (no) => diagram().locator(`.diagram-node:has([data-field="No"]:has-text("${no}"))`);
const links = () => diagram().locator('.diagram-link');
const center = async (locator) => { const b = await locator.boundingBox(); return { x: b.x + b.width / 2, y: b.y + b.height / 2 }; };
const drag = async (from, to, steps = 12) => {
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  for (let i = 1; i <= steps; i++) await page.mouse.move(from.x + (to.x - from.x) * i / steps, from.y + (to.y - from.y) * i / steps);
  await page.mouse.up();
};
const settle = () => page.waitForTimeout(700);
// Posición (left/top) con la que Z.Blazor.Diagrams pinta un nodo: lo que se guarda en dotfoundry.diagram_layout.
const position = (no) => node(no).evaluate(e => ({ x: parseFloat(e.style.left), y: parseFloat(e.style.top) }));

await step('the diagram shows a node per customer and an arrow per link, with its label', async () => {
  await page.goto(diagramUrl);
  await page.getByRole('heading', { name: 'Customer Network' }).waitFor();
  for (const no of nos) await node(no).waitFor();
  // El estado va como insignia en la cabecera del nodo y da color a la franja (Accent): NET3 en espera, NET6 cerrado.
  await node('NET3').locator('[data-badge="Status"] [data-style="Attention"]').filter({ hasText: 'On hold' }).waitFor();
  await node('NET3').locator('[data-accent="Attention"]').waitFor();
  await node('NET6').locator('[data-accent="Unfavorable"]').waitFor();
  await node('NET1').locator('[data-accent="Favorable"]').waitFor();
  await node('NET1').locator('[data-field="Balance"]').waitFor();
  expect(await links().count() >= 7, 'links drawn: ' + await links().count());
  await diagram().locator('[data-link-label]', { hasText: 'Supplier' }).first().waitFor();
  await diagram().locator('[data-link-label]', { hasText: 'Competitor' }).waitFor();
  // El tipo también da color a la flecha (Style): una de competidor va en el color de peligro del tema.
  const stroke = await diagram().locator('.diagram-link', { hasText: 'Competitor' }).locator('path').first().getAttribute('stroke');
  expect(stroke === 'var(--destructive)', 'competitor link stroke: ' + stroke);
  await page.getByText(/Links editable/).waitFor();
  // Colocación en capas de izquierda a derecha: NET1 (sin enlaces de entrada) a la izquierda de NET2 y NET3, y NET5 más a la derecha.
  await settle();
  const p1 = await position('NET1'); const p2 = await position('NET2'); const p3 = await position('NET3'); const p5 = await position('NET5');
  expect(p1.x < p2.x && p1.x < p3.x, `layered: NET1 ${p1.x}, NET2 ${p2.x}, NET3 ${p3.x}`);
  expect(p2.x === p3.x && p2.y !== p3.y, 'NET2 and NET3 share the second layer');
  expect(p5.x > p2.x, 'NET5 is in the third layer');
  // Con aire: la separación declarada (56 entre nodos) queda entre NET2 y NET3.
  expect(Math.abs(p3.y - p2.y) >= 56 + 100, `vertical spacing ${Math.abs(p3.y - p2.y)}`);
  await shot('diagram-network-light');
});
await step('selecting a node shows it in the bar and in the FactBox', async () => {
  await page.mouse.click(...Object.values(await center(node('NET2'))));
  await node('NET2').locator('[data-selected="true"]').waitFor();
  await diagram().locator('[data-current-node]', { hasText: 'NET2' }).waitFor();
  await diagram().locator('[data-factbox="Acme.Customers.CustomerDetailsFactBox"]').getByText('Credit Limit').waitFor();
});
await step('dragging a node saves its position and it survives a reload', async () => {
  const before = await position('NET4');
  const from = await center(node('NET4'));
  await drag(from, { x: from.x + 180, y: from.y + 120 });
  await settle();
  const after = await position('NET4');
  expect(after.x > before.x + 100 && after.y > before.y + 60, `moved: ${JSON.stringify(before)} -> ${JSON.stringify(after)}`);
  await page.waitForTimeout(900);   // el guardado espera medio segundo tras el último movimiento
  const saved = sql(`select count(*) from dotfoundry.diagram_layout where diagram = 'Acme.Customers.CustomerNetworkDiagram'`);
  expect(saved === '1', 'saved positions: ' + saved);
  await page.goto(diagramUrl);
  await node('NET4').waitFor();
  await settle();
  const reloaded = await position('NET4');
  expect(Math.abs(reloaded.x - after.x) < 2 && Math.abs(reloaded.y - after.y) < 2, `reloaded: ${JSON.stringify(reloaded)} vs ${JSON.stringify(after)}`);
});
await step('double click navigates to the customer card and Back returns to the diagram', async () => {
  await page.mouse.dblclick(...Object.values(await center(node('NET2'))));
  await card().first().getByRole('heading', { name: 'NET2' }).waitFor();
  await page.waitForURL(/\/customers\/NET2$/);
  await page.waitForTimeout(400);
  await shot('diagram-card-light');
  await card().first().getByRole('button', { name: 'Back', exact: true }).click();
  await page.waitForURL(/\/customer-network$/);
  await node('NET2').waitFor();
  await settle();
});
await step('dragging from the handle of a selected node to another creates a link row', async () => {
  const before = await links().count();
  await page.mouse.click(...Object.values(await center(node('NET2'))));
  await node('NET2').locator('[data-selected="true"]').waitFor();
  const handle = diagram().locator('.diagram-control.executable');
  await handle.waitFor();
  await drag(await center(handle), await center(node('NET4')), 20);
  await page.getByText('Link created.').waitFor();
  await page.waitForTimeout(400);
  expect(await links().count() === before + 1, `links after create: ${await links().count()} (before ${before})`);
  const row = sql(`select kind || ' ' || system_id from acme_customers.customer_link where company_name = 'Main' and from_no = 'NET2' and to_no = 'NET4'`);
  expect(row.startsWith('0 '), 'link row kind: ' + JSON.stringify(row));
  await diagram().locator(`.diagram-link[data-link-id="${row.slice(2)}"] [data-link-label]`, { hasText: 'Partner' }).waitFor();
});
await step('selecting the new link and pressing Delete removes the row', async () => {
  const before = await links().count();
  // El enlace nuevo se localiza por el id de su fila. Se selecciona con el evento de puntero sobre su <g>, como hace
  // Z.Blazor.Diagrams, porque el centro del trazo ortogonal no cae sobre la línea.
  const id = sql(`select system_id from acme_customers.customer_link where company_name = 'Main' and from_no = 'NET2' and to_no = 'NET4'`);
  const link = diagram().locator(`.diagram-link[data-link-id="${id}"]`);
  await link.waitFor();
  await link.dispatchEvent('pointerdown', { bubbles: true, button: 0, pointerId: 1 });
  await link.dispatchEvent('pointerup', { bubbles: true, button: 0, pointerId: 1 });
  await page.waitForTimeout(300);
  await diagram().getByRole('button', { name: 'Delete link' }).click();
  await page.waitForTimeout(600);
  expect(await links().count() === before - 1, `links after delete: ${await links().count()} (before ${before})`);
  const row = sql(`select count(*) from acme_customers.customer_link where company_name = 'Main' and from_no = 'NET2' and to_no = 'NET4'`);
  expect(row === '0', 'link rows left: ' + row);
});
await step('Arrange forgets the saved positions', async () => {
  await diagram().getByRole('button', { name: 'Arrange' }).click();
  await page.getByText('The nodes were arranged again.').waitFor();
  const saved = sql(`select count(*) from dotfoundry.diagram_layout where diagram = 'Acme.Customers.CustomerNetworkDiagram'`);
  expect(saved === '0', 'saved positions after arrange: ' + saved);
});
await step('a page action runs on the selected nodes', async () => {
  await page.mouse.click(...Object.values(await center(node('NET3'))));
  await node('NET3').locator('[data-selected="true"]').waitFor();
  await diagram().getByRole('button', { name: 'Contacted today' }).click();
  await page.getByText('1 customer(s) marked as contacted today.').waitFor();
  const contacted = sql(`select count(*) from acme_customers.customer where company_name = 'Main' and no = 'NET3' and last_contact_at > now() - interval '1 minute'`);
  expect(contacted === '1', 'contacted rows: ' + contacted);
});
await step('the customer list opens the diagram from Navigate and the old address redirects', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('button', { name: 'Navigate' }).click();
  await page.getByRole('menuitem', { name: 'Customer network' }).click();
  await page.waitForURL(/\/customer-network$/);
  await page.getByRole('heading', { name: 'Customer Network', level: 1 }).waitFor();
  await diagram().locator('.diagram-node').first().waitFor();
  await page.goto(base + '/page/Acme.Customers.CustomerNetworkDiagram');
  await page.waitForURL(/\/customer-network$/);
  await node('NET1').waitFor();
});
await step('dark mode', async () => {
  const dark = await makePage(true);
  await dark.goto(diagramUrl);
  await dark.getByRole('heading', { name: 'Customer Network' }).waitFor();
  await dark.locator('.diagram-node').nth(3).waitFor();
  await dark.waitForTimeout(900);
  await dark.screenshot({ path: `${out}/diagram-network-dark.png` });
  await dark.close();
});

// Limpieza: los clientes de prueba, sus enlaces (en cascada) y sus posiciones.
sql(`delete from acme_customers.customer where company_name = 'Main' and no in ('${nos.join("','")}')`);
sql(`delete from dotfoundry.diagram_layout where diagram = 'Acme.Customers.CustomerNetworkDiagram'`);
await browser.close();
if (errors.length) { console.log('ERRORS'); for (const e of errors) console.log(' ', e); }
if (failed || errors.length) process.exit(1);
console.log('diagrams: all good');
