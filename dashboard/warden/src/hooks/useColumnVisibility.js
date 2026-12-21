/**
 * Which of a table's columns are shown, chosen by the user and kept per table in local storage.
 *
 * A column is listed in the Columns control unless it has no text label (the selection and row action columns, which
 * are always shown). A column cannot be hidden when it is `required: true`, and the first column is required unless it
 * says `required: false`, so a row always keeps the cell that names it. `defaultHidden: true` starts a column hidden;
 * the user can show it. The stored choice records only what the user changed, so a column added later starts with its
 * own default.
 *
 * `storageKey` names the table. Without one the key is the list of column keys, which is the same for every table
 * built from the same columns, and those share the choice.
 */

import { useCallback, useMemo, useState } from 'react';

const PREFIX = 'pepperx.columns.';

function readChoices(key) {
  try {
    const parsed = JSON.parse(window.localStorage.getItem(PREFIX + key) || '{}');
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : {};
  } catch {
    return {};
  }
}

function writeChoices(key, choices) {
  try {
    if (Object.keys(choices).length === 0) window.localStorage.removeItem(PREFIX + key);
    else window.localStorage.setItem(PREFIX + key, JSON.stringify(choices));
  } catch {
    // A preference only: a browser that refuses storage still shows and hides columns for this page.
  }
}

/** The text a column is listed under, or null for a column without one. */
export function columnName(column) {
  if (typeof column.columnLabel === 'string' && column.columnLabel) return column.columnLabel;
  if (typeof column.label === 'string' && column.label.trim()) return column.label;
  return null;
}

/** The columns described for the Columns control: `{ key, name, required, shown }`. */
export function describeColumns(columns, choices) {
  return columns.map((column, index) => {
    const name = columnName(column);
    const required = name === null || column.required === true || (index === 0 && column.required !== false);
    const byDefault = !column.defaultHidden;
    const shown = required ? true : Object.prototype.hasOwnProperty.call(choices, column.key) ? Boolean(choices[column.key]) : byDefault;
    return { key: column.key, name, required, shown, byDefault };
  });
}

export default function useColumnVisibility(columns, storageKey = null) {
  const key = storageKey || `auto:${columns.map((column) => column.key).join(',')}`;
  const [state, setState] = useState(() => ({ key, choices: readChoices(key) }));
  // A table whose key changes (another container's columns, for example) reads that table's choice.
  const choices = state.key === key ? state.choices : readChoices(key);

  const described = useMemo(() => describeColumns(columns, choices), [columns, choices]);
  const visibleColumns = useMemo(
    () => columns.filter((column, index) => described[index].shown),
    [columns, described],
  );

  const setShown = useCallback(
    (columnKey, shown) => {
      const entry = described.find((item) => item.key === columnKey);
      if (!entry || entry.required) return;
      const next = { ...choices };
      if (shown === entry.byDefault) delete next[columnKey];
      else next[columnKey] = shown;
      writeChoices(key, next);
      setState({ key, choices: next });
    },
    [choices, described, key],
  );

  const reset = useCallback(() => {
    writeChoices(key, {});
    setState({ key, choices: {} });
  }, [key]);

  const hiddenCount = described.filter((item) => !item.shown).length;
  const optional = described.some((item) => !item.required);

  return { columns: described, visibleColumns, setShown, reset, hiddenCount, optional };
}
