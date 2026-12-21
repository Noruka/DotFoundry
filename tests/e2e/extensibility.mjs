import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
import { selectRow } from './rows.mjs';
// Cross-extension extensibility: with Fabrikam installed (extensions.mjs), Acme's customer card and list show the fields
// Fabrikam adds with its table and page extensions, the extension's trigger and the OnAfterValidate subscriber respond
// to edits, the per-company install seeded a vehicle, a subscriber prevents deleting a customer with vehicles, the
// action with an injected service reports, and the permission set declared in code appears as a system one.
const base = 'https://localhost:7501';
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
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
const layer = () => page.locator('[data-card]');
const row = (text) => page.locator('tbody tr').filter({ hasText: text });
const deleteRow = async (text) => { await selectRow(row(text)); await page.getByRole('button', { name: /Delete 1/ }).click(); await page.locator('[role="dialog"], [role="alertdialog"]').getByRole('button', { name: 'Delete' }).click(); };   // the card is a layer over the list, which has its own "Filter …"
const typeInto = async (field, text) => { await field.click(); await page.waitForTimeout(200); await field.press('Control+A'); await field.pressSequentially(text, { delay: 40 }); await page.waitForTimeout(800); await field.press('Tab'); await page.waitForTimeout(400); };

await signIn(page, base);
await step('seeded vehicle from the per-company install', async () => {
  await page.goto(base + '/vehicles');
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.getByText('DEMO-001').waitFor();
  await shot('70-vehicles-seeded');
});
await step('extension column and filter field in the customer list', async () => {
  await page.goto(base + '/customers');
  await page.getByRole('heading', { name: 'Customers' }).waitFor();
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).waitFor();
  await page.getByRole('button', { name: 'Filters' }).click();
  await page.getByLabel('Fleet Manager').waitFor();
  await shot('71-customer-list-extended');
  await page.getByRole('button', { name: 'Filters' }).click();
});
await step('new customer with extension fields and the OnAfterValidate subscriber', async () => {
  await page.getByRole('button', { name: 'New' }).click();
  await page.getByRole('heading', { name: 'New customer' }).waitFor(); await page.waitForTimeout(400);
  await page.getByRole('heading', { name: 'Fleet' }).waitFor();                      // the group added by Fabrikam
  await fillField('No', 'X001');
  await page.getByText('Row created.').waitFor();                                     // autosave once the key is complete
  await fillField('Name', 'Extended Co.');
  await page.locator('#field-CustomerFleet-FleetManager').waitFor();                 // placed after E-Mail
  const discount = layer().getByLabel('Fleet Discount %', { exact: true });
  await typeInto(discount, '80');
  await page.getByText('The fleet discount is between 0 and 50 %.').waitFor();       // table extension validation rule
  await typeInto(discount, '30');
  await page.getByText('Discounts above 20 % need a fleet manager.').waitFor();      // OnAfterValidate subscriber
  await shot('72-customer-card-validate');
  await fillField('CustomerFleet-FleetManager', 'Ana');
  await typeInto(discount, '30');
  await page.getByText('Discounts above 20 % need a fleet manager.').waitFor({ state: 'detached' });
  await page.locator('[data-save-state="pending"]').waitFor();   // written on leave (Back)
  await shot('73-customer-card-saved');
  await page.getByRole('button', { name: 'Back' }).click();
  await page.getByRole('row', { name: /X001/ }).getByText('30.00').waitFor();         // the extension column in the list
});
await step('sort by the extension column', async () => {
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).click();
  await page.waitForTimeout(800);
  await page.getByRole('columnheader', { name: 'Fleet Discount %' }).click();
  await page.waitForTimeout(800);
  const first = page.getByRole('row').nth(1);
  if (!(await first.innerText()).includes('X001')) throw new Error('X001 should come first when sorting by discount descending');
  await shot('74-customer-list-sorted');
});
await step('vehicle for the customer, then the subscriber blocks the delete', async () => {
  await page.goto(base + '/vehicles/new');
  await page.locator('#field-Plate').waitFor(); await page.waitForTimeout(400);
  await fillField('Plate', 'X-CAR');
  await page.getByText('Row created.').waitFor();
  await fillField('Model', 'Pickup');
  const owner = page.locator('main').getByRole('combobox').filter({ hasText: /Choose customer/ }).first();
  await owner.click();
  await page.getByPlaceholder('Search…').fill('X001');
  await page.getByRole('option', { name: /X001/ }).click();
  await page.locator('[data-save-state="pending"]').waitFor();
  await page.getByRole('button', { name: 'Back', exact: true }).click();   // writes pending changes (a page.goto would lose them)
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.goto(base + '/customers');
  await page.getByText('X001').waitFor();
  await deleteRow('X001');
  await page.getByText('still has vehicles').waitFor();
  await shot('75-delete-blocked-by-subscriber');
});
await step('action with an injected extension service', async () => {
  await page.goto(base + '/vehicles');
  await page.getByRole('heading', { name: 'Vehicles' }).waitFor();
  await page.getByRole('button', { name: 'Reports' }).click();
  await page.getByRole('menuitem', { name: 'Average mileage' }).click();
  await page.getByText(/Average mileage: [\d,]+ km\./).waitFor();
  await shot('76-average-mileage');
});
await step('permission set declared in code', async () => {
  await page.goto(base + '/permission-sets');
  await page.getByRole('heading', { name: 'Permission sets', level: 1 }).waitFor();
  await page.getByRole('row', { name: /FLEET/ }).getByText('Fleet management').waitFor();
  await page.getByRole('row', { name: /FLEET/ }).getByText('Yes', { exact: true }).waitFor();   // system
  await shot('77-permission-sets');
});
await step('clean up', async () => {
  await page.goto(base + '/vehicles');
  await page.getByText('X-CAR').waitFor();
  await deleteRow('X-CAR');
  await page.getByText('1 row deleted.').waitFor();
  await page.goto(base + '/customers');
  await page.getByText('X001').waitFor();
  await deleteRow('X001');
  await page.getByText('1 row deleted.').waitFor();
});
console.log(errors.length ? 'ERRORS:\n' + errors.join('\n') : 'no console/http errors');
await browser.close();
