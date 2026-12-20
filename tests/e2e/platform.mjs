// Shared helpers for the security pages, which are regular pages: cards with DelayedInsert (the row is inserted when
// the card is left or when moving to the lines; the API client card inserts once its key is complete, to show the
// secret) and line parts (DelayedInsert). Used by auth.mjs, actionbar.mjs, addresses.mjs and api.mjs.

const field = async (page, id, value) => { const f = page.locator('#field-' + id); await f.fill(value); await f.press('Tab'); };
const part = (page, type) => page.locator(`[data-list="DotFoundry.Security.Platform.${type}"]`);
const escape = (text) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// Opens a list's new card (`/roles/new`) and waits for the circuit to have it ready.
async function openNew(page, base, slug) {
  await page.goto(`${base}/${slug}/new`);
  await page.locator('[data-card]').waitFor();
  await page.waitForTimeout(500);
}

// Leaves a new card with DelayedInsert without lines: Back inserts it.
async function leaveNew(page) {
  await page.getByRole('button', { name: 'Back', exact: true }).click();
  await page.getByText('Row created.').waitFor();
  await page.locator('[data-card]').waitFor({ state: 'detached' });
}

// Fills in the API client card's key, which creates the row.
async function createWithKey(page, id, value) {
  await field(page, id, value);
  await page.getByText('Row created.').waitFor();
  await page.waitForTimeout(500);   // the card receives what the source computed (user code, secret)
}

// On a part's new line, picks a relation value from its searchable dropdown.
// The option is found by the text searched or, for relations that only show a caption, by that exact caption.
async function lookupCell(page, grid, title, text, caption) {
  const line = grid.locator('tbody tr').first();
  const box = line.getByRole('combobox', { name: title, exact: true });
  // A new line's first cell opens by itself; the others open with their pencil.
  await page.waitForTimeout(300);
  if (!await box.count()) {
    await page.keyboard.press('Escape');
    await line.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
  }
  await box.click();
  await page.getByPlaceholder('Search…').fill(text);
  await page.getByRole('option', { name: caption ? new RegExp(`^${escape(caption)}$`) : new RegExp(escape(text), 'i') }).first().click();
  await page.getByRole('option').first().waitFor({ state: 'detached' });
}

// A line checkbox: open the cell, turn on the switch and accept.
async function switchCell(grid, title) {
  const line = grid.locator('tbody tr').first();
  await line.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
  await line.getByRole('switch').click();
  await line.getByRole('button', { name: 'Save', exact: true }).click();
}

// Leaving edit mode inserts the pending line. Without Modify permission (a user's or client's roles) the edit button
// disappears with the last line.
async function leaveLines(grid) {
  await grid.locator('[data-toggle="edit"]').click();
  await grid.locator('[data-toggle="edit"][aria-pressed="true"]').waitFor({ state: 'detached' });
}

// Adds a line with a relation value to a part and inserts it.
async function addLine(page, grid, title, text) {
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  await lookupCell(page, grid, title, text);
  await leaveLines(grid);
  await grid.locator('tbody tr').filter({ hasText: new RegExp(escape(text), 'i') }).first().waitFor();
}

// A permission set with its lines: [{ type: 'Table' | 'Page', object: 'acme_customers.customer', caption: 'Customer', permissions: ['Read'] }].
// The object is searched by its technical name and the line shows its caption.
export async function createPermissionSet(page, base, code, name, lines) {
  await openNew(page, base, 'permission-sets');
  await field(page, 'Code', code);
  await field(page, 'Name', name);
  if (!lines.length) return leaveNew(page);
  // The first line inserts the set.
  const grid = part(page, 'PlatformPermissionEntryPart');
  for (const line of lines) {
    // Another new line inserts the previous one.
    await grid.getByRole('button', { name: 'New', exact: true }).click();
    const row = grid.locator('tbody tr').first();
    if (line.type === 'Page') {
      await row.getByRole('combobox').first().click();
      await page.getByRole('option', { name: 'Page', exact: true }).click();
      await row.getByRole('button', { name: 'Save', exact: true }).click();
    }
    await lookupCell(page, grid, 'Object', line.object, line.caption);
    for (const permission of line.permissions) await switchCell(grid, permission);
  }
  await leaveLines(grid);
  for (const line of lines) await grid.getByText(line.caption, { exact: true }).first().waitFor();
}

// A role with its permission sets.
export async function createRole(page, base, name, sets) {
  await openNew(page, base, 'roles');
  await field(page, 'Name', name);
  if (!sets.length) return leaveNew(page);
  const grid = part(page, 'PlatformRolePermissionSetPart');
  for (const set of sets) await addLine(page, grid, 'Permission set', set);
}

// Grants (on) or removes (off) permission sets on an existing role, from its card.
export async function setRoleSets(page, base, role, sets, on) {
  await page.goto(`${base}/roles/${encodeURIComponent(role)}`);
  await page.locator('[data-card]').waitFor();
  await page.waitForTimeout(500);
  const grid = part(page, 'PlatformRolePermissionSetPart');
  for (const set of sets) {
    const row = grid.locator('tbody tr').filter({ hasText: set });
    const has = await row.count() > 0;
    if (on && !has) await addLine(page, grid, 'Permission set', set);
    if (!on && has) {
      await row.getByRole('checkbox').click();
      await grid.getByRole('button', { name: /^Delete/ }).click();
      await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
      await row.waitFor({ state: 'detached' });
    }
  }
}

// A user with a password and roles; the platform suggests the user code.
export async function createUser(page, base, user, roles) {
  await openNew(page, base, 'users');
  await field(page, 'Email', user.email);
  await field(page, 'DisplayName', user.name);
  await field(page, 'Password', user.password);
  // The first role inserts the user with name and password.
  if (!roles.length) return leaveNew(page);
  const grid = part(page, 'PlatformUserRolePart');
  for (const role of roles) await addLine(page, grid, 'Role', role);
}

// An M2M client with roles; returns its id and the secret, which is shown only on creation.
export async function createApiClient(page, base, name, roles) {
  await openNew(page, base, 'api-clients');
  await createWithKey(page, 'DisplayName', name);
  const secret = page.locator('#field-Secret');
  await secret.waitFor();
  const credentials = { id: await page.locator('#field-ClientId').inputValue(), secret: await secret.inputValue() };
  const grid = part(page, 'PlatformApiClientRolePart');
  for (const role of roles) await addLine(page, grid, 'Role', role);
  return credentials;
}

// A client's client_credentials token.
export async function clientToken(page, base, credentials) {
  const response = await page.request.post(base + '/connect/token', { form: { grant_type: 'client_credentials', client_id: credentials.id, client_secret: credentials.secret, scope: 'dotfoundry' } });
  if (response.status() !== 200) throw new Error('token ' + response.status() + ' ' + await response.text());
  return (await response.json()).access_token;
}
