/**
 * Active connections on the stateful protocols: connections per protocol over time (last reading),
 * opened and closed per bucket, a live table per protocol and node, WebSocket subscriptions, and RESP
 * clients by library name (extra E7).
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { PROTOCOLS, styleForSeries } from '@utils/analytics.js';
import {
  KpiRow,
  PanelGrid,
  gaugeSeries,
  gaugeTimes,
  gaugeValues,
  noReadings,
  sentence,
  timeTable,
  useGauges,
  useLive,
  useProtocolLabel,
  useSelectBucket,
  useWindowText,
  chosenProtocols,
  useGaugeNote,
} from './panelKit.jsx';

export default function ConnectionsPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, mode, params } = useAnalytics();
  // Connection gauges carry a protocol dimension, so this panel narrows them to the chosen protocols
  // itself (the gauges route takes no protocol filter); the live table follows protocol and node.
  const protocols = chosenProtocols(params);
  const keepProtocol = (protocol) => !protocols || protocols.includes(protocol);
  const protocolLabel = useProtocolLabel();

  const connections = useGauges(['Connections', 'ConnectionsPeak'], { groupBy: 'protocol' });
  const churn = useGauges(['ConnectionsOpened', 'ConnectionsClosed'], protocols ? { groupBy: 'protocol' } : {});
  const connectionsNote = useGaugeNote(['Connections', 'ConnectionsPeak'], { protocol: true });
  const churnNote = useGaugeNote(['ConnectionsOpened', 'ConnectionsClosed'], { protocol: true });
  const live = useLive();

  const times = gaugeTimes(connections.data);
  const select = useSelectBucket(times);
  const lines = gaugeSeries(connections.data, 'Connections')
    .filter((item) => keepProtocol(item.Dimension))
    .sort((a, b) => PROTOCOLS.indexOf(a.Dimension) - PROTOCOLS.indexOf(b.Dimension))
    .map((item, index) => ({
      key: item.Dimension ?? 'all',
      label: protocolLabel(item.Dimension),
      ...styleForSeries(item.Dimension, index),
      values: gaugeValues(item),
    }));
  const churnTimes = gaugeTimes(churn.data);
  // Bucket totals over the kept protocols (or the ungrouped series when no protocol is chosen).
  const churnValues = (metric) => {
    const kept = gaugeSeries(churn.data, metric).filter((item) => !protocols || keepProtocol(item.Dimension));
    return churnTimes.map((_, index) => {
      const values = kept.map((item) => gaugeValues(item, { counter: true })[index]).filter((value) => value !== null && value !== undefined);
      return values.length ? values.reduce((sum, value) => sum + value, 0) : null;
    });
  };
  const churnSeries = [
    { key: 'opened', label: t('analytics.metrics.opened'), color: 'var(--color-chart-2)', values: churnValues('ConnectionsOpened') },
    { key: 'closed', label: t('analytics.metrics.closed'), color: 'var(--color-chart-6)', values: churnValues('ConnectionsClosed') },
  ];
  const windowText = useWindowText(connections.data);
  const liveRows = (live.data?.Connections ?? []).filter((row) => keepProtocol(row.Protocol) && (!params.node || row.NodeId === params.node));
  const current = liveRows.reduce((sum, row) => sum + row.Current, 0);
  const peak = gaugeSeries(connections.data, 'ConnectionsPeak').filter((item) => keepProtocol(item.Dimension)).reduce(
    (best, item) => Math.max(best, ...item.Points.map((point) => (point.SampleCount ? point.Max ?? point.Last ?? 0 : 0))),
    0,
  );

  const summary = sentence(t('analytics.charts.connections'), windowText, [
    t('analytics.aria.connectionsNow', { count: current, formatted: formatters.number(current) }),
    lines.length ? lines.map((line) => `${line.label} ${formatters.number(line.values.filter((value) => value !== null).pop() ?? 0)}`).join(', ') : null,
  ]);

  return (
    <>
      <KpiRow
        items={[
          { key: 'current', label: t('analytics.metrics.connectionsNow'), value: formatters.number(live.data ? current : null) },
          { key: 'peak', label: t('analytics.metrics.connectionsPeak'), value: formatters.number(connections.data ? peak : null) },
          { key: 'subs', label: t('analytics.metrics.subscriptions'), value: formatters.number(live.data?.WebsocketSubscriptions) },
          { key: 'clients', label: t('analytics.metrics.respClients'), value: formatters.number(live.data ? (live.data.RespClients ?? []).length : null) },
        ]}
      />

      <ChartFrame
        title={t('analytics.charts.connections')}
        help={t('analytics.charts.connectionsHelp')}
        legend={lines.map((line) => ({ key: line.key, label: line.label, color: line.color, dash: line.dash }))}
        summary={summary}
        state={frameState(connections, catalog, noReadings)}
        note={connectionsNote}
        table={timeTable(times, lines, formatters.number, t, formatters)}
      >
        <MultiLineChart times={times} series={lines} formatValue={formatters.count} onSelect={select} ariaLabel={t('analytics.charts.connections')} />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.connectionChurn')}
        legend={churnSeries.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        state={frameState(churn, catalog, noReadings)}
        note={churnNote}
        summary={sentence(t('analytics.charts.connectionChurn'), windowText, churnSeries.map((item) => `${item.label} ${formatters.count(item.values.reduce((sum, value) => sum + (value ?? 0), 0))}`))}
        table={timeTable(churnTimes, churnSeries, (value) => formatters.number(Math.round(value)), t, formatters)}
      >
        <StackedBarChart times={churnTimes} series={churnSeries} formatValue={(value) => formatters.count(Math.round(value))} ariaLabel={t('analytics.charts.connectionChurn')} height={400} />
      </ChartFrame>

      <PanelGrid>
        <ChartFrame title={t('analytics.charts.liveConnections')} help={t('analytics.charts.liveHelp')} state={frameState(live, catalog, (data) => !data.Connections?.length)}>
          <DataTable
            columns={[
              { key: 'Protocol', label: t('analytics.columns.protocol'), render: (row) => protocolLabel(row.Protocol) },
              ...(mode === 'Durable' ? [{ key: 'NodeId', label: t('analytics.columns.node'), render: (row) => <CopyableId value={row.NodeId} /> }] : []),
              { key: 'Current', label: t('analytics.columns.current'), align: 'right', render: (row) => formatters.number(row.Current) },
              { key: 'PeakLastHour', label: t('analytics.columns.peakLastHour'), align: 'right', render: (row) => formatters.number(row.PeakLastHour) },
            ]}
            items={liveRows}
            rowId={(row) => `${row.NodeId}|${row.Protocol}`}
            attached
          />
        </ChartFrame>
        <ChartFrame title={t('analytics.charts.respClients')} help={t('analytics.charts.respClientsHelp')} state={frameState(live, catalog, (data) => !data.RespClients?.length)}>
          <DataTable
            columns={[
              { key: 'Client', label: t('analytics.columns.client'), render: (row) => <span className="mono">{row.Client}</span> },
              { key: 'Connections', label: t('analytics.columns.connections'), align: 'right', render: (row) => formatters.number(row.Connections) },
              { key: 'CommandsPerSecond', label: t('analytics.columns.commandsPerSecond'), unit: 'perSecond', align: 'right', render: (row) => formatters.rate(row.CommandsPerSecond) },
            ]}
            items={live.data?.RespClients ?? []}
            rowId={(row) => row.Client}
            attached
          />
        </ChartFrame>
      </PanelGrid>
    </>
  );
}
