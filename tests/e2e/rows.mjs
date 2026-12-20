// List rows the way a person uses them: a plain click on a cell selects only that row (clicking the only selected row
// again clears it), Ctrl+click adds or removes one, and the card opens from the link in the key column.

/** Selects the row; with add, Ctrl+clicks it into the current selection. Clicks a cell's padding, never its link. */
export async function selectRow(row, { add = false } = {}) {
  if (!add && (await row.getAttribute('aria-selected')) === 'true') return;
  await row.locator('td').last().click({ position: { x: 3, y: 3 }, modifiers: add ? ['Control'] : [] });
}

/** Opens the row's card from its link (the key column, or the first column when the key is not shown). */
export async function openRow(row) {
  await row.locator('[data-row-link] button').first().click();
}
