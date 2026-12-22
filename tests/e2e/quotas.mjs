// Organization quotas in the Admin center, with the host started with DotFoundry__Quotas__Enabled=true (does not need
// the samples): the Plans and Environment tiers sections appear, a tier and a plan are created from their cards, the
// default organization gets the plan on its card and shows its usage after "Measure usage now", and the environment
// card offers the tier in its Size group (and no Hosting group without a container provider). Leaves the plan, the tier
// and the assignment (rerunning keeps them). Screenshots quotas-*.
import { chromium } from 'playwright';
import { signIn, signOut } from './signin.mjs';
const base = process.env.BASE ?? 'https://localhost:7501';
const out = process.env.OUT ?? 'out';
const browser = await chromium.launch();
const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(10000);
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push('console: ' + m.text()); });
page.on('pageerror', e => errors.push('pageerror: ' + e.message));
page.on('response', r => { if (r.status() >= 500) errors.push(`http ${r.status()} ${r.url()}`); });
let failed = 0;
const shot = (n) => page.screenshot({ path: `${out}/${n}.png` });
const step = async (name, fn) => { try { await fn(); console.log('ok  ', name); } catch (e) { failed++; console.log('FAIL', name, e.message.split('\n')[0]); await shot('fail-' + name.replace(/\W+/g, '_')); } };
const fillField = async (id, text) => { const f = page.locator('#field-' + id); await f.fill(text); await f.press('Tab'); };
// The list loads after the heading: wait for its first row or its empty message before looking for a row.
const loaded = () => page.locator('tbody tr').or(page.getByText('Create the first one with New.')).first().waitFor();
const section = (href) => page.locator(`[data-admin-section="${href}"]`);

await signIn(page, base);

await step('the sidebar has Plans and Environment tiers', async () => {
  await page.goto(base + '/admin/environments');
  await page.locator('[data-admin-center]').waitFor();
  await section('plans').waitFor();
  await section('environment-tiers').waitFor();
});

await step('a tier is created from its card', async () => {
  await page.goto(base + '/admin/environment-tiers');
  await page.getByRole('heading', { level: 1, name: 'Environment tiers' }).waitFor();
  await loaded();
  if (!(await page.locator('tbody tr').filter({ hasText: 'e2e-small' }).count())) {
    await page.getByRole('button', { name: 'New', exact: true }).click();
    await fillField('Name', 'E2E small');
    await fillField('Rank', '1');
    await fillField('MaxConnections', '5');
    await fillField('Code', 'e2e-small');
    await page.locator('[data-modal-ok]').click();
    await page.waitForURL(/environment-tiers\/e2e-small/);
    await page.getByRole('button', { name: 'Back', exact: true }).click();
  }
  await page.locator('tbody tr').filter({ hasText: 'e2e-small' }).first().waitFor();
  await shot('quotas-tiers');
});

await step('a plan is created from its card', async () => {
  await page.goto(base + '/admin/plans');
  await page.getByRole('heading', { level: 1, name: 'Plans' }).waitFor();
  await loaded();
  if (!(await page.locator('tbody tr').filter({ hasText: 'e2e-plan' }).count())) {
    await page.getByRole('button', { name: 'New', exact: true }).click();
    await page.getByText('0 in a limit means no limit.').waitFor();
    await fillField('Name', 'E2E plan');
    await fillField('MaxProduction', '2');
    await fillField('MaxSandboxes', '3');
    await fillField('MaxStorageMb', '100000');
    await fillField('RequestsPerMinute', '1000');
    await fillField('Code', 'e2e-plan');
    await page.locator('[data-modal-ok]').click();
    await page.waitForURL(/plans\/e2e-plan/);
    await page.getByRole('button', { name: 'Back', exact: true }).click();
  }
  await page.locator('tbody tr').filter({ hasText: 'e2e-plan' }).first().waitFor();
  await shot('quotas-plans');
});

await step('the organization gets the plan and shows its usage', async () => {
  await page.goto(base + '/admin/plans');
  await page.getByRole('button', { name: 'Measure usage now' }).click();
  await page.getByText('Usage measured.').waitFor();
  await page.goto(base + '/admin/organizations/default');
  const card = page.locator('[data-card]');
  await card.getByText('Plan and usage', { exact: true }).waitFor();
  const lookup = card.getByRole('combobox', { name: 'Plan' });
  await page.waitForTimeout(500);
  // Choosing the selected option again clears it, so a rerun leaves an assigned plan alone.
  if (!/e2e-plan/.test(await lookup.innerText())) {
    await lookup.click();
    await page.getByRole('option', { name: /e2e-plan/ }).click();
    await lookup.getByText(/e2e-plan|E2E plan/).waitFor();
    // The card writes the row when it is left.
    await page.getByRole('button', { name: 'Back', exact: true }).click();
    await page.getByRole('heading', { level: 1, name: 'Organizations' }).waitFor();
    await page.goto(base + '/admin/organizations/default');
  }
  await card.getByText('Plan and usage', { exact: true }).waitFor();
  await card.getByRole('combobox', { name: 'Plan' }).getByText(/e2e-plan|E2E plan/).waitFor();
  const used = await page.locator('#field-StorageUsedMb').inputValue().catch(() => page.locator('#field-StorageUsedMb').innerText());
  if (!used || used.trim() === '0') throw new Error('storage used: ' + used);
  await shot('quotas-organization');
});

await step('the environment card offers the tier but no hosting group without a container provider', async () => {
  await page.goto(base + '/admin/environments/production');
  const card = page.locator('[data-card]');
  await card.getByText('Status', { exact: true }).first().waitFor();
  await card.getByText('Size', { exact: true }).waitFor();
  await card.getByRole('combobox', { name: 'Tier' }).click();
  await page.getByRole('option', { name: /e2e-small/ }).waitFor();
  await page.keyboard.press('Escape');
  if (await card.getByText('Hosting', { exact: true }).count()) throw new Error('hosting group shown without a provider');
  await shot('quotas-environment');
});

await signOut(page);
console.log(errors.length ? 'errors:\n' + errors.join('\n') : 'no errors');
await browser.close();
process.exit(failed || errors.length ? 1 : 0);
