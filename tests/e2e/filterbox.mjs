// Shared helper: the filter pane starts with no fields; a field is added from the "Add filter" picker and then
// typed into its box (#filter-<Field>).
export async function showFilter(page, field, caption = field.replace(/([a-z])([A-Z])/g, '$1 $2')) {
  const box = page.locator(`#filter-${field}, [data-filter-enum="${field}"], [data-filter-lookup="${field}"]`);
  if (await box.count()) return;
  await page.locator('[data-add-filter]').getByRole('combobox').click();
  await page.getByRole('option', { name: new RegExp('^' + caption + '\\b', 'i') }).first().click();
  await box.first().waitFor();
}
