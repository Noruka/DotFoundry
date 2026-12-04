// Recorrido de los controles de Blueprint que una página declara sin escribir UI (10/10/2026): la ficha del cliente en
// FastTabs (grupos plegables con resumen de los campos promovidos, «Show more», descripciones y ayudas), los editores
// nuevos (grupo de botones, radio, máscara, hora, etiquetas, estrellas, deslizador, contador, selector múltiple, casilla,
// color, texto enriquecido, imagen), las insignias con estilo y los enlaces en la lista, el código de barras, el QR y la
// barra de progreso del FactBox, la misma ficha en pestañas (con editor Markdown) y el tooltip de una acción.
// Crea y borra su propio cliente.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
page.setDefaultTimeout(8000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 400) errors.push(`http ${r.status()} ${r.url()}`); });
await signIn(page, base);
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const layers = () => page.locator('[data-card]');
const fillField = async (scope, id, text) => { const f = scope.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const list = base + '/customers';
const no = 'K' + String(Date.now() % 100000).padStart(5, '0');
// Un PNG de 1×1 para el campo de imagen.
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };

await step('new customer card opens as FastTabs with the declared groups', async () => {
  await page.goto(list);
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('button', { name: 'New' }).click();
  const layer = layers().first();
  await layer.getByRole('heading', { name: 'New customer' }).waitFor();
  await layer.locator('[data-layout="fasttabs"]').waitFor();
  for (const g of ['General', 'Commercial', 'Credit', 'Notes', 'Statistics']) await layer.locator(`[data-group="${g}"]`).waitFor();
  // Notes y Statistics se declaran Collapsed(): llegan plegados; los demás, abiertos.
  const state = async (g) => layer.locator(`[data-group="${g}"] button[aria-expanded]`).first().getAttribute('aria-expanded');
  expect(await state('General') === 'true' && await state('Notes') === 'false' && await state('Statistics') === 'false', 'collapsed state wrong');
  await layer.getByText('Identification and how to reach the customer.').waitFor();   // Description del grupo
  await layer.getByText('Nine digits; the spaces are added for you.').waitFor();       // Help de un campo
});
await step('toggle group, radio, masked phone, url, time, email', async () => {
  const layer = layers().first();
  await fillField(layer, 'No', no);
  await page.getByText('Row created.').waitFor();   // guardado automático al completar la clave (Shiruka, 10/10/2026)
  await fillField(layer, 'Name', 'Componentes S.L.');
  await layer.locator('#field-Status').getByRole('radio', { name: 'On hold' }).click();
  await layer.locator('#field-Priority').getByRole('radio', { name: 'High' }).click();
  await fillField(layer, 'Email', 'hola@componentes.example');
  await fillField(layer, 'Phone', '612345678');
  expect(await layer.locator('#field-Phone').inputValue() === '612 345 678', 'mask not applied: ' + await layer.locator('#field-Phone').inputValue());
  await fillField(layer, 'Website', 'https://componentes.example');
  await layer.locator('#field-OpeningTime').fill('09');
  await layer.locator('#field-OpeningTime-minute').fill('30');
  await layer.locator('#field-OpeningTime-minute').press('Tab');
});
await step('show more reveals the additional fields (checkbox)', async () => {
  const layer = layers().first();
  const general = layer.locator('[data-group="General"]');
  expect(await general.locator('#field-Newsletter').isVisible() === false, 'additional field visible before Show more');
  await general.locator('[data-action="show-more"]').click();
  await general.locator('#field-Newsletter').waitFor({ state: 'visible' });
  await general.locator('#field-Newsletter').click();
  await general.locator('#field-Newsletter[aria-checked="true"]').waitFor();
});
await step('multi select, tags, rating, slider, stepper, color', async () => {
  const layer = layers().first();
  const commercial = layer.locator('[data-group="Commercial"]');
  await commercial.locator('#field-Channels').getByRole('combobox').click();
  await page.getByRole('option', { name: 'Phone' }).click();
  // La lista del selector se cierra con su botón.
  await page.getByRole('button', { name: 'Close', exact: true }).last().click();
  await commercial.locator('#field-Channels').getByText('Phone').waitFor();
  const tags = commercial.locator('#field-Tags input');
  await tags.fill('vip'); await tags.press('Enter'); await tags.fill('north'); await tags.press('Enter');
  await commercial.locator('#field-Tags').getByText('north').waitFor();
  const rating = commercial.locator('#field-Rating [role="radiogroup"]');
  await rating.focus(); await rating.press('4');
  const slider = commercial.locator('#field-DiscountPct [role="slider"]');
  await slider.focus(); await slider.press('PageUp');   // 10% del rango 0..50 = 5
  await commercial.locator('#field-DiscountPct').getByText(/^5[.,]0$/).waitFor();
  const stepper = commercial.locator('#field-MonthlyOrders');
  await stepper.focus();
  for (let i = 0; i < 3; i++) { await stepper.press('ArrowUp'); await page.waitForTimeout(250); }   // cada paso viaja al servidor
  await stepper.press('Tab');
  expect(await stepper.inputValue() === '3', 'stepper value: ' + await stepper.inputValue());
  await commercial.locator('#field-Color button').waitFor();
  await commercial.getByRole('progressbar').waitFor();   // Satisfaction: de solo lectura, 50 por defecto
  await page.waitForTimeout(300);
  await shot('components-card-light');
});
await step('rich text and image in the collapsed Notes group', async () => {
  const layer = layers().first();
  const notes = layer.locator('[data-group="Notes"]');
  await notes.locator('button[aria-expanded]').first().click();
  const editor = notes.locator('#field-Notes [contenteditable="true"]');
  await editor.waitFor();
  await editor.click(); await editor.type('Prefers **morning** deliveries.');
  await page.waitForTimeout(400);   // el editor avisa del cambio con 150 ms de retardo; un repintado antes lo perdería
  await notes.locator('#field-Logo').setInputFiles({ name: 'logo.png', mimeType: 'image/png', buffer: png });
  await notes.locator('[data-control="file"] img').waitFor();
});
await step('saved: the list shows the badge, stars and e-mail link', async () => {
  const layer = layers().first();
  // Lo escrito queda en el registro y Back lo escribe.
  await layer.locator('[data-save-state="pending"]').waitFor();
  await layer.getByRole('heading', { name: no }).waitFor();
  await layer.getByRole('button', { name: 'Back', exact: true }).click();
  await layer.waitFor({ state: 'detached' });
  const row = page.locator('tbody tr').filter({ hasText: no });
  await row.locator('[data-style="Attention"]').filter({ hasText: 'On hold' }).waitFor();
  await row.locator('a[href^="mailto:"]').waitFor();
  await row.locator('[role="radiogroup"]').waitFor();   // estrellas de solo lectura
  await page.waitForTimeout(300);
  await shot('components-list-light');
});
await step('reopen: every value came back through its control', async () => {
  await page.locator('tbody tr').filter({ hasText: no }).locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  // La clave abre la ficha como página completa (no como capa): no lleva [data-card], así que se busca en la página.
  const layer = page;
  await layer.getByRole('heading', { name: no }).waitFor();
  expect(await layer.locator('#field-Status').getByRole('radio', { name: 'On hold' }).getAttribute('aria-checked') === 'true', 'status lost');
  expect(await layer.locator('#field-Priority').getByRole('radio', { name: 'High' }).getAttribute('aria-checked') === 'true', 'priority lost');
  expect(await layer.locator('#field-Phone').inputValue() === '612 345 678', 'phone lost');
  expect(await layer.locator('#field-OpeningTime').inputValue() === '09', 'time lost: ' + await layer.locator('#field-OpeningTime').inputValue());
  await layer.locator('#field-Channels').getByText('Phone').waitFor();
  await layer.locator('#field-Tags').getByText('vip').waitFor();
  expect(await layer.locator('#field-MonthlyOrders').inputValue() === '3', 'stepper lost');
  await layer.locator('#field-DiscountPct').getByText(/^5[.,]0$/).waitFor();
  await layer.locator('[data-group="General"] [data-action="show-more"]').click();
  expect(await layer.locator('#field-Newsletter').getAttribute('aria-checked') === 'true', 'newsletter lost');
  // El plegado de los grupos se recuerda por página en la sesión: Notes puede estar ya abierto desde el paso anterior.
  const notesHead = layer.locator('[data-group="Notes"] button[aria-expanded]').first();
  if (await notesHead.getAttribute('aria-expanded') !== 'true') await notesHead.click();
  await layer.locator('[data-group="Notes"] [data-control="file"] img').waitFor();
  await layer.locator('#field-Notes').getByText('morning').waitFor();
});
await step('a collapsed FastTab summarises its promoted fields', async () => {
  const layer = layers().first();
  const general = layer.locator('[data-group="General"]');
  await general.locator('button[aria-expanded]').first().click();
  await general.locator('[data-promoted="Name"]').getByText('Componentes S.L.').waitFor();
  await general.locator('[data-promoted="Status"]').getByText('On hold').waitFor();
  await general.locator('button[aria-expanded]').first().click();
  await general.locator('#field-Name').waitFor({ state: 'visible' });
});
await step('factbox: barcode, QR code and progress bar', async () => {
  const layer = layers().first();
  const box = layer.locator('[data-factbox="Acme.Customers.CustomerDetailsFactBox"]');
  await box.waitFor();
  await box.locator('[data-slot="barcode"] svg').waitFor();
  await box.locator('[data-slot="qr-code"] svg').waitFor();
  await box.getByRole('progressbar').waitFor();
  await box.locator('[data-style="Attention"]').waitFor();
});
await step('action tooltip', async () => {
  const layer = layers().first();
  await layer.locator('[data-page-action="ContactedToday"]').hover();
  await page.getByRole('tooltip').filter({ hasText: 'Sets the last contact to now' }).waitFor();
});
await step('the same card in tabs, with a markdown editor', async () => {
  const layer = layers().first();
  await layer.locator('[data-page-action-menu="Navigation"]').click();
  await page.getByRole('menuitem', { name: 'Customer (tabs)' }).click();
  const tabs = layers().first();
  await tabs.locator('[data-layout="tabs"]').waitFor();
  if (!/\/customer-tabs\//.test(page.url())) throw new Error('unexpected address ' + page.url());
  await tabs.getByRole('tab', { name: 'Commercial' }).click();
  await tabs.locator('#field-DiscountPct').waitFor();   // Stepper en esta ficha
  await tabs.getByRole('tab', { name: 'Notes' }).click();
  await tabs.locator('textarea#field-Notes').waitFor();  // editor Markdown
  await tabs.getByText('Markdown here, rich text on the main card').waitFor();
  await page.waitForTimeout(300);
  await shot('components-tabs-light');
  await tabs.getByRole('button', { name: 'Back', exact: true }).click();
  await layers().first().locator('[data-layout="fasttabs"]').waitFor();
});
await step('dark mode', async () => {
  await page.evaluate(() => localStorage.setItem('bb-theme', JSON.stringify({ isDarkMode: true })));
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: no }).locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  await layers().first().locator('[data-layout="fasttabs"]').waitFor();
  await page.waitForTimeout(600);
  await shot('components-card-dark');
});
await step('clean up', async () => {
  await page.evaluate(() => localStorage.removeItem('bb-theme'));
  await page.goto(list);
  await page.locator('tbody tr').filter({ hasText: no }).locator('td').nth(1).getByRole('button').click();   // la clave abre la ficha
  const layer = layers().first();
  await layer.getByRole('heading', { name: no }).waitFor();
  await layer.getByRole('button', { name: 'Delete', exact: true }).first().click();
  await page.locator('[role="dialog"], [role="alertdialog"]').filter({ hasText: 'Delete' }).filter({ hasText: '?' }).last().getByRole('button', { name: 'Delete', exact: true }).click();
  await layer.waitFor({ state: 'detached' });
  await page.locator('tbody tr').filter({ hasText: no }).waitFor({ state: 'detached' });
});

await browser.close();
if (errors.length) { console.log('errors:\n' + errors.join('\n')); failed++; }
console.log(failed ? `FAILED ${failed}` : 'ALL OK');
