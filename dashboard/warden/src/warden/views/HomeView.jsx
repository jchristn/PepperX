/**
 * Home (W16.5): what Warden is doing now and where to go next. KPI cards, health, the request activity chart,
 * recent failed requests, quick actions the caller is allowed to take, and the external services card. Each panel
 * loads on its own, so one failing source leaves the rest of the page intact. When the server refuses request history
 * (403, a role without it), its KPIs are hidden and its panels say so, rather than reading as a quiet system.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import ActivityChart, { getTimeRange } from '@components/ActivityChart.jsx';
import { LONG_HISTORY_RANGES } from '@components/TimeRangeControl.jsx';
import { Badge, MethodBadge, StatusBadge } from '@components/Badges.jsx';
import CopyButton from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import { ExternalIcon } from '@components/Icons.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { wardenConfig } from '../config.js';
import { useTour } from '../components/Tour.jsx';
import { pathFor } from '../navigation.js';
import { RequestInspector } from './RequestHistoryView.jsx';

const RECENT_SCAN = 50;
const RECENT_SHOWN = 6;

/** Whether a failed load was refused for the caller's role (403), as opposed to missing or broken. */
const isRefused = (error) => error?.status === 403;

function ExternalServices() {
  const { t } = useTranslation();
  const { externalServices } = wardenConfig();
  const services = [
    { key: 'grafana', url: externalServices.grafana, credentials: externalServices.grafanaCredentials || null },
    { key: 'prometheus', url: externalServices.prometheus },
    { key: 'tempo', url: externalServices.tempo },
    { key: 'edgeUi', url: externalServices.edgeUi },
  ];
  return (
    <Card title={t('warden.home.externalTitle')} help={t('warden.home.externalHelp')}>
      <div className="observability-grid">
        {services.map((service) => (
          <article key={service.key} className="observability-card">
            <h3 className="card-title">{t(`warden.home.services.${service.key}`)}</h3>
            <p className="muted text-sm">{t(`warden.home.services.${service.key}Help`)}</p>
            {service.url ? (
              <span className="row">
                <a href={service.url} target="_blank" rel="noopener noreferrer" className="mono">
                  {service.url} <ExternalIcon size={12} />
                </a>
                <CopyButton value={service.url} title={t('warden.home.copyUrl')} />
              </span>
            ) : (
              <span className="muted">{t('warden.home.notConfigured')}</span>
            )}
            {service.credentials ? <p className="text-sm">{t('warden.home.credentials', { value: service.credentials })}</p> : null}
          </article>
        ))}
      </div>
    </Card>
  );
}

export default function HomeView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const formatters = useFormatters();
  const tour = useTour();
  const { api, health, allows, whoami } = useAuth();
  const [rangeId, setRangeId] = useState('day');
  const [summary, setSummary] = useState(null);
  const [summaryError, setSummaryError] = useState(null);
  const [recent, setRecent] = useState(null);
  const [recentError, setRecentError] = useState(null);
  const [detail, setDetail] = useState(null);
  const [loadedAt, setLoadedAt] = useState(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    setLoading(true);
    const range = getTimeRange(rangeId);
    const now = Date.now();
    const window = { fromUtc: new Date(now - range.hours * 3_600_000).toISOString(), toUtc: new Date(now).toISOString() };

    const [summaryResult, recentResult] = await Promise.allSettled([
      api.requestHistorySummary({ ...window, bucketMinutes: range.bucketMinutes }),
      api.requestHistory({ ...window, page: 1, pageSize: RECENT_SCAN }),
    ]);
    setSummary(summaryResult.status === 'fulfilled' ? summaryResult.value : null);
    setSummaryError(summaryResult.status === 'rejected' ? summaryResult.reason : null);
    setRecent(recentResult.status === 'fulfilled' ? recentResult.value.items.filter((item) => item.statusCode === 401 || item.statusCode === 403).slice(0, RECENT_SHOWN) : null);
    setRecentError(recentResult.status === 'rejected' ? recentResult.reason : null);

    setLoadedAt(new Date());
    setLoading(false);
  }, [api, rangeId]);

  useEffect(() => {
    void load();
  }, [load]);

  const summaryRefused = isRefused(summaryError);
  const recentRefused = isRefused(recentError);
  const total = summary?.totalCount ?? 0;
  const successRate = total > 0 ? (summary.totalSuccess ?? 0) / total : null;

  const quickActions = [
    { key: 'addTenant', to: pathFor('tenants'), requires: 'globalAdmin' },
    { key: 'setup', to: pathFor('setup'), requires: 'tenantAdmin' },
    { key: 'addUser', to: pathFor('users'), requires: 'tenantAdmin' },
    { key: 'addCredential', to: pathFor('credentials'), requires: 'tenantAdmin' },
    { key: 'inspectFailures', to: `${pathFor('requests')}?statusCode=403`, requires: 'any', hidden: recentRefused },
    { key: 'openExplorer', to: pathFor('explorer'), requires: 'any' },
  ].filter((action) => !action.hidden && allows(action.requires));

  const recentColumns = [
    { key: 'when', label: t('warden.fields.when'), render: (item) => <span title={formatters.dateTime(item.createdUtc)}>{formatters.relative(item.createdUtc)}</span> },
    { key: 'method', label: t('warden.fields.method'), render: (item) => <MethodBadge method={item.method} /> },
    { key: 'path', label: t('warden.fields.path'), cellClass: 'mono break-all', render: (item) => item.path },
    { key: 'status', label: t('warden.fields.status'), render: (item) => <StatusBadge status={item.statusCode} /> },
  ];

  return (
    <div className="page">
      <PageHeader
        title={t('warden.nav.home')}
        subtitle={t('warden.pages.home.summary', { name: whoami?.email || whoami?.principalId || '' })}
        actions={
          <>
            {loadedAt ? <span className="muted text-sm">{t('warden.home.loadedAt', { time: formatters.time(loadedAt) })}</span> : null}
            <button type="button" className="button-secondary" onClick={tour.start}>
              {t('warden.tour.take')}
            </button>
          </>
        }
      />

      <div className="metric-grid warden-home-kpis">
        <Metric
          label={t('warden.home.kpiHealth')}
          value={<Badge tone={health.state === 'healthy' ? 'success' : health.state === 'checking' ? 'neutral' : 'danger'}>{t(`warden.health.${health.state}`)}</Badge>}
          note={health.report ? t('warden.home.uptime', { uptime: formatters.duration(health.report.uptimeMs) }) : null}
        />
        {summaryRefused ? null : (
          <>
            <Metric label={t('warden.home.kpiRequests')} value={summary ? formatters.number(total) : t('warden.common.none')} note={t(`warden.home.range.${rangeId}`)} />
            <Metric
              label={t('warden.home.kpiSuccessRate')}
              value={successRate === null ? t('warden.common.none') : formatters.percent(successRate)}
              tone={successRate !== null && successRate < 0.95 ? 'warning' : null}
            />
            <Metric label={t('warden.home.kpiLatency')} value={summary ? formatters.latency(summary.averageDurationMs) : t('warden.common.none')} note={t('warden.requests.latencyNote')} />
          </>
        )}
      </div>

      <Card title={summaryRefused ? t('warden.home.activity') : undefined}>
        {summaryRefused ? (
          <p className="muted">{t('warden.home.notForRole')}</p>
        ) : summaryError?.isMissingRoute ? (
          <p className="muted">{t('warden.home.historyUnavailable')}</p>
        ) : (
          <ActivityChart
            summary={summary}
            rangeId={rangeId}
            ranges={LONG_HISTORY_RANGES}
            onRangeChange={setRangeId}
            onRefresh={() => void load()}
            loading={loading}
            title={t('warden.home.activity')}
            onBucketClick={(bucket) => navigate(`${pathFor('requests')}?fromUtc=${encodeURIComponent(bucket.bucketStartUtc)}&toUtc=${encodeURIComponent(bucket.bucketEndUtc)}`)}
          />
        )}
      </Card>

      <Card
        title={t('warden.home.recentFailures')}
        help={t('warden.home.recentFailuresHelp', { count: RECENT_SCAN })}
        actions={recentRefused ? null : <Link to={pathFor('requests')}>{t('warden.home.viewAll')}</Link>}
      >
        {recentRefused ? (
          <p className="muted">{t('warden.home.notForRole')}</p>
        ) : recent === null ? (
          <p className="muted">{t('warden.home.historyUnavailable')}</p>
        ) : (
          <DataTable columns={recentColumns} items={recent} emptyMessage={t('warden.home.noFailures')} onRowClick={async (item) => setDetail(await api.requestHistoryEntry(item.id).catch(() => item))} />
        )}
      </Card>

      {quickActions.length > 0 ? (
        <nav className="home-cta-row" aria-label={t('warden.home.quickActions')}>
          {quickActions.map((action) => (
            <Link key={action.key} className="home-cta" to={action.to}>
              <span className="home-cta-title">{t(`warden.home.actions.${action.key}`)}</span>
              <span className="home-cta-help">{t(`warden.home.actionsHelp.${action.key}`)}</span>
              <span className="home-cta-go" aria-hidden="true">&rarr;</span>
            </Link>
          ))}
        </nav>
      ) : null}

      <ExternalServices />

      <RequestInspector entry={detail} onClose={() => setDetail(null)} />
    </div>
  );
}
