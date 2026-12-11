/**
 * Hot spots: top containers by requests, bytes, or errors (extra E2), top keys by traffic (E3, when
 * `CaptureKeys` is on; otherwise an explanation with a link to Settings), slow requests (E6), and
 * clients (E7). A container row sets the container filter.
 */

import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { Badge, StatusBadge } from '@components/Badges.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import KeyLabel from '@components/analytics/KeyLabel.jsx';
import { frameState, useAnalytics, useAnalyticsData } from '@components/analytics/AnalyticsContext.jsx';
import { PanelGrid, Toggle, useBreakdown, useNotPerContainer, useProtocolLabel } from './panelKit.jsx';

const STATUS_TONE = { Success: 'success', ClientError: 'warning', ServerError: 'danger' };

export default function HotspotsPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, query, setFilter, mode } = useAnalytics();
  const protocolLabel = useProtocolLabel();
  const [orderBy, setOrderBy] = useState('count');

  const containers = useBreakdown({ groupBy: 'container', orderBy, limit: 20 });
  const clients = useBreakdown({ groupBy: 'client', limit: 20 });
  const clientsScope = useNotPerContainer(clients);
  // Both routes take the window and the protocol, operation, container, and node filters
  // (contract clarification 2), like every other request on the page.
  const topKeysQuery = query({ limit: 20 });
  const topKeys = useAnalyticsData((client) => client.analyticsTopKeys(topKeysQuery), ['topKeys', topKeysQuery]);
  const slowQuery = query({ limit: 50 });
  const slow = useAnalyticsData((client) => client.analyticsSlowRequests(slowQuery), ['slow', slowQuery]);

  const containerRows = containers.data?.Rows ?? [];
  const clientRows = clients.data?.Rows ?? [];
  const clientTotal = clientRows.reduce((sum, row) => sum + row.Count, 0);

  return (
    <>
      <ChartFrame
        title={t('analytics.charts.topContainers')}
        help={t('analytics.charts.rowSetsContainer')}
        state={frameState(containers, catalog, (data) => !data.Rows?.length)}
        actions={
          <Toggle
            label={t('analytics.charts.orderBy')}
            value={orderBy}
            onChange={setOrderBy}
            options={[
              { value: 'count', label: t('analytics.metrics.requests') },
              { value: 'bytes', label: t('analytics.metrics.bytes') },
              { value: 'errors', label: t('analytics.metrics.errors') },
            ]}
          />
        }
      >
        <DataTable
          columns={[
            { key: 'ContainerName', label: t('analytics.columns.container'), render: (row) => row.ContainerName },
            { key: 'Count', label: t('analytics.columns.requests'), align: 'right', render: (row) => formatters.number(row.Count) },
            { key: 'SharePercent', label: t('analytics.columns.share'), unit: 'percent', align: 'right', render: (row) => formatters.percentOne(row.SharePercent, { percent: true }) },
            { key: 'bytes', label: t('analytics.columns.totalBytes'), unit: 'bytes', value: (row) => row.BytesIn + row.BytesOut, align: 'right', render: (row) => formatters.bytes(row.BytesIn + row.BytesOut) },
            { key: 'errors', label: t('analytics.metrics.errors'), value: (row) => row.ClientErrorCount + row.ServerErrorCount, align: 'right', render: (row) => formatters.number(row.ClientErrorCount + row.ServerErrorCount) },
            { key: 'ErrorRate', label: t('analytics.columns.errorRate'), unit: 'ratio', align: 'right', render: (row) => formatters.percentOne(row.ErrorRate) },
            { key: 'p99', label: t('analytics.metrics.p99'), align: 'right', render: (row) => formatters.latency(row.Total?.P99Ms) },
          ]}
          items={containerRows}
          rowId={(row) => row.ContainerName}
          onRowClick={(row) => (row.ContainerName && row.ContainerName !== '(other)' ? setFilter('container', row.ContainerName) : null)}
          attached
        />
      </ChartFrame>

      <PanelGrid>
        <ChartFrame
          title={t('analytics.charts.topKeys')}
          help={topKeys.data?.Applicable ? t('analytics.charts.topKeysHelp', { rate: formatters.number(topKeys.data.SampleRate) }) : null}
          state={frameState(topKeys, catalog, (data) => data.Applicable !== false && !data.Keys?.length)}
        >
          {topKeys.data?.Applicable === false ? (
            <EmptyState
              title={t('analytics.empty.keysOffTitle')}
              message={t('analytics.empty.keysOff')}
              action={<Link className="link-text" to="/node/settings#analytics-settings">{t('analytics.empty.openSettings')}</Link>}
            />
          ) : (
            <DataTable
              columns={[
                { key: 'ContainerName', label: t('analytics.columns.container'), render: (row) => row.ContainerName },
                { key: 'Key', label: t('analytics.columns.key'), render: (row) => <KeyLabel value={row.Key} base64={row.KeyBase64} /> },
                { key: 'EstimatedCount', label: t('analytics.columns.estimated'), align: 'right', render: (row) => formatters.number(row.EstimatedCount) },
                { key: 'ErrorBound', label: t('analytics.columns.errorBound'), align: 'right', render: (row) => `±${formatters.number(row.ErrorBound)}` },
              ]}
              items={topKeys.data?.Keys ?? []}
              rowId={(row) => `${row.ContainerName}|${row.Key ?? row.KeyBase64}`}
              attached
            />
          )}
        </ChartFrame>

        <ChartFrame title={t('analytics.charts.clients')} help={t('analytics.charts.clientsHelp')} state={frameState(clients, catalog, (data) => !data.Rows?.length)} {...clientsScope}>
          <DataTable
            columns={[
              { key: 'Value', label: t('analytics.columns.client'), render: (row) => <span className="mono">{row.Value}</span> },
              { key: 'Count', label: t('analytics.columns.requests'), align: 'right', render: (row) => formatters.number(row.Count) },
              { key: 'share', label: t('analytics.columns.share'), unit: 'ratio', value: (row) => (clientTotal ? row.Count / clientTotal : 0), align: 'right', render: (row) => formatters.percentOne(clientTotal ? row.Count / clientTotal : 0) },
            ]}
            items={clientRows}
            rowId={(row) => row.Value}
            attached
          />
        </ChartFrame>
      </PanelGrid>

      <ChartFrame
        title={t('analytics.charts.slowRequests')}
        help={t('analytics.charts.slowRequestsHelp', { threshold: formatters.latency(catalog?.Settings?.SlowRequestThresholdMs ?? 100) })}
        state={frameState(slow, catalog, (data) => !data.Entries?.length)}
        emptyMessage={t('analytics.empty.noSlow')}
      >
        <DataTable
          columns={[
            { key: 'CreatedUtc', label: t('analytics.columns.when'), render: (row) => <span title={formatters.dateTime(row.CreatedUtc)}>{formatters.relative(row.CreatedUtc)}</span> },
            { key: 'Protocol', label: t('analytics.columns.protocol'), render: (row) => protocolLabel(row.Protocol) },
            { key: 'Operation', label: t('analytics.columns.api'), render: (row) => <span className="mono">{row.Operation}</span> },
            { key: 'ContainerName', label: t('analytics.columns.container'), render: (row) => row.ContainerName ?? '\u2014' },
            { key: 'Key', label: t('analytics.columns.key'), render: (row) => <KeyLabel value={row.Key} base64={row.KeyBase64} /> },
            {
              key: 'Status',
              label: t('analytics.columns.status'),
              render: (row) => (/^\d{3}$/.test(String(row.StatusCode)) && row.Protocol !== 'Resp' ? <StatusBadge status={row.StatusCode} /> : <Badge tone={STATUS_TONE[row.StatusClass] ?? 'neutral'}>{t(`analytics.statusClass.${row.StatusClass}`, { defaultValue: row.StatusClass })}</Badge>),
            },
            { key: 'TtfbMs', label: t('analytics.metrics.ttfbShort'), unit: 'ms', align: 'right', render: (row) => formatters.latency(row.TtfbMs) },
            { key: 'TotalMs', label: t('analytics.metrics.totalShort'), unit: 'ms', align: 'right', render: (row) => formatters.latency(row.TotalMs) },
            { key: 'BytesIn', label: t('analytics.metrics.bytesIn'), unit: 'bytes', align: 'right', render: (row) => formatters.bytes(row.BytesIn) },
            { key: 'BytesOut', label: t('analytics.metrics.bytesOut'), unit: 'bytes', align: 'right', render: (row) => formatters.bytes(row.BytesOut) },
            ...(mode === 'Durable' ? [{ key: 'NodeId', label: t('analytics.columns.node'), render: (row) => <CopyableId value={row.NodeId} /> }] : []),
            { key: 'Client', label: t('analytics.columns.client'), render: (row) => row.Client ?? '\u2014' },
          ]}
          items={slow.data?.Entries ?? []}
          rowId={(row) => row.Id}
          attached
        />
      </ChartFrame>
    </>
  );
}
