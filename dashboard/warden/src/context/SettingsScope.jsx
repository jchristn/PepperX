/**
 * Where the changes of the settings page go: to every controller (`?scope=cluster`) or to the one that answers.
 *
 * The page makes one `useSettingsScopeState` and hands it to its sections through the context. They save with `save`,
 * ask `lockOf` whether a field can be edited, and show what became of a change for all controllers. The choice belongs
 * to the page and is not kept. A section outside of it, and every section in Memory mode, changes its one controller.
 */

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { clusterOutcome, withUsefulRestarts } from '@utils/clusterSettings.js';

const PENDING_POLL_MS = 3000;

/** `scope` is null until the first answer, which decides the default. */
const START = { cluster: null, error: null, isReady: false, scope: null };
const ONE_CONTROLLER = { cluster: null, error: null, isReady: true, scope: 'controller' };

const SettingsScopeContext = createContext(null);

export const SettingsScopeProvider = SettingsScopeContext.Provider;

const isPending = (member) => member.State === 'Pending';

export function useSettingsScopeState(settings = null) {
  const { t } = useTranslation();
  const { client, notify, mode } = useApp();
  const [state, setState] = useState(START);
  const [outcome, setOutcome] = useState(null);
  // An answer for another server, or for a page that is gone, belongs to nobody.
  const generation = useRef(0);

  /** The revision only grows, so an older answer that arrives late is dropped. */
  const accept = useCallback((cluster) => {
    if (!Array.isArray(cluster?.Controllers)) return;
    setState((previous) => {
      if (previous.cluster && cluster.Revision < previous.cluster.Revision) return previous;
      const running = cluster.Controllers.filter((controller) => controller.State !== 'Offline').length;
      // Only the first answer picks, so that the choice never changes under someone who is editing.
      return { cluster: withUsefulRestarts(cluster), error: null, isReady: true, scope: previous.scope ?? (running > 1 ? 'cluster' : 'controller') };
    });
  }, []);

  const refresh = useCallback(async () => {
    if (!client || mode === 'Memory') return;
    const current = generation.current;
    try {
      const cluster = await client.clusterSettings();
      if (generation.current !== current) return;
      if (Array.isArray(cluster?.Controllers)) accept(cluster);
      else setState(ONE_CONTROLLER);
    } catch (caught) {
      if (generation.current !== current) return;
      // A controller of an older version has no such route, and Memory mode works alone.
      if (caught.status === 404 || caught.errorType === 'NotSupportedInMode') setState(ONE_CONTROLLER);
      else setState((previous) => ({ ...previous, error: caught, isReady: true, scope: previous.scope ?? 'controller' }));
    }
  }, [client, mode, accept]);

  useEffect(() => {
    setState(mode === 'Memory' ? ONE_CONTROLLER : START);
    setOutcome(null);
    void refresh();
    return () => {
      generation.current += 1;
    };
  }, [refresh, mode]);

  // The answer to a change waits a few seconds for the controllers. Those that take longer are looked at again.
  useEffect(() => {
    if (![...(state.cluster?.Controllers ?? []), ...(state.cluster?.StorageNodes ?? [])].some(isPending)) return undefined;
    const timer = window.setTimeout(() => void refresh(), PENDING_POLL_MS);
    return () => window.clearTimeout(timer);
  }, [state, refresh]);

  return useMemo(() => {
    const { cluster, error, isReady } = state;
    const scope = state.scope ?? 'controller';
    const isForAll = scope === 'cluster';
    const isSet = (name) => (cluster ? name in cluster.Settings : Boolean(settings?.SetForCluster?.includes(name)));

    /**
     * Save `update` where the choice says. `send` gets the options for the client; `saved` is the message for one
     * controller. `section` says where the result for all controllers is shown.
     */
    const save = async (section, update, { saved, send = (...options) => client.updateServerSettings(update, ...options) }) => {
      setOutcome(null);
      const current = generation.current;
      try {
        const result = await (isForAll ? send({ scope: 'cluster' }) : send());
        if (!isForAll) {
          notify(saved, 'success');
        } else if (generation.current === current) {
          const change = { section, names: Object.keys(update), restarts: result.RestartRequired ?? [] };
          accept(result.Cluster);
          setOutcome(change);
          const { behind } = clusterOutcome(result.Cluster, change);
          notify(t(behind.length > 0 ? 'settings.scope.savedPartly' : 'settings.scope.saved'), behind.length > 0 ? 'warning' : 'success');
        }
        return result;
      } catch (caught) {
        // Someone else may have set it for all controllers since this page was loaded.
        if (caught.status === 409) void refresh();
        throw caught;
      }
    };

    const release = async (name) => {
      setOutcome(null);
      accept(await client.releaseClusterSetting(name));
    };

    return {
      scope,
      isForAll,
      setScope: (next) => setState((previous) => ({ ...previous, scope: next })),
      isReady,
      /** Whether there is a choice at all. */
      isAvailable: cluster !== null,
      cluster,
      error,
      outcome,
      refresh,
      save,
      release,
      isSet,
      /** Why a field cannot be edited: `set` (it is set for all controllers), `mode`, or null. */
      lockOf: (name) => {
        if (name === 'Mode') return isForAll ? 'mode' : null;
        return !isForAll && isSet(name) ? 'set' : null;
      },
    };
  }, [state, outcome, settings, client, notify, t, accept, refresh]);
}

export function useSettingsScope() {
  const shared = useContext(SettingsScopeContext);
  const { client, notify } = useApp();
  const alone = useMemo(
    () => ({
      scope: 'controller',
      isForAll: false,
      isReady: true,
      isAvailable: false,
      cluster: null,
      outcome: null,
      isSet: () => false,
      lockOf: () => null,
      save: async (section, update, { saved, send = (...options) => client.updateServerSettings(update, ...options) }) => {
        const result = await send();
        notify(saved, 'success');
        return result;
      },
    }),
    [client, notify],
  );
  return shared ?? alone;
}
