/**
 * Pagination strip, optional multi-delete bar, and table as one unit.
 *
 * The three sit in one `.table-frame` box, so the strip stays joined to the rows beneath it even when the page
 * around it spaces its children apart (`.page` is a flex column with a gap).
 *
 * Views that need paging use this instead of wiring the pieces together themselves, which keeps the
 * paging behavior identical everywhere. The strip carries the Columns control (`useColumnVisibility`), keyed by
 * `columnsKey`, or else `storageKey`. `bulkDelete` is handed to `DataTable` (see there); the selection clears
 * when the page or page size changes, and when `selectionKey` (the view's filter and sort state) changes.
 */

import React from 'react';

import useColumnVisibility from '@hooks/useColumnVisibility.js';
import DataTable from './DataTable.jsx';
import TablePagination from './TablePagination.jsx';

export default function TableFrame({
  columns,
  items,
  totalRecords,
  pageNumber,
  pageSize,
  onPageChange,
  onPageSizeChange,
  onRefresh,
  autoRefresh = true,
  loading = false,
  emptyMessage,
  onRowClick,
  rowId = (item) => item.id,
  bulkDelete = null,
  selectionKey = '',
  storageKey = null,
  leftSlot = null,
  rightSlot = null,
  columnsKey = null,
}) {
  const columnsState = useColumnVisibility(columns, columnsKey || storageKey);
  return (
    <div className="table-frame">
      <TablePagination
        totalRecords={totalRecords}
        pageNumber={pageNumber}
        pageSize={pageSize}
        onPageChange={onPageChange}
        onPageSizeChange={onPageSizeChange}
        onRefresh={onRefresh}
        autoRefresh={autoRefresh}
        disabled={loading}
        storageKey={storageKey}
        leftSlot={leftSlot}
        rightSlot={rightSlot}
        columnsState={columnsState}
      />

      <DataTable
        columns={columnsState.visibleColumns}
        columnsControl={false}
        items={items}
        loading={loading}
        emptyMessage={emptyMessage}
        onRowClick={onRowClick}
        rowId={rowId}
        bulkDelete={bulkDelete}
        selectionKey={`${pageNumber}:${pageSize}:${selectionKey}`}
        attached
      />
    </div>
  );
}
