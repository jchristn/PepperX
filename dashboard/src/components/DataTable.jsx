/**
 * Presentational table.
 *
 * Holds no data-fetching or paging state (`TableFrame` composes that around it) so the same
 * component renders inline card tables and full paged views.
 *
 * Multi-delete: pass `bulkDelete` and the table adds a checkbox column (with a select-all for the rows on screen),
 * a bar with the count, "Delete selected", and "Clear selection", a confirmation that names the count, and a
 * result panel that lists every row that could not be deleted and why. Rows that succeeded leave the table on the
 * caller's reload; rows that failed stay selected. A row whose `disabledReason` answers a string cannot be selected,
 * and its checkbox says why. The selection is the table's own and clears when `selectionKey` changes (`TableFrame`
 * keys it by page and page size; pass the filter and sort state there too) or when a reload drops its rows.
 *
 * `bulkDelete`:
 * - `deleteOne(item)`: delete one row; rows go through it a few at a time (`utils/bulk.js`).
 * - `deleteMany(items)`: optional, for a server bulk route; answers `{ failed: [{ item, error }] }`.
 * - `disabledReason(item)`: why a row cannot be selected, or null.
 * - `rowLabel(item)`: the row's name, for the checkbox label and the failure list.
 * - `onDone({ succeeded, failed })`: reload after a run.
 * - `actionLabel`, `confirmMessage(count)`, `confirmDetail(items)`, `requireCount(items)`, `successMessage(count)`.
 * - `enabled`: false hides the checkboxes (a caller who may not delete).
 *
 * The older controlled form (`selectable`, `selected`, `onSelectedChange`) still works for a table that only needs
 * checkboxes. Give it `rowLabel(item)`, or its checkboxes are called by the row's ID.
 */

import React, { useContext, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';

import AppContext from '@context/AppContext.jsx';
import { failureMessage, runBulk } from '@utils/bulk.js';
import { BulkActionBar, BulkResult } from './BulkActions.jsx';
import ColumnsControl, { ColumnsSlotContext } from './ColumnsControl.jsx';
import ConfirmModal from './ConfirmModal.jsx';
import useColumnVisibility, { columnName } from '@hooks/useColumnVisibility.js';

const NO_SELECTION = new Set();

/**
 * @param {object[]} columns `{ key, label, style, cellClass, align, render(item), tooltip, required, defaultHidden, columnLabel }`
 *
 * Every table has a Columns control (`useColumnVisibility`, `ColumnsControl`). `TableFrame` puts it in its paging
 * strip and passes `columnsControl={false}` with the columns to show. Otherwise the table draws a slim strip of its
 * own for it, or portals it into the paging strip of a `ColumnsSlotContext` above it. `columnsKey` names the table for
 * the stored choice. A header shows `tooltip`, or its label, on hover.
 */
export default function DataTable({
  columns: allColumns,
  items = [],
  loading = false,
  emptyMessage,
  onRowClick = null,
  rowId = (item) => item.id,
  selectable = false,
  selected = null,
  onSelectedChange = null,
  attached = false,
  bulkDelete = null,
  selectionKey = null,
  columnsControl = true,
  columnsKey = null,
  rowLabel = null,
}) {
  const { t } = useTranslation();
  const notify = useContext(AppContext)?.notify;
  const columnsSlot = useContext(ColumnsSlotContext);
  const columnsState = useColumnVisibility(allColumns, columnsKey);
  const columns = columnsControl ? columnsState.visibleColumns : allColumns;

  const bulk = bulkDelete && bulkDelete.enabled !== false ? bulkDelete : null;
  const [ownSelected, setOwnSelected] = useState(() => new Set());
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [progress, setProgress] = useState(null);
  const [result, setResult] = useState(null);

  const selection = bulk ? ownSelected : selected ?? NO_SELECTION;
  const setSelection = bulk ? setOwnSelected : (next) => onSelectedChange?.(next);
  const showSelect = Boolean(bulk) || selectable;

  const keyOf = (item, index) => rowId(item) ?? index;
  const reasonOf = (item) => bulk?.disabledReason?.(item) || null;
  const labelOf = (item, index) => (bulk?.rowLabel ?? rowLabel)?.(item) || String(keyOf(item, index));

  // A new page, page size, filter, or sort starts with nothing selected.
  const firstKey = useRef(true);
  useEffect(() => {
    if (firstKey.current) {
      firstKey.current = false;
      return;
    }
    setOwnSelected(new Set());
    setResult(null);
  }, [selectionKey]);

  // A reload keeps the rows still on screen and selectable, and drops the rest (deleted, or gone from the page).
  const itemsRef = useRef(items);
  itemsRef.current = items;
  useEffect(() => {
    if (!bulk || loading) return;
    setOwnSelected((previous) => {
      if (previous.size === 0) return previous;
      const keep = new Set(itemsRef.current.map((item, index) => (reasonOf(item) ? null : keyOf(item, index))).filter((id) => id !== null));
      const next = new Set([...previous].filter((id) => keep.has(id)));
      return next.size === previous.size ? previous : next;
    });
  }, [items, loading, Boolean(bulk)]); // eslint-disable-line react-hooks/exhaustive-deps

  const enabledIds = useMemo(
    () => (showSelect ? items.map((item, index) => (reasonOf(item) ? null : keyOf(item, index))).filter((id) => id !== null) : []),
    [items, showSelect, bulk], // eslint-disable-line react-hooks/exhaustive-deps
  );
  const allSelected = enabledIds.length > 0 && enabledIds.every((id) => selection.has(id));
  const someSelected = enabledIds.some((id) => selection.has(id));
  const running = Boolean(progress);

  const toggleAll = () => {
    const next = new Set(selection);
    if (allSelected) enabledIds.forEach((id) => next.delete(id));
    else enabledIds.forEach((id) => next.add(id));
    setSelection(next);
  };

  const toggleOne = (id) => {
    const next = new Set(selection);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setSelection(next);
  };

  const selectedItems = bulk ? items.filter((item, index) => ownSelected.has(keyOf(item, index)) && !reasonOf(item)) : [];
  const count = selectedItems.length;

  const runDelete = async () => {
    const targets = selectedItems;
    if (!targets.length) return;
    setConfirmOpen(false);
    setResult(null);
    setProgress({ done: 0, total: targets.length });
    let outcome;
    try {
      if (bulk.deleteMany) {
        const answer = await bulk.deleteMany(targets);
        const failed = answer?.failed ?? [];
        const failedSet = new Set(failed.map((entry) => entry.item));
        outcome = { succeeded: targets.filter((item) => !failedSet.has(item)), failed };
      } else {
        outcome = await runBulk(targets, (item) => bulk.deleteOne(item), {
          onProgress: (done, total) => setProgress({ done, total }),
        });
      }
    } catch (error) {
      outcome = { succeeded: [], failed: targets.map((item) => ({ item, error })) };
    }

    const failedIds = new Set(outcome.failed.map((entry) => keyOf(entry.item, items.indexOf(entry.item))));
    setOwnSelected(failedIds);
    setResult({
      total: targets.length,
      deleted: outcome.succeeded.length,
      failed: outcome.failed.map((entry) => ({
        id: keyOf(entry.item, items.indexOf(entry.item)),
        label: labelOf(entry.item, items.indexOf(entry.item)),
        message: failureMessage(entry.error),
      })),
    });
    setProgress(null);
    if (outcome.succeeded.length && notify) {
      notify(bulk.successMessage?.(outcome.succeeded.length) || t('table.bulkDeleted', { count: outcome.succeeded.length }), outcome.failed.length ? 'warning' : 'success');
    }
    await bulk.onDone?.(outcome);
  };

  const columnCount = columns.length + (showSelect ? 1 : 0);
  const barVisible = Boolean(bulk) && (count > 0 || running);
  const ownStrip = columnsControl && !columnsSlot;
  const standalone = !attached && !ownStrip;

  return (
    <>
      {columnsControl && columnsSlot ? createPortal(<ColumnsControl state={columnsState} />, columnsSlot) : null}
      {ownStrip ? (
        <div className={`table-pagination is-toolbar-only${attached ? ' is-attached-top' : ''}`}>
          <div className="table-pagination-controls">
            <ColumnsControl state={columnsState} />
          </div>
        </div>
      ) : null}
      {barVisible ? (
        <BulkActionBar
          count={count}
          actionLabel={bulk.actionLabel}
          progress={progress}
          standalone={standalone}
          onClear={() => {
            setOwnSelected(new Set());
            setResult(null);
          }}
          onDelete={() => setConfirmOpen(true)}
        />
      ) : null}
      {bulk ? <BulkResult result={result} standalone={standalone && !barVisible} onDismiss={() => setResult(null)} /> : null}

      <div className={`table-wrapper${attached || ownStrip || barVisible || (bulk && result?.failed.length) ? ' is-attached' : ''}`}>
        <table className="data-table">
          <thead>
            <tr>
              {showSelect ? (
                <th className="column-select" title={t('table.selectPage')}>
                  <input
                    type="checkbox"
                    checked={allSelected}
                    disabled={running || enabledIds.length === 0}
                    onChange={toggleAll}
                    aria-label={t('table.selectPage')}
                    title={t('table.selectPage')}
                    // Indeterminate is a DOM property, not an attribute, so it needs a ref.
                    ref={(element) => {
                      if (element) element.indeterminate = !allSelected && someSelected;
                    }}
                  />
                </th>
              ) : null}
              {columns.map((column) => (
                <th
                  key={column.key}
                  style={column.style}
                  className={column.align === 'right' ? 'align-right' : undefined}
                  // A column without a label holds the row actions.
                  title={column.tooltip || columnName(column) || t('common.actions')}
                >
                  {column.label}
                </th>
              ))}
            </tr>
          </thead>

          <tbody>
            {loading ? (
              <tr>
                <td colSpan={columnCount} className="table-state">
                  <span className="spinner" />
                  <span>{t('common.loading')}</span>
                </td>
              </tr>
            ) : items.length === 0 ? (
              <tr>
                <td colSpan={columnCount} className="table-state">
                  {emptyMessage || t('table.empty')}
                </td>
              </tr>
            ) : (
              items.map((item, index) => {
                const id = keyOf(item, index);
                const reason = showSelect ? reasonOf(item) : null;
                const name = labelOf(item, index);
                const isSelected = selection.has(id) && !reason;
                return (
                  <tr
                    key={id}
                    className={[onRowClick ? 'is-clickable' : null, isSelected ? 'is-selected' : null].filter(Boolean).join(' ') || undefined}
                    onClick={onRowClick ? () => onRowClick(item) : undefined}
                  >
                    {showSelect ? (
                      <td className="column-select" onClick={(event) => event.stopPropagation()} title={reason || undefined}>
                        <input
                          type="checkbox"
                          checked={isSelected}
                          disabled={Boolean(reason) || running}
                          onChange={() => toggleOne(id)}
                          title={reason || undefined}
                          aria-label={reason ? t('table.selectRowDisabled', { name, reason }) : bulk || rowLabel ? t('table.selectRow', { name }) : name}
                        />
                      </td>
                    ) : null}
                    {columns.map((column) => (
                      <td
                        key={column.key}
                        className={[column.cellClass, column.align === 'right' ? 'align-right' : null]
                          .filter(Boolean)
                          .join(' ') || undefined}
                      >
                        {column.render ? column.render(item) : item[column.key]}
                      </td>
                    ))}
                  </tr>
                );
              })
            )}
          </tbody>
        </table>
      </div>

      {bulk ? (
        <ConfirmModal
          open={confirmOpen}
          danger
          title={bulk.actionLabel || t('table.deleteSelected')}
          message={bulk.confirmMessage?.(count) || t('table.bulkConfirm', { count })}
          detail={bulk.confirmDetail?.(selectedItems) || null}
          requireText={bulk.requireCount?.(selectedItems) ? String(count) : null}
          requireTextLabel={t('table.bulkTypeCount', { count })}
          confirmLabel={bulk.actionLabel || t('table.deleteSelected')}
          onConfirm={runDelete}
          onCancel={() => setConfirmOpen(false)}
        />
      ) : null}
    </>
  );
}
