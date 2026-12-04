// Ayudas compartidas para las pantallas de seguridad, que son páginas normales (15/10/2026): fichas que guardan
// (insertan al completar la clave y escriben lo demás al salir o al pasar a las líneas) y subpáginas de líneas (DelayedInsert). Las usan auth.mjs, actionbar.mjs, addresses.mjs y api.mjs.

const field = async (page, id, value) => { const f = page.locator('#field-' + id); await f.fill(value); await f.press('Tab'); };
const part = (page, type) => page.locator(`[data-list="DotFoundry.Security.Platform.${type}"]`);
const escape = (text) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// Abre la ficha nueva de una lista (`/roles/new`) y espera a que el circuito la tenga lista.
async function openNew(page, base, slug) {
  await page.goto(`${base}/${slug}/new`);
  await page.locator('[data-card]').waitFor();
  await page.waitForTimeout(500);
}

// Rellena la clave de la ficha nueva: la fila se crea en ese momento.
async function createWithKey(page, id, value) {
  await field(page, id, value);
  await page.getByText('Row created.').waitFor();
  await page.waitForTimeout(500);   // la ficha recibe lo que calculó el origen (código de usuario, secreto)
}

// En la línea nueva de una subpágina, elige el valor de una relación en su desplegable con búsqueda.
async function lookupCell(page, grid, title, text) {
  const line = grid.locator('tbody tr').first();
  const box = line.getByRole('combobox', { name: title, exact: true });
  // La primera celda de una línea nueva se abre sola; las demás, con su lápiz.
  await page.waitForTimeout(300);
  if (!await box.count()) {
    await page.keyboard.press('Escape');
    await line.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
  }
  await box.click();
  await page.getByPlaceholder('Search…').fill(text);
  await page.getByRole('option', { name: new RegExp(escape(text), 'i') }).first().click();
  await page.getByRole('option').first().waitFor({ state: 'detached' });
}

// Una casilla de la línea: se abre la celda, se activa el interruptor y se acepta.
async function switchCell(grid, title) {
  const line = grid.locator('tbody tr').first();
  await line.getByRole('button', { name: 'Edit ' + title, exact: true }).click();
  await line.getByRole('switch').click();
  await line.getByRole('button', { name: 'Save', exact: true }).click();
}

// Dejar de editar inserta la línea pendiente. Sin permiso de modificar (roles de un usuario o de un cliente) el botón de
// editar desaparece con la última línea.
async function leaveLines(grid) {
  await grid.locator('[data-toggle="edit"]').click();
  await grid.locator('[data-toggle="edit"][aria-pressed="true"]').waitFor({ state: 'detached' });
}

// Añade una línea con un valor de relación a una subpágina y la inserta.
async function addLine(page, grid, title, text) {
  await grid.getByRole('button', { name: 'New', exact: true }).click();
  await lookupCell(page, grid, title, text);
  await leaveLines(grid);
  await grid.locator('tbody tr').filter({ hasText: new RegExp(escape(text), 'i') }).first().waitFor();
}

// Un conjunto de permisos con sus líneas: [{ type: 'Table' | 'Page', object: 'acme_customers.customer', permissions: ['Read'] }].
export async function createPermissionSet(page, base, code, name, lines) {
  await openNew(page, base, 'permission-sets');
  await createWithKey(page, 'Code', code);
  await field(page, 'Name', name);
  await page.locator('[data-save-state="pending"]').waitFor();   // se escribe al pasar a las líneas
  const grid = part(page, 'PlatformPermissionEntryPart');
  for (const line of lines) {
    // Otra línea nueva inserta la anterior.
    await grid.getByRole('button', { name: 'New', exact: true }).click();
    const row = grid.locator('tbody tr').first();
    if (line.type === 'Page') {
      await row.getByRole('combobox').first().click();
      await page.getByRole('option', { name: 'Page', exact: true }).click();
      await row.getByRole('button', { name: 'Save', exact: true }).click();
    }
    await lookupCell(page, grid, 'Object', line.object);
    for (const permission of line.permissions) await switchCell(grid, permission);
  }
  await leaveLines(grid);
  for (const line of lines) await grid.getByText(line.object, { exact: true }).waitFor();
}

// Un rol con sus conjuntos de permisos.
export async function createRole(page, base, name, sets) {
  await openNew(page, base, 'roles');
  await createWithKey(page, 'Name', name);
  const grid = part(page, 'PlatformRolePermissionSetPart');
  for (const set of sets) await addLine(page, grid, 'Permission set', set);
}

// Da (on) o quita (off) conjuntos de permisos a un rol que ya existe, desde su ficha.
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

// Un usuario con contraseña y roles; el código de usuario lo propone la plataforma.
export async function createUser(page, base, user, roles) {
  await openNew(page, base, 'users');
  await createWithKey(page, 'Email', user.email);
  await field(page, 'DisplayName', user.name);
  await field(page, 'Password', user.password);
  await page.locator('[data-save-state="pending"]').waitFor();   // nombre y contraseña se escriben al pasar a las líneas
  const grid = part(page, 'PlatformUserRolePart');
  for (const role of roles) await addLine(page, grid, 'Role', role);
}

// Un cliente M2M con roles; devuelve su id y el secreto, que solo se ve al crearlo.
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

// El token de client_credentials de un cliente.
export async function clientToken(page, base, credentials) {
  const response = await page.request.post(base + '/connect/token', { form: { grant_type: 'client_credentials', client_id: credentials.id, client_secret: credentials.secret, scope: 'dotfoundry' } });
  if (response.status() !== 200) throw new Error('token ' + response.status() + ' ' + await response.text());
  return (await response.json()).access_token;
}
