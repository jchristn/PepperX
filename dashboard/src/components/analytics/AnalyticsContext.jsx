/**
 * State shared by every panel on the Analytics page: the toolbar's range and filters, the window they
 * describe, the catalog, and a refresh counter. Every chart reads its window from here, which is what
 * makes the one range control drive every chart on a tab.
 */

import { createContext, useContext } from 'react';

import { useApp } from '@context/AppContext.jsx';
import useAsync from '@hooks/useAsync.js';
import { isAnalyticsRefused, isAnalyticsUnavailable } from '@utils/analytics.js';

export const AnalyticsContext = createContext(null);

export function useAnalytics() {
  const context = useContext(AnalyticsContext);
  if (!context) throw new Error('useAnalytics must be used inside the Analytics page.');
  return context;
}

/**
 * Load one analytics view. Reloads when the client, the key (built from the toolbar's query), or the
 * refresh counter changes. Loads go through `useAsync`, whose generation guard keeps a slow response
 * from overwriting a newer one, and are tracked so auto refresh skips a tick while any is running.
 *
 * @param {(client: import('@utils/api.js').default) => Promise<any>} loader
 * @param {any} key Anything JSON-serializable that identifies the request.
 */
export function useAnalyticsData(loader, key) {
  const { client } = useApp();
  const { refreshKey, track } = useAnalytics();
  const keyText = JSON.stringify(key);
  return useAsync(
    () => (client ? track(loader(client)) : Promise.resolve(null)),
     
    [client, keyText, refreshKey],
  );
}

/**
 * The ChartFrame state for a load: loading only until the first answer (a refresh keeps the old chart),
 * unavailable on a node without the routes, refused when the server answers 403 (the caller's role or
 * credentials do not include reading analytics, which is not an error to retry), disabled when the
 * catalog says recording is off and there is nothing stored, empty when `isEmpty(data)`, partial when
 * the server says so.
 */
export function frameState(result, catalog, isEmpty = () => false) {
  const data = result?.data ?? null;
  const unavailable = isAnalyticsUnavailable(result?.error);
  const refused = isAnalyticsRefused(result?.error);
  const empty = data ? Boolean(isEmpty(data)) : false;
  return {
    loading: Boolean(result?.loading) && !data,
    error: unavailable || refused ? null : result?.error ?? null,
    unavailable,
    refused,
    onRetry: result?.run ? () => result.run().catch(() => {}) : null,
    empty,
    disabled: empty && catalog?.Enabled === false,
    partial: Boolean(data?.Partial),
  };
}
