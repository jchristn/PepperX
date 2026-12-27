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
import useFocusRequest from '@hooks/useFocusRequest.js';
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
import { NFS_SETTINGS_PATH, nfsState } from '@utils/nfsExports.js';
import { SMB_SETTINGS_PATH, smbRestartPending } from '@utils/smb.js';
import { dismissKeyRenames, dismissedCount, keyRenamesPath, loadKeyRenameSummary } from '@utils/keyRenames.js';

export default function HomeView() {
  const { t } = useTranslation();
  const { client, mode, endpoint, serverInfo } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();
  const focusAttention = useFocusRequest('home-attention');

  const [rangeId, setRangeId] = useState('day');
  const [stats, setStats] = useState(null);
  const [summary, setSummary] = useState(null);
  const [glance, setGlance] = useState(null);
  // Keys the 0.7.0 upgrade renamed (F20): a line here until dismissed, remembered per controller.
  const [renames, setRenames] = useState(null);
  const [unshared, setUnshared] = useState([]);
  const [unstarted, setUnstarted] = useState([]);
  const [renamesDismissedAt, setRenamesDismissedAt] = useState(() => dismissedCount(endpoint));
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

  useEffect(() => {
    setRenamesDismissedAt(dismissedCount(endpoint));
  }, [endpoint]);

  // Read once the mode is known: a Memory controller starts empty and has nothing to rename. A failure leaves the line out.
  const modeKnown = Boolean(serverInfo);
  useEffect(() => {
    let isCurrent = true;
    setRenames(null);
    if (!client || !modeKnown || mode === 'Memory') return undefined;
    loadKeyRenameSummary(client)
      .then((value) => {
        if (isCurrent) setRenames(value);
      })
      .catch(() => {});
    return () => {
      isCurrent = false;
    };
  }, [client, modeKnown, mode]);

  // A file protocol that waits for a restart, or is on with nothing to mount. Small reads; a failure leaves the lines out.
  useEffect(() => {
    let isCurrent = true;
    setUnshared([]);
    setUnstarted([]);
    if (!client) return undefined;
    const check = async () => {
      const settings = await client.serverSettings();
      if (isCurrent) setUnstarted([...(nfsState(settings) === 'pending' ? ['nfs'] : []), ...(smbRestartPending(settings) ? ['smb'] : [])]);
      const none = async (isOn, list) => Boolean(isOn) && (await list()).totalCount === 0;
      const [nfs, smb] = await Promise.all([
        none(settings?.Nfs?.Enabled, () => client.listNfsExports({ maxResults: 1 })),
        none(settings?.Smb?.Enabled, () => client.listSmbShares({ pageSize: 1 })),
      ]);
      if (isCurrent) setUnshared([...(nfs ? ['nfs'] : []), ...(smb ? ['smb'] : [])]);
    };
    check().catch(() => {});
    return () => {
      isCurrent = false;
    };
  }, [client]);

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
  if (unstarted.includes('nfs')) attention.push({ key: 'nfs-unstarted', message: t('exports.nfsRestartPending'), to: NFS_SETTINGS_PATH, linkLabel: t('exports.openSettings') });
  if (unstarted.includes('smb')) attention.push({ key: 'smb-unstarted', message: t('shares.smbRestartPending'), to: SMB_SETTINGS_PATH, linkLabel: t('shares.openSettings') });
  if (unshared.includes('nfs')) attention.push({ key: 'nfs-unshared', message: t('home.attentionNfsUnshared'), to: '/files/exports?add=', linkLabel: t('exports.add') });
  if (unshared.includes('smb')) attention.push({ key: 'smb-unshared', message: t('home.attentionSmbUnshared'), to: '/files/shares?add=', linkLabel: t('shares.add') });
  if (renames && (renamesDismissedAt === null || renames.count > renamesDismissedAt)) {
    attention.push({
      key: 'key-renames',
      message:
        renames.containers === null
          ? t('keyRenames.homeLineKeys', { count: renames.count })
          : t('keyRenames.homeLine', {
              count: renames.count,
              containers: t('keyRenames.homeContainers', { count: renames.containers }),
            }),
      to: keyRenamesPath(),
      linkLabel: t('keyRenames.review'),
      onDismiss: () => {
        dismissKeyRenames(endpoint, renames.count);
        setRenamesDismissedAt(renames.count);
        focusAttention();
      },
      dismissLabel: t('keyRenames.dismissLabel'),
    });
  }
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
        <Card title={t('home.attention')} titleId="home-attention">
          {attention.length === 0 ? (
            <p className="muted card-padded">{t('home.attentionNone')}</p>
          ) : (
            <ul className="attention-list">
              {attention.map((item) => (
                <li key={item.key}>
                  <AlertIcon size={16} />
                  <span>{item.message}</span>
                  <Link to={item.to}>{item.linkLabel ?? t('common.view')}</Link>
                  {item.onDismiss ? (
                    <button type="button" className="link-button" onClick={item.onDismiss} aria-label={item.dismissLabel}>
                      {t('keyRenames.dismiss')}
                    </button>
                  ) : null}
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
