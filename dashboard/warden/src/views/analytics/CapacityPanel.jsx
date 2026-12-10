/**
 * Capacity history. Durable: disk used and free for one node or, under "All nodes", the sum over every
 * node (owner decision; two nodes may share a volume, which the help text says), with a node selector
 * that writes the same `node` URL parameter as the toolbar's Node filter, so the two never disagree;
 * database size, logical bytes by container, and the projected
 * full date (extra E8). Memory: used memory against the limit (a reference line) and RSS, bytes by
 * container, and the analytics store's own size, which never counts against `MaxMemoryBytes`.
 * The Capacity page keeps the present and its actions; this tab links there.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import StackedAreaChart from '@components/analytics/StackedAreaChart.jsx';
import { frameState, useAnalytics, useAnalyticsData } from '@components/analytics/AnalyticsContext.jsx';
import { styleForSeries } from '@utils/analytics.js';
import { nodeOptions } from '@components/analytics/AnalyticsToolbar.jsx';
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
  useSelectBucket,
  useWindowText,
  useGaugeNote,
} from './panelKit.jsx';

/**
 * Per-bucket sum over node series, for "All nodes". A node without a reading in a bucket (for example a
 * node that is not live) adds nothing; a bucket is a gap only when no node has a reading.
 */
export function sumByBucket(valueLists) {
  const length = Math.max(0, ...valueLists.map((values) => values.length));
  return Array.from({ length }, (_, index) => {
    const present = valueLists.map((values) => values[index]).filter((value) => value !== null && value !== undefined);
    return present.length ? present.reduce((sum, value) => sum + value, 0) : null;
  });
}

/** Used and free per node from a `DiskTotalBytes,DiskFreeBytes` gauge response grouped by node. */
export function diskByNode(data) {
  return gaugeSeries(data, 'DiskTotalBytes').map((total) => {
    const id = total.NodeId ?? total.Dimension ?? '';
    const free = gaugeSeries(data, 'DiskFreeBytes').find((item) => (item.NodeId ?? item.Dimension) === id);
    const totalValues = gaugeValues(total);
    const freeValues = gaugeValues(free);
    return {
      node: id,
      used: totalValues.map((value, index) => (value === null || freeValues[index] === null || freeValues[index] === undefined ? null : value - freeValues[index])),
      free: freeValues,
    };
  });
}

export default function CapacityPanel() {
  const { mode } = useAnalytics();
  return mode === 'Memory' ? <MemoryCapacity /> : <DurableCapacity />;
}

function ProjectionTile(projection, t, formatters) {
  return {
    key: 'projection',
    label: t('analytics.metrics.projectedFull'),
    value: projection?.ProjectedFullUtc ? formatters.date(projection.ProjectedFullUtc) : t('analytics.metrics.notProjected'),
    note: projection?.GrowthBytesPerDay ? t('analytics.metrics.growthPerDay', { value: formatters.bytes(projection.GrowthBytesPerDay) }) : null,
  };
}

function ByContainer({ result, windowText, note = null }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog } = useAnalytics();
  const times = gaugeTimes(result.data);
  const series = gaugeSeries(result.data, 'ContainerBytes').map((item, index) => ({
    key: item.Dimension ?? `c${index}`,
    label: item.Dimension ?? '\u2014',
    ...styleForSeries(item.Dimension, index),
    values: gaugeValues(item),
  }));
  return (
    <ChartFrame
      title={t('analytics.charts.bytesByContainer')}
      help={t('analytics.charts.bytesByContainerHelp')}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
      state={frameState(result, catalog, noReadings)}
      note={note}
      summary={sentence(t('analytics.charts.bytesByContainer'), windowText, series.slice(0, 3).map((item) => `${item.label} ${formatters.bytes(item.values.filter((value) => value !== null).pop() ?? 0)}`))}
      table={timeTable(times, series, formatters.bytes, t, formatters)}
    >
      <StackedAreaChart times={times} series={series} formatValue={formatters.bytes} ariaLabel={t('analytics.charts.bytesByContainer')} />
    </ChartFrame>
  );
}

function DurableCapacity() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, params, setFilter } = useAnalytics();
  // The toolbar's `node` filter and this chart's selector are the same URL parameter.
  const disk = useGauges(['DiskTotalBytes', 'DiskFreeBytes'], { groupBy: 'node' });
  const databaseNote = useGaugeNote(['DatabaseBytes']);
  const containersNote = useGaugeNote(['ContainerBytes']);
  const database = useGauges(['DatabaseBytes']);
  const containers = useGauges(['ContainerBytes'], { groupBy: 'container', top: 8 });
  const live = useLive();
  const windowText = useWindowText(disk.data);
  const times = gaugeTimes(disk.data);
  const select = useSelectBucket(times);
  const capacity = live.data?.Capacity;
  const projection = disk.data?.Projection ?? database.data?.Projection ?? containers.data?.Projection ?? null;

  const options = nodeOptions(catalog, t);
  const selectedNode = params.node || '';
  const nodeName = selectedNode ? options.find((option) => option.value === selectedNode)?.label ?? selectedNode : t('analytics.charts.allNodes');
  const perNode = diskByNode(disk.data).filter((item) => !selectedNode || item.node === selectedNode);
  const diskSeries = [
    { key: 'used', label: t('analytics.metrics.used'), color: 'var(--color-chart-1)', values: sumByBucket(perNode.map((item) => item.used)) },
    { key: 'free', label: t('analytics.metrics.free'), color: 'var(--color-chart-2)', values: sumByBucket(perNode.map((item) => item.free)) },
  ];
  const diskTitle = t('analytics.charts.diskUsedFree', { node: nodeName });
  const lastOf = (values) => values.filter((value) => value !== null).pop() ?? 0;
  const dbTimes = gaugeTimes(database.data);
  const dbSeries = [{ key: 'db', label: t('analytics.metrics.databaseBytes'), color: 'var(--color-chart-3)', values: gaugeValues(gaugeSeries(database.data, 'DatabaseBytes')[0]) }];

  return (
    <>
      <KpiRow
        items={[
          { key: 'disk', label: t('analytics.metrics.diskFree'), value: capacity ? `${formatters.bytes(capacity.DiskFreeBytes)} / ${formatters.bytes(capacity.DiskTotalBytes)}` : '\u2014' },
          { key: 'db', label: t('analytics.metrics.databaseBytes'), value: formatters.bytes(capacity?.DatabaseBytes) },
          { key: 'logical', label: t('analytics.metrics.logicalBytes'), value: formatters.bytes(capacity?.LogicalBytes) },
          ProjectionTile(projection, t, formatters),
        ]}
      />
      <p className="analytics-note">
        {t('analytics.charts.capacityPageNote')} <Link className="link-text" to="/node/capacity">{t('nav.capacity')}</Link>
      </p>

      <ChartFrame
        title={diskTitle}
        exportName="disk"
        help={selectedNode ? t('analytics.charts.diskNodeHelp') : t('analytics.charts.diskAllHelp')}
        legend={diskSeries.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        state={frameState(disk, catalog, noReadings)}
        summary={sentence(diskTitle, windowText, diskSeries.map((item) => `${item.label} ${formatters.bytes(lastOf(item.values))}`))}
        table={timeTable(times, diskSeries, formatters.bytes, t, formatters)}
        actions={
          <label className="analytics-filter" htmlFor="analytics-disk-node">
            <span className="analytics-filter-label" id="analytics-disk-node-label">
              {t('analytics.filters.node')}
            </span>
            <select id="analytics-disk-node" aria-labelledby="analytics-disk-node-label" value={selectedNode} onChange={(event) => setFilter('node', event.target.value)}>
              <option value="">{t('analytics.charts.allNodes')}</option>
              {selectedNode && !options.some((option) => option.value === selectedNode) ? <option value={selectedNode}>{selectedNode}</option> : null}
              {options.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
          </label>
        }
      >
        <StackedAreaChart times={times} series={diskSeries} formatValue={formatters.bytes} onSelect={select} ariaLabel={diskTitle} />
      </ChartFrame>

      <PanelGrid>
        <ChartFrame
          title={t('analytics.metrics.databaseBytes')}
          state={frameState(database, catalog, noReadings)}
          note={databaseNote}
          summary={sentence(t('analytics.metrics.databaseBytes'), windowText, [formatters.bytes(dbSeries[0].values.filter((value) => value !== null).pop() ?? 0)])}
          table={timeTable(dbTimes, dbSeries, formatters.bytes, t, formatters)}
        >
          <MultiLineChart times={dbTimes} series={dbSeries} formatValue={formatters.bytes} ariaLabel={t('analytics.metrics.databaseBytes')} height={400} />
        </ChartFrame>
        <ByContainer result={containers} windowText={windowText} note={containersNote} />
      </PanelGrid>
    </>
  );
}

function MemoryCapacity() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog } = useAnalytics();
  const memory = useGauges(['MemoryUsedBytes', 'MemoryLimitBytes', 'MemoryRssBytes']);
  const containers = useGauges(['ContainerBytes'], { groupBy: 'container', top: 8 });
  const memoryNote = useGaugeNote(['MemoryUsedBytes', 'MemoryLimitBytes', 'MemoryRssBytes']);
  const containersNote = useGaugeNote(['ContainerBytes']);
  const stats = useAnalyticsData((client) => client.memoryStats(), ['memoryStats']);
  const windowText = useWindowText(memory.data);
  const times = gaugeTimes(memory.data);
  const select = useSelectBucket(times);
  const limitValues = gaugeValues(gaugeSeries(memory.data, 'MemoryLimitBytes')[0]);
  const limit = limitValues.filter((value) => value !== null).pop() ?? stats.data?.MaxMemoryBytes ?? null;
  const lines = [
    { key: 'used', label: t('analytics.metrics.memoryUsed'), color: 'var(--color-chart-1)', values: gaugeValues(gaugeSeries(memory.data, 'MemoryUsedBytes')[0]) },
    { key: 'rss', label: t('analytics.metrics.memoryRss'), color: 'var(--color-chart-4)', dash: '6,3', values: gaugeValues(gaugeSeries(memory.data, 'MemoryRssBytes')[0]) },
  ];
  const projection = memory.data?.Projection ?? containers.data?.Projection ?? null;
  const analyticsBytes = stats.data?.AnalyticsBytes ?? catalog?.StoredBytes ?? null;
  const analyticsMax = stats.data?.AnalyticsMaxBytes ?? catalog?.MaxBytes ?? null;

  return (
    <>
      <KpiRow
        items={[
          { key: 'used', label: t('analytics.metrics.memoryUsed'), value: formatters.bytes(lines[0].values.filter((value) => value !== null).pop() ?? stats.data?.UsedMemoryBytes ?? null), note: limit ? t('analytics.metrics.ofLimit', { limit: formatters.bytes(limit) }) : null },
          { key: 'analytics', label: t('analytics.metrics.analyticsStore'), value: formatters.bytes(analyticsBytes), note: analyticsMax ? t('analytics.metrics.ofLimit', { limit: formatters.bytes(analyticsMax) }) : null, title: t('analytics.metrics.analyticsStoreHint') },
          { key: 'history', label: t('analytics.metrics.requestHistoryEntries'), value: formatters.number(stats.data?.RequestHistoryEntries ?? null), title: t('analytics.metrics.analyticsStoreHint') },
          ProjectionTile(projection, t, formatters),
        ]}
      />
      <p className="analytics-note">
        {t('analytics.charts.capacityPageNote')} <Link className="link-text" to="/node/capacity">{t('nav.capacity')}</Link>
      </p>

      <ChartFrame
        title={t('analytics.charts.memoryOverTime')}
        help={t('analytics.charts.memoryOverTimeHelp')}
        legend={[...lines.map((line) => ({ key: line.key, label: line.label, color: line.color, dash: line.dash })), ...(limit ? [{ key: 'limit', label: t('analytics.metrics.memoryLimit'), color: 'var(--color-danger)', dash: '6,4' }] : [])]}
        state={frameState(memory, catalog, noReadings)}
        note={memoryNote}
        summary={sentence(t('analytics.charts.memoryOverTime'), windowText, [
          `${t('analytics.metrics.memoryUsed')} ${formatters.bytes(lines[0].values.filter((value) => value !== null).pop() ?? 0)}`,
          limit ? `${t('analytics.metrics.memoryLimit')} ${formatters.bytes(limit)}` : null,
        ])}
        table={timeTable(times, lines, formatters.bytes, t, formatters)}
      >
        <MultiLineChart
          times={times}
          series={lines}
          formatValue={formatters.bytes}
          reference={limit ? { value: limit, label: t('analytics.metrics.memoryLimit') } : null}
          onSelect={select}
          ariaLabel={t('analytics.charts.memoryOverTime')}
        />
      </ChartFrame>

      <PanelGrid>
        <ChartFrame
          title={t('analytics.charts.disk')}
          notApplicable
          notApplicableMessage={t('analytics.empty.diskMemory')}
        />
        <ByContainer result={containers} windowText={windowText} note={containersNote} />
      </PanelGrid>
    </>
  );
}
