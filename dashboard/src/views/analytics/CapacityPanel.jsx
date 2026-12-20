/**
 * Capacity history. Durable: space used and free over all storage nodes, counted once for the whole cluster;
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

/** Used and free from a `DiskTotalBytes,DiskFreeBytes` gauge response. A bucket without both readings is a gap. */
export function diskValues(data) {
  const total = gaugeValues(gaugeSeries(data, 'DiskTotalBytes')[0]);
  const free = gaugeValues(gaugeSeries(data, 'DiskFreeBytes')[0]);
  const isMissing = (index) => [total[index], free[index]].some((value) => value === null || value === undefined);
  return {
    used: total.map((value, index) => (isMissing(index) ? null : value - free[index])),
    free: total.map((value, index) => (isMissing(index) ? null : free[index])),
  };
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
  const { catalog } = useAnalytics();
  const disk = useGauges(['DiskTotalBytes', 'DiskFreeBytes']);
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

  const { used, free } = diskValues(disk.data);
  const diskSeries = [
    { key: 'used', label: t('analytics.metrics.used'), color: 'var(--color-chart-1)', values: used },
    { key: 'free', label: t('analytics.metrics.free'), color: 'var(--color-chart-2)', values: free },
  ];
  const diskTitle = t('analytics.charts.disk');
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
        help={t('analytics.charts.diskHelp')}
        legend={diskSeries.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
        state={frameState(disk, catalog, noReadings)}
        summary={sentence(diskTitle, windowText, diskSeries.map((item) => `${item.label} ${formatters.bytes(lastOf(item.values))}`))}
        table={timeTable(times, diskSeries, formatters.bytes, t, formatters)}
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
