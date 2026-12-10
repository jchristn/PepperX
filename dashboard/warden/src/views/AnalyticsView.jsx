/**
 * Analytics (Phase M25, D41): request history plus pre-aggregated rollups of every request on every
 * protocol, and sampled gauges, over the last hour, day, week, or month.
 *
 * Layout, top to bottom: the page header (its heading names the current view), the toolbar (the view
 * selector, one range control, and the filters, outside every chart), and the active view's panel.
 * The view is in the route (`/analytics/:tab`); range and filters live in the query string
 * (`useAnalyticsParams`), so switching views keeps them and one link pins all of it.
 */

import React, { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useAnalyticsParams from '@hooks/useAnalyticsParams.js';
import useAsync from '@hooks/useAsync.js';
import PageHeader from '@components/PageHeader.jsx';
import { Badge } from '@components/Badges.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { ExternalIcon, InfoIcon } from '@components/Icons.jsx';
import AnalyticsViewSelect from '@components/analytics/AnalyticsViewSelect.jsx';
import AnalyticsToolbar from '@components/analytics/AnalyticsToolbar.jsx';
import ObservabilitySection from '@components/ObservabilitySection.jsx';
import { AnalyticsContext } from '@components/analytics/AnalyticsContext.jsx';
import { ANALYTICS_TABS, DEFAULT_TAB, windowFor } from '@utils/analytics.js';
import { analyticsMockScenario } from '@utils/api.js';

const PANELS = {
  requests: lazy(() => import('./analytics/RequestsPanel.jsx')),
  protocols: lazy(() => import('./analytics/ProtocolsPanel.jsx')),
  latency: lazy(() => import('./analytics/LatencyPanel.jsx')),
  errors: lazy(() => import('./analytics/ErrorsPanel.jsx')),
  throughput: lazy(() => import('./analytics/ThroughputPanel.jsx')),
  connections: lazy(() => import('./analytics/ConnectionsPanel.jsx')),
  uploads: lazy(() => import('./analytics/UploadsPanel.jsx')),
  capacity: lazy(() => import('./analytics/CapacityPanel.jsx')),
  inventory: lazy(() => import('./analytics/InventoryPanel.jsx')),
  keyspace: lazy(() => import('./analytics/KeyspacePanel.jsx')),
  hotspots: lazy(() => import('./analytics/HotspotsPanel.jsx')),
};

/** The Grafana host, derived from the node's endpoint as the Observability page does. */
function grafanaUrl(endpoint) {
  try {
    return `http://${new URL(endpoint).hostname || '127.0.0.1'}:3001/d/pepperx-overview`;
  } catch {
    return 'http://127.0.0.1:3001/d/pepperx-overview';
  }
}

export default function AnalyticsView() {
  const { tab } = useParams();
  const location = useLocation();
  if (!ANALYTICS_TABS.includes(tab)) {
    return <Navigate to={`/analytics/${DEFAULT_TAB}${location.search}`} replace />;
  }
  return <AnalyticsPage tab={tab} />;
}

function AnalyticsPage({ tab }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const location = useLocation();
  // Warden (PARITY.md): `analyticsTabs` limits the view selector to what the caller may read, and `warden` leaves out
  // the Grafana link and the Observability section, which point at the PepperX node's own stack.
  const { client, mode: nodeMode, endpoint, analyticsTabs, warden } = useApp();

  // `/observability` redirects to `#observability`; the router does not scroll to a hash on its own.
  // The panels above load asynchronously and push the section down as their charts arrive, so keep
  // it in view for a few seconds, and stop as soon as the reader scrolls or types.
  useEffect(() => {
    if (location.hash !== '#observability') return undefined;
    const started = Date.now();
    let timer = null;
    const stop = () => {
      window.clearInterval(timer);
      for (const name of ['wheel', 'touchstart', 'keydown', 'mousedown']) window.removeEventListener(name, stop);
    };
    const pin = () => {
      const section = document.getElementById('observability');
      if (section) section.scrollIntoView({ block: 'start' });
      if (Date.now() - started > 4000) stop();
    };
    for (const name of ['wheel', 'touchstart', 'keydown', 'mousedown']) window.addEventListener(name, stop, { passive: true });
    pin();
    timer = window.setInterval(pin, 250);
    return stop;
  }, [location.hash]);
  const { params, search, setRange, setWindow, clearWindow, setFilter, clearFilters, query } = useAnalyticsParams();

  const [refreshKey, setRefreshKey] = useState(0);
  const pending = useRef(0);
  const [busy, setBusy] = useState(false);

  const track = useCallback((promise) => {
    pending.current += 1;
    setBusy(true);
    const settle = () => {
      pending.current = Math.max(0, pending.current - 1);
      if (pending.current === 0) setBusy(false);
    };
    promise.then(settle, settle);
    return promise;
  }, []);

  const refresh = useCallback(() => {
    if (pending.current > 0) return;
    setRefreshKey((value) => value + 1);
  }, []);

  // `now` moves on every refresh, so a preset range slides forward with auto refresh.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const timeWindow = useMemo(() => windowFor(params), [params, refreshKey]);

  const catalogResult = useAsync(
    () => (client ? track(client.analyticsCatalog(query())) : Promise.resolve(null)),
     
    [client, params.range, params.from, params.to, refreshKey],
  );
  const catalog = catalogResult.data;
  // Every analytics response carries the mode it was computed in; the node's identity is the fallback.
  const mode = catalog?.Mode ?? nodeMode;

  const context = useMemo(
    () => ({
      params,
      query,
      window: timeWindow,
      refreshKey,
      track,
      catalog,
      catalogError: catalogResult.error,
      mode,
      setWindow,
      setFilter,
      setRange,
      tab,
    }),
    [params, query, timeWindow, refreshKey, track, catalog, catalogResult.error, mode, setWindow, setFilter, setRange, tab],
  );

  const Panel = PANELS[tab];
  const mock = analyticsMockScenario();

  return (
    <div className="page analytics-page">
      <PageHeader
        breadcrumb={t('analytics.title')}
        title={t(`analytics.tabs.${tab}`)}
        titleId="analytics-view-heading"
        subtitle={t('analytics.subtitle')}
        actions={
          <div className="row analytics-header-actions">
            {mock ? (
              <Badge tone="warning" title={t('analytics.mockHint')}>
                {t('analytics.mock', { scenario: mock })}
              </Badge>
            ) : null}
            <Badge tone="info">{t(mode === 'Memory' ? 'analytics.modeMemory' : 'analytics.modeDurable')}</Badge>
            {warden ? null : (
              <a className="button-secondary" href={grafanaUrl(endpoint)} target="_blank" rel="noopener noreferrer">
                <ExternalIcon size={14} /> {t('analytics.grafana')}
              </a>
            )}
          </div>
        }
      />

      {catalog && catalog.Enabled === false && tab !== 'requests' ? (
        <div className="banner banner-warning" role="status">
          <InfoIcon size={16} />
          <span>{t('analytics.empty.disabledBanner')}</span>
        </div>
      ) : null}

      <AnalyticsContext.Provider value={context}>
        <div className="analytics-layout">
          <AnalyticsToolbar
            view={<AnalyticsViewSelect value={tab} views={analyticsTabs} onChange={(key) => navigate(`/analytics/${key}${search ? `?${search}` : ''}`)} />}
            tab={tab}
            params={params}
            catalog={catalog}
            mode={mode}
            busy={busy}
            onRange={setRange}
            onClearWindow={clearWindow}
            onFilter={setFilter}
            onClearFilters={clearFilters}
            onRefresh={refresh}
          />
          <section id="analytics-panel" className="analytics-panel" aria-labelledby="analytics-view-heading">
            <Suspense fallback={<LoadingState />}>
              <Panel />
            </Suspense>
          </section>
        </div>
      </AnalyticsContext.Provider>

      {warden ? null : <ObservabilitySection />}
    </div>
  );
}
