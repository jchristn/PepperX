/**
 * Capacity (W16.6). Two views of one question, "how much is stored":
 *
 * - the node, for system administrators: the copied PepperX `CapacityView` through the node routes Warden forwards to
 *   them unchanged (`/v1.0/admin/stats`, `/admin/memory`, `/admin/memory/top-keys`, `/admin/rehydrate`); it names
 *   containers by their backend (`wx-...`) names, because the node knows no tenant;
 * - the tenant, for everyone who can read containers: what Warden can count for the active tenant through the data
 *   plane, its containers and each one's objects (`WardenDataClient.tenantStatistics`). The node reports no byte
 *   figures per tenant, so storage shows `-`, as on the Containers cards.
 *
 * A system administrator with a tenant chosen can switch between the two.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import DataTable from '@components/DataTable.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import { useApp } from '@context/AppContext.jsx';
import useAsync from '@hooks/useAsync.js';
import useFormatters from '@hooks/useFormatters.js';
import CapacityView from '@views/CapacityView.jsx';
import { isGlobalAdmin } from '../../auth/access.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { DataPlaneProvider } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';
import { ChooseTenantState } from '../../components/UnavailableState.jsx';
import { STATS_CONTAINER_LIMIT } from '../../api/dataPlaneClient.js';

/** What the page shows where Warden has no per-tenant figure. */
export const NO_FIGURE = '-';

/** The node's capacity, with a note that the figures are the whole node's. */
export function NodeCapacity() {
  const { t } = useTranslation();
  return (
    <>
      <NodeScopeNote>{t('warden.capacity.nodeNote')}</NodeScopeNote>
      <CapacityView />
    </>
  );
}

/** The active tenant's containers and objects, counted through the data plane. */
export function TenantCapacityView() {
  const { t } = useTranslation();
  const { client } = useApp();
  const { tenantName, tenantId } = useAuth();
  const formatters = useFormatters();
  const result = useAsync(() => client.tenantStatistics(), [client]);
  const stats = result.data;
  const rows = [...(stats?.Containers ?? [])].sort((a, b) => (b.ObjectCount ?? -1) - (a.ObjectCount ?? -1) || String(a.Name).localeCompare(String(b.Name)));
  const count = (value) => (value === null || value === undefined ? NO_FIGURE : formatters.number(value));
  // A node with versioning (S3_VERSIONING_PLAN.md D8) reports each container's noncurrent versions and delete markers.
  const versioning = rows.some((row) => row.VersioningState !== undefined);
  const versionColumns = [
    { key: 'NoncurrentVersionCount', label: t('versioning.noncurrentVersions'), align: 'right', render: (item) => count(item.NoncurrentVersionCount) },
    {
      key: 'NoncurrentBytes',
      label: t('versioning.noncurrentBytes'),
      align: 'right',
      render: (item) => (item.NoncurrentBytes === null || item.NoncurrentBytes === undefined ? NO_FIGURE : formatters.bytes(item.NoncurrentBytes)),
    },
    { key: 'DeleteMarkerCount', label: t('versioning.deleteMarkers'), align: 'right', render: (item) => count(item.DeleteMarkerCount) },
  ];

  return (
    <div className="page">
      <PageHeader
        title={t('capacity.title')}
        subtitle={t('warden.capacity.tenantSubtitle', { tenant: tenantName || tenantId || t('warden.common.unknown') })}
        actions={
          <button type="button" className="button-secondary" onClick={() => void result.run().catch(() => {})} disabled={result.loading}>
            <RefreshIcon size={16} />
            {t('common.refresh')}
          </button>
        }
      />

      <ErrorBanner error={result.error} onRetry={() => void result.run().catch(() => {})} />

      <div className="metric-grid">
        <Metric label={t('home.containers')} value={stats ? count(stats.ContainerCount) : NO_FIGURE} />
        <Metric
          label={t('home.objects')}
          value={stats ? count(stats.ObjectCount) : NO_FIGURE}
          note={stats && stats.ObjectCount === null ? t('warden.capacity.objectsIncomplete', { count: STATS_CONTAINER_LIMIT }) : null}
        />
        <Metric label={t('capacity.storageUsed')} value={NO_FIGURE} note={t('warden.capacity.noTenantBytes')} />
        <Metric label={t('capacity.storageFree')} value={NO_FIGURE} note={t('warden.capacity.noTenantBytes')} />
      </div>

      <Card title={t('capacity.byContainer')} help={t('warden.capacity.byContainerHelp')}>
        <DataTable
          columns={[
            { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name}</strong> },
            { key: 'ObjectCount', label: t('containers.objects'), align: 'right', render: (item) => count(item.ObjectCount) },
            { key: 'TotalBytes', label: t('containers.size'), align: 'right', render: () => NO_FIGURE },
            ...(versioning ? versionColumns : []),
          ]}
          items={rows}
          loading={result.loading && !stats}
          emptyMessage={t('containers.empty')}
          rowId={(item) => item.Name}
        />
        {stats && stats.ContainerCount > rows.length ? (
          <p className="field-hint card-padded">{t('warden.capacity.containersLimited', { shown: rows.length, total: stats.ContainerCount })}</p>
        ) : null}
      </Card>
    </div>
  );
}

export default function CapacityPage() {
  const { t } = useTranslation();
  const { whoami, tenantId } = useAuth();
  const systemAdmin = isGlobalAdmin(whoami);
  const [view, setView] = useState('node');

  if (!systemAdmin) {
    if (!tenantId) {
      return (
        <div className="page">
          <ChooseTenantState />
        </div>
      );
    }
    return (
      <DataPlaneProvider key={tenantId}>
        <TenantCapacityView />
      </DataPlaneProvider>
    );
  }

  const shown = view === 'tenant' && tenantId ? 'tenant' : 'node';
  return (
    <div className="page">
      <div className="tabs warden-capacity-tabs" role="tablist" aria-label={t('capacity.title')}>
        {['node', 'tenant'].map((key) => (
          <button
            key={key}
            type="button"
            role="tab"
            aria-selected={shown === key}
            className={`tab${shown === key ? ' is-active' : ''}`}
            disabled={key === 'tenant' && !tenantId}
            title={key === 'tenant' && !tenantId ? t('warden.states.chooseTenantMessage') : undefined}
            onClick={() => setView(key)}
          >
            {t(`warden.capacity.views.${key}`)}
          </button>
        ))}
      </div>
      {shown === 'tenant' ? (
        <DataPlaneProvider key={`tenant-${tenantId}`}>
          <TenantCapacityView />
        </DataPlaneProvider>
      ) : (
        <DataPlaneProvider key={`node-${tenantId || ''}`} nodeScope>
          <NodeCapacity />
        </DataPlaneProvider>
      )}
    </div>
  );
}
