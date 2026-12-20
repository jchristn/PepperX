/**
 * Filters and paging of one server-paged table. Filters live in the query string, so a link from another page can open
 * a filtered list and the back button undoes a filter; the page number does not, because rows move between pages.
 */

import { useCallback, useState } from 'react';
import { useSearchParams } from 'react-router-dom';

import { persistedPageSize } from '@components/TablePagination.jsx';

export default function useListState(storageKey, filterNames = []) {
  const [params, setParams] = useSearchParams();
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize(storageKey, 25));

  const filters = Object.fromEntries(filterNames.map((name) => [name, params.get(name) ?? '']));
  const filterKey = filterNames.map((name) => filters[name]).join('\n');

  const setFilters = useCallback(
    (next) => {
      setPageNumber(1);
      setParams(
        (previous) => {
          const updated = new URLSearchParams(previous);
          for (const [name, value] of Object.entries(next)) {
            if (value) updated.set(name, value);
            else updated.delete(name);
          }
          return updated;
        },
        { replace: true },
      );
    },
    [setParams],
  );

  return {
    filters,
    filterKey,
    setFilters,
    isFiltered: filterNames.some((name) => filters[name]),
    query: { pageSize, skip: (pageNumber - 1) * pageSize },
    pageKey: `${pageNumber}:${pageSize}`,
    /** Spread into `TableFrame`. */
    frame: {
      pageNumber,
      pageSize,
      storageKey,
      onPageChange: setPageNumber,
      onPageSizeChange: (size) => {
        setPageSize(size);
        setPageNumber(1);
      },
      autoRefresh: false,
      selectionKey: filterKey,
    },
  };
}
