// Recorrido de las extensiones de ejemplo Northwind (tests/Fixtures/Northwind.*), que el host de desarrollo carga con
// DotFoundry:SampleExtensions=true: las listas y fichas de los cinco dominios con sus datos de partida, la ficha de cuenta
// del CRM ampliada por soporte y suscripciones (extensiones de página de dos extensiones), FactBoxes, subpáginas, diagramas,
// una acción de página con su mensaje y el Role Center de cada perfil. Falla si la consola o la red dan errores.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const layer = () => page.locator('[data-card]').first();

// Cada lista abre por su dirección legible y enseña una fila sembrada por la instalación de la extensión.
const lists = [
  ['accounts', 'Accounts', 'Northwind Traders Europe'],
  // Acme.Customers también tiene una página «Contacts»: con dos captions iguales la dirección lleva la extensión delante.
  ['northwind-crm/contacts', 'Contacts', 'Maria Garcia'],
  ['opportunities', 'Opportunities', 'Northwind Traders Europe'],
  ['activities', 'Activities', 'Kick-off with the CIO'],
  ['tickets', 'Tickets', 'Cannot export the monthly report'],
  ['sla-policies', 'SLA Policies', 'Premium'],
  ['agents', 'Agents', 'Eva Ruiz'],
  ['projects', 'Projects', 'WEB-2026'],
  ['tasks', 'Tasks', 'Design'],
  ['timesheet', 'Timesheet', 'Tokens and components'],
  ['bookings', 'Bookings', 'Contoso interview'],
  ['resources', 'Resources', 'ROOM-A'],
  ['services', 'Services', 'MEET-1H'],
  ['plans', 'Plans', 'BUSINESS'],
  ['subscriptions', 'Subscriptions', 'Northwind Traders Europe'],
  ['subscription-invoices', 'Subscription Invoices', null],
];
for (const [path, heading, text] of lists) {
  await step('list ' + path, async () => {
    await page.goto(`${base}/${path}`);
    await page.getByRole('heading', { name: heading, exact: true }).waitFor();
    if (text) await page.getByText(text).first().waitFor();
    await page.waitForTimeout(400);
    await shot('samples-list-' + path.replace('/', '-'));
  });
}

await step('account card: CRM parts plus support and subscriptions from other extensions', async () => {
  await page.goto(base + '/accounts/NW-1010');
  const card = layer();
  await card.getByRole('heading', { name: 'NW-1010' }).waitFor();
  // Grupo «Support» y sus partes los añaden Helpdesk y Subscriptions con [ExtendsPage(typeof(AccountCard))].
  await card.getByText('Support', { exact: true }).first().waitFor();
  for (const part of ['Northwind.Crm.AccountContactsPart', 'Northwind.Crm.AccountOpportunitiesPart', 'Northwind.Helpdesk.AccountTicketsPart', 'Northwind.Subscriptions.AccountSubscriptionsPart'])
    await card.locator(`[data-part="${part}"]`).waitFor();
  await card.locator('[data-factbox="Northwind.Crm.AccountStatisticsFactBox"]').waitFor();
  // La relación y los calculados de la extensión de tabla del helpdesk: agente, su e-mail y los tickets abiertos.
  const email = card.getByLabel('Agent E-Mail');
  await email.waitFor();
  // Los calculados de solo lectura son enlaces de drill-down (03/12/2026): se lee su texto.
  const text = async (l) => (await l.innerText()).trim();
  if (await text(email) !== 'eva@northwind.example') throw new Error('agent e-mail: ' + await text(email));
  if (await text(card.getByLabel('Open Tickets')) !== '1') throw new Error('open tickets: ' + await text(card.getByLabel('Open Tickets')));
  await page.waitForTimeout(600);
  await shot('samples-account-card');
});
await step('ticket card with SLA factbox and messages part', async () => {
  await page.goto(base + '/tickets');
  await page.getByRole('heading', { name: 'Tickets', exact: true }).waitFor();
  await page.goto(base + '/tickets/1');
  const card = layer();
  await card.locator('[data-factbox="Northwind.Helpdesk.TicketSlaFactBox"]').waitFor();
  await card.locator('[data-part="Northwind.Helpdesk.TicketMessagesPart"]').waitFor();
  await page.waitForTimeout(500);
  await shot('samples-ticket-card');
});
await step('agent linked to my user: «Assign to me» and the «My tickets» view (%me)', async () => {
  await page.goto(base + '/agents/ADMIN');
  const user = layer().getByRole('combobox', { name: 'User' });
  await page.waitForTimeout(400);
  // Elegir la opción ya elegida la quita (el combobox alterna): en una segunda pasada el agente ya está enlazado.
  if (!await user.getByText(/ADMIN/).count()) {
    await user.click();
    const search = page.getByPlaceholder('Search…');
    await search.waitFor();
    await search.fill('admin');
    await page.getByRole('option', { name: /^ADMIN · / }).click();
    await user.getByText(/ADMIN/).waitFor();
    await page.waitForTimeout(800);   // guardado automático al aceptar el campo
  }
  await page.goto(base + '/tickets/2');
  await page.getByRole('button', { name: 'Assign to me' }).click();
  await page.getByText('Assigned to Administrator.').waitFor();
  await page.goto(base + '/tickets');
  await page.getByRole('heading', { name: 'Tickets', exact: true }).waitFor();
  if (!await page.locator('[data-filter-pane]').count()) await page.locator('[data-toggle="filters"]').first().click();
  await page.locator('[data-view="My tickets"]').click();
  await page.waitForURL(/AgentUser=/);
  if (!decodeURIComponent(page.url()).includes('AgentUser=%me')) throw new Error('view filter: ' + page.url());
  // El ticket de EVA sale de la lista cuando el grid aplica el filtro; el asignado al administrador se queda.
  await page.getByText('Cannot export the monthly report').waitFor({ state: 'detached' });
  await page.getByText('Question about invoices').waitFor();
  await page.waitForTimeout(400);
  await shot('samples-my-tickets');
});
await step('project card in tabs and subscription card', async () => {
  await page.goto(base + '/projects/WEB-2026');
  await layer().locator('[data-part="Northwind.Projects.ProjectTasksPart"]').waitFor({ state: 'attached' });
  await page.waitForTimeout(500);
  await shot('samples-project-card');
  await page.goto(base + '/subscriptions/1');
  await layer().locator('[data-factbox="Northwind.Subscriptions.SubscriptionBillingFactBox"]').waitFor();
  await page.waitForTimeout(500);
  await shot('samples-subscription-card');
});
await step('resource card and booking card', async () => {
  await page.goto(base + '/resources/ROOM-A');
  await layer().locator('[data-part="Northwind.Bookings.ResourceServicesPart"]').waitFor();
  await page.waitForTimeout(400);
  await shot('samples-resource-card');
  await page.goto(base + '/bookings/1');
  await layer().locator('[data-factbox="Northwind.Bookings.BookingResourceFactBox"]').waitFor();
  await page.waitForTimeout(400);
  await shot('samples-booking-card');
});
await step('diagrams: account hierarchy and task dependencies', async () => {
  await page.goto(base + '/account-hierarchy');
  await page.getByText('Northwind Group').first().waitFor();
  await page.waitForTimeout(1200);
  await shot('samples-account-hierarchy');
  await page.goto(base + '/task-dependencies');
  await page.getByText('Design').first().waitFor();
  await page.waitForTimeout(1200);
  await shot('samples-task-dependencies');
});
await step('report action on opportunities shows the forecast', async () => {
  await page.goto(base + '/opportunities');
  await page.getByRole('heading', { name: 'Opportunities', exact: true }).waitFor();
  await page.getByText('Northwind Traders Europe').first().waitFor();
  await page.waitForTimeout(500);
  await page.getByRole('button', { name: 'Reports' }).click();
  await page.getByRole('menuitem', { name: 'Forecast' }).click();
  await page.getByText(/weighted/i).first().waitFor();
  await shot('samples-forecast');
});
for (const profile of ['Sales Representative', 'Support Agent', 'Project Manager', 'Front Desk', 'Billing Manager']) {
  await step('role center ' + profile, async () => {
    await page.goto(base + '/');
    await page.getByRole('button', { name: 'Choose my profile' }).click();
    await page.getByRole('menuitem', { name: new RegExp(profile, 'i') }).click();
    await page.getByRole('heading', { level: 1, name: profile }).waitFor();
    await page.waitForTimeout(1500);
    await shot('samples-rolecenter-' + profile.toLowerCase().replace(/\W+/g, '-'));
  });
}
await step('back to the default profile', async () => {
  await page.getByRole('button', { name: 'Choose my profile' }).click();
  await page.getByRole('menuitem', { name: /Use the default profile/ }).click();
});

if (errors.length) { failed++; console.log('errors:\n  ' + [...new Set(errors)].join('\n  ')); }
await browser.close();
console.log(failed ? `${failed} step(s) failed` : 'all steps passed');
process.exit(failed ? 1 : 0);
