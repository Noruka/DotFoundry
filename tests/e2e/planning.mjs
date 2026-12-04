// Calendario, kanban y Gantt (punto 5) sobre las extensiones de ejemplo: arrastrar guarda pasando por las mismas
// validaciones que la ficha y un rechazo deja las cosas como estaban con el error a la vista. Necesita las muestras (host
// de desarrollo). Siembra sus citas por psql y deja tareas y citas como estaban.
import { chromium } from 'playwright';
import { execSync } from 'node:child_process';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const out = process.env.OUT ?? 'out';
const psql = (sql) => execSync(`psql -h localhost -U postgres -d dotfoundry_env_default_production -v ON_ERROR_STOP=1 -qAt -c "${sql}"`, { encoding: 'utf8' }).trim();
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 950 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
// Arrastre con el ratón en pasos, como una persona: Sortable.js, el Scheduler y el Gantt escuchan los eventos de puntero.
const drag = async (from, to) => {
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  for (let i = 1; i <= 12; i++) await page.mouse.move(from.x + (to.x - from.x) * i / 12, from.y + (to.y - from.y) * i / 12);
  await page.waitForTimeout(150);
  await page.mouse.up();
};
const center = async (locator) => { const b = await locator.boundingBox(); return { x: b.x + b.width / 2, y: b.y + b.height / 2 }; };
const until = async (fn, what) => { for (let i = 0; i < 40; i++) { if (await fn()) return; await page.waitForTimeout(250); } throw new Error('timed out waiting for ' + what); };

const tasks = psql("select no || ',' || state || ',' || board_order || ',' || coalesce(start_date::text, '') || ',' || coalesce(due_date::text, '') || ',' || percent_complete from northwind_projects.task where company_name = 'Main' order by no").split('\n');
const restoreTasks = () => {
  for (const row of tasks) {
    const [no, state, order, start, due, percent] = row.split(',');
    psql(`update northwind_projects.task set state = ${state}, board_order = ${order}, start_date = ${start ? `'${start}'` : 'null'}, due_date = ${due ? `'${due}'` : 'null'}, percent_complete = ${percent} where company_name = 'Main' and no = ${no}`);
  }
};
const task = (title) => psql(`select state || ',' || board_order || ',' || start_date || ',' || due_date from northwind_projects.task where company_name = 'Main' and title = '${title}'`);

await signIn(page, base);

await step('the task board drops a card into another column and saves state and order', async () => {
  await page.goto(env + '/task-board');
  const progress = page.locator('[data-kanban-column="InProgress"]');
  const card = page.locator('[data-kanban-column="ToDo"] [data-planning-item]').filter({ hasText: 'Migrate content' });
  await card.waitFor();
  await page.waitForTimeout(1000);   // Sortable.js se engancha tras el primer pintado
  const target = progress.locator('[data-planning-item]').first();
  const box = await target.boundingBox();
  await drag(await center(card), { x: box.x + box.width / 2, y: box.y + 8 });
  await until(async () => task('Migrate content').startsWith('1,10,'), 'Migrate content in progress, first');
  if (!task('Build pages').startsWith('1,20,')) throw new Error('Build pages: ' + task('Build pages'));
  await progress.locator('[data-planning-item]').filter({ hasText: 'Migrate content' }).waitFor();
  await shot('planning-board');
});

await step('a blocked task does not leave its column and the board says why', async () => {
  const card = page.locator('[data-kanban-column="ToDo"] [data-planning-item]').filter({ hasText: 'Launch' });
  await drag(await center(card), await center(page.locator('[data-kanban-column="Review"] [data-slot="card-content"], [data-kanban-column="Review"]').last()));
  await page.locator('[data-planning-error]').getByText(/must be finished first/).waitFor();
  if (!task('Launch').startsWith('0,')) throw new Error('Launch moved: ' + task('Launch'));
  await page.locator('[data-kanban-column="ToDo"] [data-planning-item]').filter({ hasText: 'Launch' }).waitFor();
});

restoreTasks();

await step('the Gantt chart moves a bar and saves the new dates', async () => {
  await page.goto(env + '/project-plan');
  await page.getByRole('group', { name: 'Zoom' }).getByRole('button', { name: 'Day', exact: true }).click();
  const bars = page.locator('[data-gantt-bar][aria-label^="Migrate content"]');
  await bars.waitFor();
  await bars.scrollIntoViewIfNeeded();
  const before = task('Migrate content').split(',');
  const days = (Date.parse(before[3]) - Date.parse(before[2])) / 86400000 + 1;
  const box = await bars.boundingBox();
  const perDay = box.width / days;
  await drag({ x: box.x + box.width / 2, y: box.y + box.height / 2 }, { x: box.x + box.width / 2 + perDay * 3, y: box.y + box.height / 2 });
  const shift = (d) => new Date(Date.parse(d) + 3 * 86400000).toISOString().slice(0, 10);
  await until(async () => task('Migrate content').split(',')[2] === shift(before[2]), 'start moved three days');
  if (task('Migrate content').split(',')[3] !== shift(before[3])) throw new Error('due date: ' + task('Migrate content'));
  await shot('planning-gantt');
});

restoreTasks();

// Dos citas propias hoy en la sala A (abierta todos los días de 8 a 20): una a las 12:00 y otra a las 15:00.
const today = new Date().toISOString().slice(0, 10);
psql("delete from northwind_bookings.booking where customer_name like 'Planning e2e%'");
psql(`insert into northwind_bookings.booking (company_name, system_id, resource_code, service_code, date, start_time, end_time, status, customer_name, attendees, price, paid) values
  ('Main', gen_random_uuid(), 'ROOM-A', 'MEET-1H', '${today}', '12:00', '13:00', 1, 'Planning e2e noon', 2, 0, false),
  ('Main', gen_random_uuid(), 'ROOM-A', 'MEET-1H', '${today}', '15:00', '16:00', 1, 'Planning e2e afternoon', 2, 0, false)`);
const booking = (name) => psql(`select start_time || '-' || end_time from northwind_bookings.booking where company_name = 'Main' and customer_name = '${name}'`);

await step('the calendar moves an appointment one hour later', async () => {
  await page.goto(env + '/booking-calendar');
  await page.getByRole('button', { name: 'Day', exact: true }).click();
  await page.waitForTimeout(1000);   // el módulo de arrastre del Scheduler se engancha tras pintar
  const chip = page.locator('[data-planning-item]').filter({ hasText: 'Planning e2e noon' });
  await chip.waitFor();
  await chip.evaluate(e => e.scrollIntoView({ block: 'center' }));
  const from = await center(chip);
  const slot = 40;   // 15 minutos por hueco en la muestra
  await drag(from, { x: from.x, y: from.y + slot * 4 });
  await until(async () => booking('Planning e2e noon') === '13:00:00-14:00:00', 'noon booking at 13:00');
  await shot('planning-calendar');
});

await step('an overlapping move is refused and the appointment stays', async () => {
  const chip = page.locator('[data-planning-item]').filter({ hasText: 'Planning e2e noon' });
  // En el centro de la rejilla, para que el destino (hora y media más abajo) quede a la vista.
  await chip.evaluate(e => e.scrollIntoView({ block: 'center' }));
  const from = await center(chip);
  await drag(from, { x: from.x, y: from.y + 40 * 6 });   // 14:30-15:30, encima de la de las 15:00
  await page.locator('[data-planning-error]').getByText(/already booked/).waitFor();
  if (booking('Planning e2e noon') !== '13:00:00-14:00:00') throw new Error('moved anyway: ' + booking('Planning e2e noon'));
  // El Scheduler deja abierto su editor con el cambio rechazado; Cancel lo descarta y la cita vuelve a su sitio.
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('dialog').waitFor({ state: 'hidden' });
  await page.waitForTimeout(500);
});

await step('double-clicking an appointment offers its card', async () => {
  const chip = page.locator('[data-planning-item]').filter({ hasText: 'Planning e2e noon' });
  await chip.dblclick();
  await page.locator('[data-planning-editor]').waitFor();
  await page.locator('[data-action="open-card"]').click();
  await page.waitForURL(u => /\/bookings\/\d+$/.test(u.pathname));
});

psql("delete from northwind_bookings.booking where customer_name like 'Planning e2e%'");
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console errors');
console.log(failed ? `planning: ${failed} failed` : 'planning: all good');
await browser.close();
