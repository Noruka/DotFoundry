// Personalizar páginas y favoritos (13/11/2026): en la lista de cuentas del CRM se oculta una columna y se ve sin ella,
// en la ficha de cuenta se oculta un grupo, «Restore default» lo devuelve todo, y la estrella deja la lista en
// «Favorites» de Ctrl+K y abrirla la pone en «Recent». Deja la página sin personalizar y sin favorito.
import { chromium } from 'playwright';
import { signIn } from './signin.mjs';
const base = 'https://localhost:7501';
const env = base + '/default/production';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 950 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
const shot = (n) => page.screenshot({ path: `${(process.env.OUT ?? 'out')}/${n}.png`, fullPage: true });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { console.log('FAIL', name, e.message.split('\n')[0]); errors.push('step ' + name); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const expect = (cond, message) => { if (!cond) throw new Error(message); };
const sheet = () => page.locator('[data-personalize]');
const save = async () => { await page.locator('[data-action="save-personalization"]').click(); await sheet().waitFor({ state: 'detached' }); };
const restore = async () => { await page.locator('[data-action="personalize"]').first().click(); await page.locator('[data-action="restore-personalization"]').click(); await sheet().waitFor({ state: 'detached' }); };

await signIn(page, base);
await step('hide the City column of the accounts list', async () => {
  await page.goto(env + '/accounts');
  await page.getByRole('columnheader', { name: 'City' }).waitFor();
  await page.locator('[data-action="personalize"]').click();
  await sheet().waitFor();
  await page.waitForTimeout(500);
  const item = sheet().locator('[data-personalize-section="columns"] [data-personalize-item="City"]');
  await item.getByRole('switch').click();
  // La clave no se puede ocultar.
  expect(await sheet().locator('[data-personalize-item="No"]').getByRole('switch').isDisabled(), 'No can be hidden');
  await shot('personalization-list-sheet');
  await save();
  await page.getByRole('columnheader', { name: 'Name' }).waitFor();
  expect(await page.getByRole('columnheader', { name: 'City' }).count() === 0, 'City still shown');
  await page.reload();
  await page.getByRole('columnheader', { name: 'Name' }).waitFor();
  expect(await page.getByRole('columnheader', { name: 'City' }).count() === 0, 'City back after reload');
  await shot('personalization-list');
});
await step('restore the list', async () => {
  await restore();
  await page.getByRole('columnheader', { name: 'City' }).waitFor();
});
await step('hide the Notes group of the account card', async () => {
  await page.goto(env + '/accounts/NW-1010');
  await page.locator('[data-group="Notes"]').first().waitFor();
  await page.locator('[data-action="personalize"]').first().click();
  await sheet().waitFor();
  await page.waitForTimeout(500);
  await sheet().locator('[data-personalize-section="groups"] [data-personalize-item="Notes"]').getByRole('switch').click();
  await shot('personalization-card-sheet');
  await save();
  await page.locator('[data-group="General"]').first().waitFor();
  // La ficha se vuelve a pintar al guardar: se espera a que el grupo desaparezca.
  const hidden = await page.locator('[data-group="Notes"]').first().waitFor({ state: 'detached', timeout: 5000 }).then(() => true, () => false);
  expect(hidden, 'Notes still shown');
  await shot('personalization-card');
  await restore();
  await page.locator('[data-group="Notes"]').first().waitFor();
});
await step('a favorite and a recent page in Ctrl+K', async () => {
  await page.goto(env + '/accounts');
  await page.locator('[data-action="favorite"]').click();
  await page.locator('[data-action="favorite"][aria-pressed="true"]').waitFor();
  await page.keyboard.press('Control+k');
  const favorites = page.locator('[data-command-group="favorites"]');
  await favorites.getByText('Accounts').waitFor();
  await page.locator('[data-command-group="recent"]').getByText('Accounts').waitFor();
  await shot('personalization-command');
  await page.keyboard.press('Escape');
  await page.locator('[data-action="favorite"]').click();
  await page.locator('[data-action="favorite"][aria-pressed="false"]').waitFor();
});

await browser.close();
if (errors.length) { console.log(errors.join('\n')); process.exit(1); }
console.log('personalization: all good');
