/**
 * Latency: KPI tiles (average, p50, p95, p99, p99.9) for the measure the toolbar selects (time to
 * first byte or total), percentile lines over time, small multiples of p99 per protocol, a sortable
 * table by API whose row click sets the operation filter, and the latency distribution (extra E9).
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import DataTable from '@components/DataTable.jsx';
import ChartFrame from '@components/analytics/ChartFrame.jsx';
import MultiLineChart from '@components/analytics/MultiLineChart.jsx';
import HistogramChart from '@components/analytics/HistogramChart.jsx';
import { frameState, useAnalytics } from '@components/analytics/AnalyticsContext.jsx';
import { PROTOCOL_STYLE } from '@utils/analytics.js';
import {
  KpiRow,
  PanelGrid,
  SortHeader,
  noRequests,
  sentence,
  seriesTimes,
  timeTable,
  useBreakdown,
  useHistogram,
  useNotPerContainer,
  useProtocolLabel,
  useSelectBucket,
  useSeries,
  useWindowText,
} from './panelKit.jsx';

/** The percentile lines, in drawing order, with their point field, color, and dash. */
export const PERCENTILES = [
  { key: 'P50Ms', labelKey: 'analytics.metrics.p50', color: 'var(--color-chart-1)', dash: '' },
  { key: 'P95Ms', labelKey: 'analytics.metrics.p95', color: 'var(--color-chart-3)', dash: '6,3' },
  { key: 'P99Ms', labelKey: 'analytics.metrics.p99', color: 'var(--color-chart-4)', dash: '2,3' },
  { key: 'P999Ms', labelKey: 'analytics.metrics.p999', color: 'var(--color-chart-7)', dash: '8,3,2,3' },
  { key: 'AverageMs', labelKey: 'analytics.metrics.avg', color: 'var(--color-text-muted)', dash: '4,4' },
];

const STAT_FIELDS = ['AverageMs', 'P50Ms', 'P95Ms', 'P99Ms', 'P999Ms'];

export default function LatencyPanel() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { catalog, params, setFilter } = useAnalytics();
  const protocolLabel = useProtocolLabel();
  const measure = params.latency;
  const prefix = measure === 'ttfb' ? 'Ttfb' : 'Total';

  const overall = useSeries('latency', { latency: measure });
  const perProtocol = useSeries('latency', { latency: measure, groupBy: 'protocol' });
  const byApi = useBreakdown({ groupBy: 'operation', orderBy: 'p99', limit: 50, latency: measure });
  const histogram = useHistogram(measure);
  const byApiScope = useNotPerContainer(byApi);
  const histogramScope = useNotPerContainer(histogram);
  const [sort, setSort] = useState({ column: 'p99', descending: true });

  const { times, openIndex } = seriesTimes(overall.data);
  const select = useSelectBucket(times);
  const points = overall.data?.Series?.[0]?.Points ?? [];
  const lines = PERCENTILES.map((line) => ({
    key: line.key,
    label: t(line.labelKey),
    color: line.color,
    dash: line.dash,
    width: line.key === 'AverageMs' ? 1.5 : 2,
    values: points.map((point) => (point.Count ? point[line.key] ?? null : null)),
  }));
  const totals = overall.data?.Totals;
  const windowText = useWindowText(overall.data);
  const measureLabel = t(`analytics.metrics.${measure}`);

  const kpis = [
    ['avg', `${prefix}AverageMs`],
    ['p50', `${prefix}P50Ms`],
    ['p95', `${prefix}P95Ms`],
    ['p99', `${prefix}P99Ms`],
    ['p999', `${prefix}P999Ms`],
  ].map(([key, field]) => ({ key, label: `${t(`analytics.metrics.${key}`)} (${measureLabel})`, value: formatters.latency(totals?.[field]) }));

  const summary = sentence(t('analytics.charts.percentiles', { measure: measureLabel }), windowText, [
    totals ? `${t('analytics.metrics.p50')} ${formatters.latency(totals[`${prefix}P50Ms`])}` : null,
    totals ? `${t('analytics.metrics.p99')} ${formatters.latency(totals[`${prefix}P99Ms`])}` : null,
    totals ? `${t('analytics.metrics.p999')} ${formatters.latency(totals[`${prefix}P999Ms`])}` : null,
  ]);

  const stats = (row) => (measure === 'ttfb' ? row.Ttfb : row.Total) ?? {};
  const sortValue = {
    operation: (row) => row.Operation ?? '',
    count: (row) => row.Count,
    avg: (row) => stats(row).AverageMs ?? -1,
    p50: (row) => stats(row).P50Ms ?? -1,
    p95: (row) => stats(row).P95Ms ?? -1,
    p99: (row) => stats(row).P99Ms ?? -1,
    p999: (row) => stats(row).P999Ms ?? -1,
    max: (row) => row.Total?.MaxMs ?? -1,
  };
  const rows = [...(byApi.data?.Rows ?? [])].sort((a, b) => {
    const left = sortValue[sort.column](a);
    const right = sortValue[sort.column](b);
    const order = typeof left === 'string' ? left.localeCompare(right) : left - right;
    return sort.descending ? -order : order;
  });
  const onSort = (column) => setSort((current) => ({ column, descending: current.column === column ? !current.descending : column !== 'operation' }));
  const header = (column, label) => <SortHeader label={label} column={column} sort={sort} onSort={onSort} />;
  const latencyCell = (stat, field, row) => (
    <span title={row.TotalMeasured === false && stat === 'Total' ? t('analytics.metrics.totalNotMeasured') : undefined}>
      {formatters.latency(row[stat]?.[field])}
      {row.TotalMeasured === false && stat === 'Total' ? '*' : ''}
    </span>
  );
  const apiColumns = [
    { key: 'operation', label: header('operation', t('analytics.columns.api')), value: (row) => row.Operation, render: (row) => <span className="mono">{row.Operation}</span> },
    { key: 'protocol', label: t('analytics.columns.protocol'), value: (row) => row.Protocol, render: (row) => protocolLabel(row.Protocol) },
    { key: 'count', label: header('count', t('analytics.columns.requests')), value: (row) => row.Count, align: 'right', render: (row) => formatters.number(row.Count) },
    ...['Ttfb', 'Total'].flatMap((stat) =>
      [['avg', 'AverageMs'], ['p50', 'P50Ms'], ['p95', 'P95Ms'], ['p99', 'P99Ms'], ['p999', 'P999Ms']].map(([key, field]) => ({
        key: `${stat}${field}`,
        label: stat === (measure === 'ttfb' ? 'Ttfb' : 'Total')
          ? header(key, `${t(`analytics.metrics.${stat.toLowerCase()}Short`)} ${t(`analytics.metrics.${key}`)}`)
          : `${t(`analytics.metrics.${stat.toLowerCase()}Short`)} ${t(`analytics.metrics.${key}`)}`,
        align: 'right',
        unit: 'ms',
        value: (row) => row[stat]?.[field] ?? null,
        render: (row) => latencyCell(stat, field, row),
      })),
    ),
    { key: 'max', label: header('max', t('analytics.metrics.max')), unit: 'ms', value: (row) => row.Total?.MaxMs ?? null, align: 'right', render: (row) => latencyCell('Total', 'MaxMs', row) },
  ];

  return (
    <>
      <KpiRow items={kpis} />

      <ChartFrame
        title={t('analytics.charts.percentiles', { measure: measureLabel })}
        help={t(`analytics.metrics.${measure}Hint`)}
        legend={lines.map((line) => ({ key: line.key, label: line.label, color: line.color, dash: line.dash }))}
        summary={summary}
        state={frameState(overall, catalog, noRequests)}
        table={timeTable(times, lines, formatters.latency, t, formatters)}
      >
        <MultiLineChart
          times={times}
          series={lines}
          formatValue={formatters.latency}
          onSelect={select}
          openIndex={openIndex}
          ariaLabel={t('analytics.charts.percentiles', { measure: measureLabel })}
        />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.p99ByProtocol')}
        help={t('analytics.charts.p99ByProtocolHelp')}
        state={frameState(perProtocol, catalog, noRequests)}
        table={timeTable(
          seriesTimes(perProtocol.data).times,
          (perProtocol.data?.Series ?? []).filter((item) => item.Points.some((point) => point.Count)).map((item) => ({
            key: item.Protocol ?? 'all',
            label: `${t('analytics.metrics.p99')} ${protocolLabel(item.Protocol)}`,
            values: item.Points.map((point) => (point.Count ? point.P99Ms : null)),
          })),
          formatters.latency,
          t,
          formatters,
        )}
      >
        <PanelGrid columns={3}>
          {(perProtocol.data?.Series ?? []).filter((item) => item.Points.some((point) => point.Count)).map((item) => {
            const protocolTimes = item.Points.map((point) => new Date(point.BucketStartUtc).getTime());
            const style = PROTOCOL_STYLE[item.Protocol] ?? { color: 'var(--color-chart-1)', dash: '' };
            return (
              <div key={item.Protocol ?? 'all'} className="small-multiple">
                <div className="small-multiple-title">{protocolLabel(item.Protocol)}</div>
                <MultiLineChart
                  times={protocolTimes}
                  height={340}
                  series={[{ key: 'P99Ms', label: t('analytics.metrics.p99'), color: style.color, dash: style.dash, values: item.Points.map((point) => (point.Count ? point.P99Ms : null)) }]}
                  formatValue={formatters.latency}
                  ariaLabel={`${t('analytics.metrics.p99')} ${protocolLabel(item.Protocol)}`}
                />
              </div>
            );
          })}
        </PanelGrid>
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.latencyByApi')}
        help={t('analytics.charts.latencyByApiHelp')}
        state={frameState(byApi, catalog, (data) => !data.Rows?.length)}
        {...byApiScope}
      >
        <DataTable
          columns={apiColumns}
          items={rows}
          rowId={(row) => `${row.Protocol}|${row.Operation}`}
          onRowClick={(row) => setFilter('operation', row.Operation)}
          attached
        />
      </ChartFrame>

      <ChartFrame
        title={t('analytics.charts.latencyDistribution', { measure: measureLabel })}
        help={t('analytics.charts.distributionHelp')}
        state={frameState(histogram, catalog, (data) => !data.Bins?.length)}
        {...histogramScope}
        summary={histogram.data ? sentence(t('analytics.charts.latencyDistribution', { measure: measureLabel }), windowText, [t('analytics.aria.samples', { count: histogram.data.Count, formatted: formatters.count(histogram.data.Count) })]) : ''}
        table={{
          columns: [
            { key: 'LowerBound', label: t('analytics.columns.from'), unit: 'ms', render: (bin) => formatters.latency(bin.LowerBound) },
            { key: 'UpperBound', label: t('analytics.columns.to'), unit: 'ms', render: (bin) => formatters.latency(bin.UpperBound) },
            { key: 'Count', label: t('analytics.chart.count'), align: 'right', render: (bin) => formatters.number(bin.Count) },
          ],
          rows: histogram.data?.Bins ?? [],
          rowId: (bin) => bin.LowerBound,
        }}
      >
        <HistogramChart bins={histogram.data?.Bins ?? []} unit="ms" ariaLabel={t('analytics.charts.latencyDistribution', { measure: measureLabel })} />
      </ChartFrame>
    </>
  );
}

export { STAT_FIELDS };
