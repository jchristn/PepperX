/**
 * Keyspace activity (extra E5). Memory: hit ratio, hits and misses, evictions, expired keys and
 * fields, and OOM refusals per bucket. Durable: the per-container cache hit ratio (strings only, D21),
 * expiry sweeper deletions, and expirations found on read.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import StackedBarChart from '@components/analytics/StackedBarChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { styleForSeries } from '@utils/analytics.js';
import {
  KpiRow,
  gaugeSeries,
  gaugeTimes,
  gaugeValues,
  noReadings,
  sentence,
  timeTable,
  useGauges,
  useSelectBucket,
  useWindowText,
  useGaugeNote,
} from './panelKit.jsx';

const total = (values) => values.reduce((sum, value) => sum + (value ?? 0), 0);
const ratio = (hits, misses) => hits.map((value, index) => (value === null || misses[index] === null || value + misses[index] === 0 ? null : value / (value + misses[index])));

export default function KeyspacePanel() {
  const { mode } = useAnalytics();
  return mode === 'Memory' ? <MemoryKeyspace /> : <DurableKeyspace />;
}

function CounterBars({ result, metrics, title, windowText }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog } = useAnalytics();
  const note = useGaugeNote(metrics.map(([metric]) => metric));
  const times = gaugeTimes(result.data);
  const series = metrics.map(([metric, key], index) => ({
    key,
    label: t(`analytics.metrics.${key}`),
    color: styleForSeries(key, index + 1).color,
    values: gaugeValues(gaugeSeries(result.data, metric)[0], { counter: true }),
  }));
  return (
    <ChartFrame
      title={title}
      legend={series.map((item) => ({ key: item.key, label: item.label, color: item.color, area: true }))}
      state={frameState(result, catalog, noReadings)}
      note={note}
      summary={sentence(title, windowText, series.map((item) => `${item.label} ${formatters.count(Math.round(total(item.values)))}`))}
      table={timeTable(times, series, (value) => formatters.number(Math.round(value)), t, formatters)}
    >
      <StackedBarChart times={times} series={series} formatValue={(value) => formatters.count(Math.round(value))} ariaLabel={title} height={200} />
    </ChartFrame>
  );
}

function MemoryKeyspace() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog } = useAnalytics();
  const lookups = useGauges(['KeyspaceHits', 'KeyspaceMisses']);
  const removals = useGauges(['EvictedKeys', 'ExpiredKeys', 'ExpiredFields', 'OomRejections']);
  const windowText = useWindowText(lookups.data);
  const lookupsNote = useGaugeNote(['KeyspaceHits', 'KeyspaceMisses']);
  const times = gaugeTimes(lookups.data);
  const select = useSelectBucket(times);
  const hits = gaugeValues(gaugeSeries(lookups.data, 'KeyspaceHits')[0], { counter: true });
  const misses = gaugeValues(gaugeSeries(lookups.data, 'KeyspaceMisses')[0], { counter: true });
  const hitLine = [{ key: 'ratio', label: t('analytics.metrics.hitRatio'), color: 'var(--color-chart-2)', values: ratio(hits, misses) }];
  const hitTotal = total(hits);
  const missTotal = total(misses);
  const evicted = total(gaugeValues(gaugeSeries(removals.data, 'EvictedKeys')[0], { counter: true }));
  const oom = total(gaugeValues(gaugeSeries(removals.data, 'OomRejections')[0], { counter: true }));

  return (
    <>
      <KpiRow
        items={[
          { key: 'ratio', label: t('analytics.metrics.hitRatio'), value: formatters.percentOne(hitTotal + missTotal ? hitTotal / (hitTotal + missTotal) : null) },
          { key: 'hits', label: t('analytics.metrics.hits'), value: formatters.count(lookups.data ? Math.round(hitTotal) : null) },
          { key: 'evicted', label: t('analytics.metrics.evicted'), value: formatters.count(removals.data ? Math.round(evicted) : null) },
          { key: 'oom', label: t('analytics.metrics.oom'), value: formatters.count(removals.data ? Math.round(oom) : null), tone: oom > 0 ? 'danger' : null },
        ]}
      />
      <ChartFrame
        title={t('analytics.charts.hitRatio')}
        state={frameState(lookups, catalog, noReadings)}
        note={lookupsNote}
        summary={sentence(t('analytics.charts.hitRatio'), windowText, [formatters.percentOne(hitTotal + missTotal ? hitTotal / (hitTotal + missTotal) : 0)])}
        table={timeTable(times, hitLine, (value) => formatters.percentOne(value), t, formatters, 'ratio')}
      >
        <MultiLineChart times={times} series={hitLine} formatValue={(value) => formatters.percent(value, 0)} onSelect={select} ariaLabel={t('analytics.charts.hitRatio')} height={200} />
      </ChartFrame>
      <CounterBars result={lookups} metrics={[['KeyspaceHits', 'hits'], ['KeyspaceMisses', 'misses']]} title={t('analytics.charts.lookups')} windowText={windowText} />
      <CounterBars
        result={removals}
        metrics={[['EvictedKeys', 'evicted'], ['ExpiredKeys', 'expiredKeys'], ['ExpiredFields', 'expiredFields'], ['OomRejections', 'oom']]}
        title={t('analytics.charts.removals')}
        windowText={windowText}
      />
    </>
  );
}

function DurableKeyspace() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, setFilter } = useAnalytics();
  const cache = useGauges(['CacheHits', 'CacheMisses'], { groupBy: 'container', top: 8 });
  const expiry = useGauges(['ExpirySwept', 'ExpiredOnRead']);
  const windowText = useWindowText(cache.data);
  const cacheNote = useGaugeNote(['CacheHits', 'CacheMisses']);
  const times = gaugeTimes(cache.data);
  const select = useSelectBucket(times);
  const containers = gaugeSeries(cache.data, 'CacheHits').map((item, index) => {
    const missSeries = gaugeSeries(cache.data, 'CacheMisses').find((entry) => entry.Dimension === item.Dimension);
    const hits = gaugeValues(item, { counter: true });
    const misses = gaugeValues(missSeries, { counter: true });
    return {
      key: item.Dimension ?? `c${index}`,
      label: item.Dimension ?? '\u2014',
      ...styleForSeries(item.Dimension, index),
      values: ratio(hits, misses),
      hits: total(hits),
      misses: total(misses),
    };
  });
  const allHits = containers.reduce((sum, item) => sum + item.hits, 0);
  const allMisses = containers.reduce((sum, item) => sum + item.misses, 0);

  return (
    <>
      <KpiRow
        items={[
          { key: 'ratio', label: t('analytics.metrics.cacheHitRatio'), value: formatters.percentOne(allHits + allMisses ? allHits / (allHits + allMisses) : null) },
          { key: 'hits', label: t('analytics.metrics.hits'), value: formatters.count(cache.data ? Math.round(allHits) : null) },
          { key: 'misses', label: t('analytics.metrics.misses'), value: formatters.count(cache.data ? Math.round(allMisses) : null) },
          { key: 'swept', label: t('analytics.metrics.expirySwept'), value: formatters.count(expiry.data ? Math.round(total(gaugeValues(gaugeSeries(expiry.data, 'ExpirySwept')[0], { counter: true }))) : null) },
        ]}
      />
      <ChartFrame
        title={t('analytics.charts.cacheHitRatio')}
        help={t('analytics.charts.cacheHitRatioHelp')}
        legend={containers.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash }))}
        state={frameState(cache, catalog, noReadings)}
        note={cacheNote}
        summary={sentence(t('analytics.charts.cacheHitRatio'), windowText, containers.slice(0, 3).map((item) => `${item.label} ${formatters.percentOne(item.hits + item.misses ? item.hits / (item.hits + item.misses) : 0)}`))}
        table={timeTable(times, containers, (value) => formatters.percentOne(value), t, formatters, 'ratio')}
      >
        <MultiLineChart times={times} series={containers} formatValue={(value) => formatters.percent(value, 0)} onSelect={select} ariaLabel={t('analytics.charts.cacheHitRatio')} />
      </ChartFrame>
      <ChartFrame title={t('analytics.charts.cacheByContainer')} help={t('analytics.charts.rowSetsContainer')} state={frameState(cache, catalog, noReadings)} note={cacheNote}>
        <DataTable
          columns={[
            { key: 'label', label: t('analytics.columns.container'), render: (row) => row.label },
            { key: 'hits', label: t('analytics.metrics.hits'), align: 'right', render: (row) => formatters.number(Math.round(row.hits)) },
            { key: 'misses', label: t('analytics.metrics.misses'), align: 'right', render: (row) => formatters.number(Math.round(row.misses)) },
            { key: 'ratio', label: t('analytics.metrics.hitRatio'), unit: 'ratio', value: (row) => (row.hits + row.misses ? row.hits / (row.hits + row.misses) : null), align: 'right', render: (row) => formatters.percentOne(row.hits + row.misses ? row.hits / (row.hits + row.misses) : null) },
          ]}
          items={containers}
          rowId={(row) => row.key}
          onRowClick={(row) => (row.label !== '(other)' ? setFilter('container', row.label) : null)}
          attached
        />
      </ChartFrame>
      <CounterBars result={expiry} metrics={[['ExpirySwept', 'expirySwept'], ['ExpiredOnRead', 'expiredOnRead']]} title={t('analytics.charts.expiry')} windowText={windowText} />
    </>
  );
}
