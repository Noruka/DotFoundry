// Ayuda común de los recorridos: el panel de filtros empieza sin los campos; un campo se añade desde el selector
// «Añadir filtro» y después se escribe en su caja (#filter-<Campo>).
export async function showFilter(page, field, caption = field.replace(/([a-z])([A-Z])/g, '$1 $2')) {
  const box = page.locator(`#filter-${field}, [data-filter-enum="${field}"], [data-filter-lookup="${field}"]`);
  if (await box.count()) return;
  await page.locator('[data-add-filter]').getByRole('combobox').click();
  await page.getByRole('option', { name: new RegExp('^' + caption + '\\b', 'i') }).first().click();
  await box.first().waitFor();
}
