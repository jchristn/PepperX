/**
 * Landing view: what this node holds, what it is serving, and what needs looking at.
 *
 * Every request is issued through `Promise.allSettled` so one failing endpoint degrades a single
 * card rather than blanking the page; statistics and request history are independent subsystems,
 * and a node with history disabled should still show its storage rollup.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { MISSING_VALUE } from '../i18n/formatters.js';
import ActivityChart, { getTimeRange, rangeWindow } from '@components/ActivityChart.jsx';
import DataTable from '@components/DataTable.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { AlertIcon } from '@components/Icons.jsx';
import { MemoryGauge, TypeCountGrid } from '@components/DataTypePanels.jsx';
import { ClusterMetric, StorageBanner, loadStorageGlance, storageAttention } from '@components/storage/HomeStorage.jsx';
import { hitRate, memoryLevel } from '@utils/valueTypes.js';

export default function HomeView() {
  const { t } = useTranslation();
  const { client, mode } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();

  const [rangeId, setRangeId] = useState('day');
  const [stats, setStats] = useState(null);
  const [summary, setSummary] = useState(null);
  const [glance, setGlance] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const load = useCallback(
    async (nextRangeId = rangeId) => {
      if (!client) return;
      setLoading(true);

      const window = rangeWindow(nextRangeId);
      const [statsResult, summaryResult, glanceResult] = await Promise.allSettled([
        client.statistics(),
        client.requestHistorySummary({
          fromUtc: window.from.toISOString(),
          toUtc: window.to.toISOString(),
          bucketMinutes: getTimeRange(nextRangeId).bucketMinutes,
        }),
        loadStorageGlance(client),
      ]);

      setStats(statsResult.status === 'fulfilled' ? statsResult.value : null);
      setSummary(summaryResult.status === 'fulfilled' ? summaryResult.value : null);
      setGlance(glanceResult.status === 'fulfilled' ? glanceResult.value : null);
      setError(statsResult.status === 'rejected' ? statsResult.reason : null);
      setLoading(false);
    },
    [client, rangeId],
  );

  useEffect(() => {
    void load(rangeId);
  }, [load, rangeId]);

  const nodes = stats?.Nodes ?? [];
  const successRate = summary?.TotalCount > 0 ? summary.TotalSuccess / summary.TotalCount : null;

  const storageLines = mode === 'Memory' ? [] : storageAttention(t, formatters, glance);
  const attention = [];
  for (const node of nodes) {
    if (!node.IsAlive) {
      attention.push({
        key: `node-${node.Id}`,
        message: t('home.attentionDeadNode', {
          id: node.Id,
          age: formatters.duration(node.HeartbeatAgeSeconds * 1000),
        }),
        to: '/cluster',
      });
    }
  }
  attention.push(...storageLines);
  if (summary?.TotalFailure > 0) {
    attention.push({
      key: 'failures',
      message: t('home.attentionFailures', { count: summary.TotalFailure }),
      to: `/analytics/requests?range=${rangeId}&outcome=failure`,
    });
  }

  // Memory mode (D15): the statistics carry the memory report; flag a node close to its limit.
  const memory = stats?.Memory?.Applicable ? stats.Memory : null;
  const memoryRatio = memory && memory.MaxMemoryBytes > 0 ? memory.UsedBytes / memory.MaxMemoryBytes : null;
  if (memory && memoryLevel(memoryRatio) !== 'ok' && memoryLevel(memoryRatio) !== 'notice') {
    attention.push({
      key: 'memory',
      message: t('home.attentionMemory', { percent: formatters.percent(memoryRatio) }),
      to: '/node/capacity',
    });
  }
  const snapshots = stats?.Snapshots?.Applicable ? stats.Snapshots : null;
  if (snapshots?.Failed > 0) {
    attention.push({ key: 'snapshots', message: t('home.attentionSnapshots', { count: snapshots.Failed }), to: '/node/capacity' });
  }
  const keyspaceHitRate = memory ? hitRate(memory.KeyspaceHits, memory.KeyspaceMisses) : null;

  const topContainers = [...(stats?.Containers ?? [])]
    .sort((a, b) => b.TotalBytes - a.TotalBytes)
    .slice(0, 5);

  return (
    <div className="page">
      <PageHeader title={t('home.title')} subtitle={t('home.subtitle')} />

      <ErrorBanner error={error} onRetry={() => void load()} />

      {mode === 'Memory' ? null : <StorageBanner glance={glance} />}

      <div className="metric-grid">
        <Metric
          label={t('home.containers')}
          value={stats ? formatters.number(stats.ContainerCount) : '—'}
          note={t('home.objects') + ': ' + (stats ? formatters.number(stats.ObjectCount) : '—')}
        />
        {mode === 'Memory' ? (
          <Metric
            label={t('home.memoryUsed')}
            value={memory ? formatters.bytes(memory.UsedBytes) : MISSING_VALUE}
            note={memoryRatio === null ? null : t('home.memoryOfLimit', { percent: formatters.percent(memoryRatio) })}
            tone={memoryLevel(memoryRatio) === 'danger' ? 'danger' : memoryLevel(memoryRatio) === 'warning' ? 'warning' : null}
          />
        ) : (
          <Metric
            label={t('home.stored')}
            value={stats ? formatters.bytes(stats.TotalBytes) : '—'}
            note={stats?.StorageFreeBytes > 0 ? `${t('capacity.storageFree')}: ${formatters.bytes(stats.StorageFreeBytes)}` : null}
          />
        )}
        <Metric
          label={t('home.requests')}
          value={summary ? formatters.number(summary.TotalCount) : '—'}
          note={successRate === null ? null : `${t('home.successRate')}: ${formatters.percent(successRate)}`}
          tone={summary?.TotalFailure > 0 ? 'warning' : null}
        />
        <ClusterMetric glance={glance} statNodes={nodes} />
      </div>

      <div className="split-grid">
        <Card title={t('home.keysByType')} help={t('home.keysByTypeHint')}>
          {stats ? <TypeCountGrid keysByType={stats.KeysByType} /> : <p className="muted card-padded">{t('common.loading')}</p>}
        </Card>

        {mode === 'Memory' ? (
          <Card title={t('home.memory')} actions={<Link className="button-secondary" to="/node/capacity">{t('nav.capacity')}</Link>}>
            {memory ? (
              <div className="card-padded">
                <MemoryGauge usedBytes={memory.UsedBytes} maxBytes={memory.MaxMemoryBytes} />
                <dl className="detail-grid is-compact memory-facts">
                  <dt>{t('memory.policy')}</dt>
                  <dd className="mono">{memory.EvictionPolicy}</dd>
                  <dt>{t('memory.hitRate')}</dt>
                  <dd>{keyspaceHitRate === null ? MISSING_VALUE : formatters.percent(keyspaceHitRate)}</dd>
                  <dt>{t('memory.evictedKeys')}</dt>
                  <dd>{formatters.number(memory.EvictedKeys)}</dd>
                  <dt>{t('memory.expiredKeys')}</dt>
                  <dd>{formatters.number(memory.ExpiredKeys)}</dd>
                </dl>
              </div>
            ) : (
              <p className="muted card-padded">{t('common.loading')}</p>
            )}
          </Card>
        ) : (
          <Card title={t('home.snapshots')} help={t('home.snapshotsHint')}>
            {snapshots ? (
              <dl className="detail-grid is-compact card-padded">
                <dt>{t('home.snapshotLag')}</dt>
                <dd>{formatters.duration(snapshots.LagSeconds * 1000)}</dd>
                <dt>{t('home.snapshotMaxLag')}</dt>
                <dd>{formatters.duration(snapshots.MaxLagSeconds * 1000)}</dd>
                <dt>{t('home.snapshotDirty')}</dt>
                <dd>{formatters.number(snapshots.Dirty)}</dd>
                <dt>{t('home.snapshotWritten')}</dt>
                <dd>{formatters.number(snapshots.Written)}</dd>
                <dt>{t('home.snapshotFailed')}</dt>
                <dd>{formatters.number(snapshots.Failed)}</dd>
              </dl>
            ) : (
              <p className="muted card-padded">{stats ? t('common.unknown') : t('common.loading')}</p>
            )}
          </Card>
        )}
      </div>

      <Card>
        <ActivityChart
          summary={summary}
          rangeId={rangeId}
          onRangeChange={setRangeId}
          onRefresh={() => void load()}
          autoRefreshKey="home-chart"
          onBucketClick={() => navigate(`/analytics/requests?range=${rangeId}`)}
          loading={loading}
          title={t('home.activity')}
        />
      </Card>

      <div className="split-grid">
        <Card title={t('home.attention')}>
          {attention.length === 0 ? (
            <p className="muted card-padded">{t('home.attentionNone')}</p>
          ) : (
            <ul className="attention-list">
              {attention.map((item) => (
                <li key={item.key}>
                  <AlertIcon size={16} />
                  <span>{item.message}</span>
                  <Link to={item.to}>{t('common.view')}</Link>
                </li>
              ))}
            </ul>
          )}
        </Card>

        <Card title={t('home.quickActions')}>
          <ul className="quick-actions">
            <li>
              <Link to="/data/containers">{t('home.quickCreateContainer')}</Link>
              <p className="muted">{t('home.quickCreateContainerHint')}</p>
            </li>
            <li>
              <Link to="/data/search">{t('home.quickSearch')}</Link>
              <p className="muted">{t('home.quickSearchHint')}</p>
            </li>
            <li>
              <Link to="/explorer">{t('home.quickExplorer')}</Link>
              <p className="muted">{t('home.quickExplorerHint')}</p>
            </li>
          </ul>
        </Card>
      </div>

      <Card
        title={t('capacity.byContainer')}
        actions={<Link className="button-secondary" to="/data/containers">{t('nav.containers')}</Link>}
      >
        <DataTable
          columns={[
            { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name}</strong> },
            { key: 'ObjectCount', label: t('containers.objects'), align: 'right', render: (item) => formatters.number(item.ObjectCount) },
            { key: 'TotalBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.TotalBytes) },
          ]}
          items={topContainers}
          loading={loading && !stats}
          emptyMessage={t('containers.empty')}
          rowId={(item) => item.Id}
          onRowClick={(item) => navigate(`/data/containers/${encodeURIComponent(item.Name)}`)}
        />
      </Card>
    </div>
  );
}
