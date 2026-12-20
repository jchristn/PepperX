/**
 * Data of a page that watches something change: it loads once, again on request, and every 5 seconds by itself while
 * `isBusy(data)` says that work is in progress. The last good answer stays on screen when a later load fails, with the
 * error beside it and `loadedUtc` saying how old it is, so that old health never passes for current.
 *
 * `paused` stops the polling (a dialog is open); `reload` always loads.
 */

import { useCallback, useEffect, useRef, useState } from 'react';

export const BUSY_POLL_SECONDS = 5;

export default function useLive(loader, dependencies, { isBusy = null, paused = false } = {}) {
  const [state, setState] = useState({ data: null, error: null, loading: true, loadedUtc: null });
  const generation = useRef(0);
  const running = useRef(false);

  const reload = useCallback(async () => {
    generation.current += 1;
    const current = generation.current;
    running.current = true;
    setState((previous) => ({ ...previous, loading: true }));
    try {
      const data = await loader();
      if (generation.current === current) setState({ data, error: null, loading: false, loadedUtc: new Date().toISOString() });
    } catch (error) {
      if (generation.current === current) setState((previous) => ({ ...previous, error, loading: false }));
    } finally {
      if (generation.current === current) running.current = false;
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, dependencies);

  useEffect(() => {
    void reload();
    return () => {
      // An answer that arrives after the page has moved on belongs to nobody.
      generation.current += 1;
    };
  }, [reload]);

  const busy = Boolean(state.data && isBusy?.(state.data));
  useEffect(() => {
    if (!busy || paused) return undefined;
    const timer = window.setInterval(() => {
      if (!running.current) void reload();
    }, BUSY_POLL_SECONDS * 1000);
    return () => window.clearInterval(timer);
  }, [busy, paused, reload]);

  return { ...state, busy, reload };
}
