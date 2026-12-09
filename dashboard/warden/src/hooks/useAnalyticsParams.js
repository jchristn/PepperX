/**
 * The Analytics page's range and filters, kept in the query string (M25.10).
 *
 * One hook parses and writes `range`, `from`, `to`, `protocol`, `operation`, `container`, `node`, and
 * `latency`, with the `URLSearchParams` pattern of `ObjectsView`, so a deep link pins a tab, a range,
 * and filters (`/analytics/latency?range=week&protocol=Resp&operation=GET`), the back button works,
 * and switching tabs keeps all of it.
 */

import { useCallback, useMemo } from 'react';
import { useSearchParams } from 'react-router-dom';

import { analyticsQuery, parseAnalyticsParams, windowFor, writeAnalyticsParams } from '@utils/analytics.js';

export default function useAnalyticsParams() {
  const [searchParams, setSearchParams] = useSearchParams();
  const search = searchParams.toString();

  const params = useMemo(() => parseAnalyticsParams(search), [search]);

  /** Apply a patch; empty values remove a key. Filter changes replace history, range changes push. */
  const update = useCallback(
    (patch, { replace = false } = {}) => {
      setSearchParams((previous) => writeAnalyticsParams(previous, patch), { replace });
    },
    [setSearchParams],
  );

  /** Pick a preset range; it clears any custom window. */
  const setRange = useCallback((range) => update({ range, from: null, to: null }), [update]);

  /** Set a custom window (a bar click or a selection), kept beside the range so removing it returns there. */
  const setWindow = useCallback(
    (from, to) => update({ from: new Date(from).toISOString(), to: new Date(to).toISOString() }),
    [update],
  );

  const clearWindow = useCallback(() => update({ from: null, to: null }), [update]);

  const setFilter = useCallback((name, value) => update({ [name]: value || null }, { replace: true }), [update]);

  /** Remove every filter at once (one history entry), keeping the range and the view. */
  const clearFilters = useCallback(
    () => update({ protocol: null, operation: null, container: null, node: null }, { replace: true }),
    [update],
  );

  return {
    params,
    search,
    update,
    setRange,
    setWindow,
    clearWindow,
    setFilter,
    clearFilters,
    /** The common query parameters for an API call, plus route-specific overrides. */
    query: useCallback((overrides = {}) => analyticsQuery(params, overrides), [params]),
    /** The window in milliseconds and its bucket width, for skeletons and summaries. */
    window: useMemo(() => windowFor(params), [params]),
  };
}
