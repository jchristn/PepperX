/**
 * Helpers shared by the Analytics tab panels: data hooks bound to the toolbar's query, conversions from
 * the M25.6 response shapes to chart input, the data-table rows behind each chart, and the summary
 * sentences the charts carry for screen readers.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Metric } from '@components/PageHeader.jsx';
import { useAnalytics, useAnalyticsData } from '@components/analytics/AnalyticsContext.jsx';
import { bucketMinutesOf, gaugeBucketSum, gaugeValue, seriesName, styleForSeries } from '@utils/analytics.js';

/**
 * Groupings the node keeps for the whole node only: its per-container rollups hold counts, bytes, and
 * total time per protocol, not per operation, status, client, or error kind (docs/ANALYTICS.md).
 */
export const NODE_ONLY_GROUPS = new Set(['operation', 'commandFamily', 'statusClass', 'statusCode', 'client', 'errorKind']);

/**
 * Whether every analytics query is narrowed to containers: the toolbar's container filter is set, or
 * the client is scoped to a tenant (Warden sends the node the tenant's containers on every query).
 */
export function useContainerScope() {
  const { params } = useAnalytics();
  const { client } = useApp();
  return Boolean(params.container) || Boolean(client?.tenantScoped);
}

/**
 * Whether a series, breakdown, or histogram request needs figures the node does not keep per container:
 * a node-only grouping, `excludeStatus`, a histogram measure other than `total`, or the operation filter.
 * The node refuses those combinations with a container filter (400).
 */
export function needsNodeWide(request) {
  if (request.groupBy && NODE_ONLY_GROUPS.has(request.groupBy)) return true;
  if (request.excludeStatus) return true;
  if (request.measure && request.measure !== 'total') return true;
  return Boolean(request.operation);
}

/**
 * Load a per-container view unless the container scope makes it unanswerable; then nothing is sent and
 * the result carries `notPerContainer`, which the chart shows as "not applicable" with the reason.
 */
function useScopedView(view, request) {
  const scoped = useContainerScope();
  const skip = scoped && needsNodeWide(request);
  const result = useAnalyticsData((client) => (skip ? Promise.resolve(null) : client[view](request)), [view, request, skip]);
  return { ...result, notPerContainer: skip };
}

/** `GET /series` for the toolbar's window and filters. */
export function useSeries(metric, extra = {}) {
  const { query } = useAnalytics();
  return useScopedView('analyticsSeries', query({ metric, ...extra }));
}

export function useBreakdown(extra = {}) {
  const { query } = useAnalytics();
  return useScopedView('analyticsBreakdown', query(extra));
}

export function useHistogram(measure, extra = {}) {
  const { query } = useAnalytics();
  return useScopedView('analyticsHistogram', query({ measure, ...extra }));
}

/** ChartFrame props for a chart whose figures are not kept per container (see `useScopedView`). */
export function useNotPerContainer(...results) {
  const { t } = useTranslation();
  const notApplicable = results.some((result) => result?.notPerContainer);
  return { notApplicable, notApplicableMessage: notApplicable ? t('analytics.empty.notPerContainer') : null };
}

/** Gauges with a container dimension (M25.5): the only ones the container filter narrows. */
export const CONTAINER_GAUGES = new Set([
  'MultipartUploadsActive', 'MultipartStagedBytes', 'ContainerObjects', 'ContainerBytes', 'ContainerNoncurrentVersions', 'ContainerNoncurrentBytes', 'ContainerDeleteMarkers', 'CacheHits', 'CacheMisses', 'CacheEvictions',
]);

/** Gauges sampled once for the cluster (M25.5 scope): the node filter does not narrow them. */
export const CLUSTER_GAUGES = new Set([
  'MultipartUploadsActive', 'MultipartStagedBytes', 'ContainerCount', 'ObjectCount', 'ContainerObjects', 'ContainerBytes', 'ContainerNoncurrentVersions', 'ContainerNoncurrentBytes', 'ContainerDeleteMarkers', 'KeysByType', 'DatabaseBytes',
]);

/** Gauges with a protocol dimension (M25.5), which a panel can narrow to the chosen protocols itself. */
export const PROTOCOL_GAUGES = new Set(['Connections', 'ConnectionsPeak', 'ConnectionsOpened', 'ConnectionsClosed']);

/**
 * `GET /gauges`. On gauges only the `container` and `node` filters apply (contract clarification 22:
 * `protocol` or `operation` is a 400), so they are never sent; `container` is sent where the gauge has
 * a container dimension. `useGaugeNote` tells the reader which of the set filters a chart ignores.
 */
export function gaugeRequest(params, query, metrics, extra = {}) {
  const request = query({ metric: metrics.join(','), ...extra });
  delete request.protocol;
  delete request.operation;
  const containerApplies = extra.groupBy === 'container' || metrics.some((metric) => CONTAINER_GAUGES.has(metric));
  if (!containerApplies || !params.container) delete request.container;
  return Object.fromEntries(Object.entries(request).filter(([, value]) => value !== undefined && value !== ''));
}

export function useGauges(metrics, extra = {}) {
  const { params, query } = useAnalytics();
  const request = gaugeRequest(params, query, metrics, extra);
  return useAnalyticsData((client) => client.analyticsGauges(request), ['gauges', request]);
}

/** The chosen protocols, or null when the protocol filter is not set. */
export function chosenProtocols(params) {
  return params.protocol ? params.protocol.split(',').filter(Boolean) : null;
}

/**
 * The note for a gauge chart when a set filter does not apply to it: "Not narrowed by Protocol,
 * Operation: ...". `protocol: true` when the panel narrows a protocol-dimension gauge itself.
 */
export function useGaugeNote(metrics, { protocol = false } = {}) {
  const { t } = useTranslation();
  const { params, mode } = useAnalytics();
  const ignored = [];
  if (params.protocol && !(protocol && metrics.every((metric) => PROTOCOL_GAUGES.has(metric)))) ignored.push(t('analytics.filters.protocol'));
  if (params.operation) ignored.push(t('analytics.filters.operation'));
  if (params.container && !metrics.some((metric) => CONTAINER_GAUGES.has(metric))) ignored.push(t('analytics.filters.container'));
  if (params.node && mode === 'Durable' && metrics.every((metric) => CLUSTER_GAUGES.has(metric))) ignored.push(t('analytics.filters.node'));
  return ignored.length ? t('analytics.filters.notApplied', { filters: ignored.join(', ') }) : null;
}

export function useLive(extra = {}) {
  const { refreshKey } = useAnalytics();
  return useAnalyticsData((client) => client.analyticsLive(extra), ['live', extra, refreshKey]);
}

/** Bucket start times (ms) of a series response, and the index of the open bucket. */
export function seriesTimes(response) {
  const points = response?.Series?.[0]?.Points ?? [];
  return {
    times: points.map((point) => new Date(point.BucketStartUtc).getTime()),
    openIndex: points.findIndex((point) => point.Open),
  };
}

/** Bucket start times (ms) of a gauge response. */
export function gaugeTimes(response) {
  const points = response?.Series?.[0]?.Points ?? [];
  return points.map((point) => new Date(point.BucketStartUtc).getTime());
}

/** The gauge series of one metric. */
export function gaugeSeries(response, metric) {
  return (response?.Series ?? []).filter((series) => series.Metric === metric);
}

/** Values of one gauge series: the reading (`Last` by default) or, for counters, the bucket total. */
export function gaugeValues(series, { field = 'Last', counter = false } = {}) {
  return (series?.Points ?? []).map((point) => (counter ? gaugeBucketSum(point) : gaugeValue(point, field)));
}

/** Chart series from a grouped series response. */
export function chartSeries(response, field, labelFor = (name) => name) {
  return (response?.Series ?? []).map((series, index) => {
    const name = seriesName(series, 'all');
    return {
      key: name,
      label: labelFor(name),
      ...styleForSeries(name, index),
      values: series.Points.map((point) => point[field] ?? null),
    };
  });
}

/** Whether a series response holds no requests at all. */
export function noRequests(response) {
  return !response?.Series?.length || response.Series.every((series) => series.Points.every((point) => !point.Count));
}

/** Whether a gauge response holds no readings at all. */
export function noReadings(response) {
  return !response?.Series?.length || response.Series.every((series) => series.Points.every((point) => !point.SampleCount));
}

/** Protocol display name. */
export function useProtocolLabel() {
  const { t } = useTranslation();
  return (protocol) => t(`analytics.protocols.${protocol}`, { defaultValue: protocol });
}

/** Clicking or pressing Enter on a bucket narrows the window to it (shown as a removable chip). */
export function useSelectBucket(times) {
  const { setWindow, window } = useAnalytics();
  return (index) => {
    const start = times[index];
    if (start === undefined) return;
    const step = (times.length > 1 ? times[1] - times[0] : window.bucketMinutes * 60_000) || 60_000;
    setWindow(start, start + step);
  };
}

/** "Last day, 15-minute buckets" or "Dec 6 10:00 to Dec 6 11:00, 1-minute buckets", for summaries. */
export function useWindowText(response) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { params, window } = useAnalytics();
  const minutes = bucketMinutesOf(response, window.bucketMinutes);
  if (params.from && params.to) {
    return t('analytics.aria.windowCustom', {
      from: formatters.dateTimeShort(params.from),
      to: formatters.dateTimeShort(params.to),
      count: minutes,
    });
  }
  return t('analytics.aria.windowPreset', { range: t(`range.${params.range}`), count: minutes });
}

/** Summary sentence: "Title, window: part, part, part." */
export function sentence(title, windowText, parts) {
  const body = parts.filter(Boolean).join(', ');
  return body ? `${title}, ${windowText}: ${body}.` : `${title}, ${windowText}.`;
}

/** The CSV unit of a time table from its display formatter, when the caller does not name one. */
function unitOf(format, formatters) {
  if (format === formatters.bytes) return 'bytes';
  if (format === formatters.latency) return 'ms';
  if (format === formatters.byteRate) return 'bytesPerSecond';
  if (format === formatters.rate) return 'perSecond';
  return null;
}

/**
 * Data-table rows for a time chart: one row per bucket, one column per series. Each column carries its
 * raw `value` and `unit` too, which the CSV download uses (ISO 8601 UTC times, unformatted numbers).
 */
export function timeTable(times, series, format, t, formatters, unit = null) {
  const tableUnit = unit ?? unitOf(format, formatters);
  return {
    columns: [
      { key: 'time', label: t('analytics.chart.bucket'), value: (row) => new Date(row.time).toISOString(), render: (row) => formatters.dateTimeShort(row.time) },
      ...series.map((item) => ({
        key: item.key,
        label: item.label,
        unit: item.unit ?? (item.format ? unitOf(item.format, formatters) : tableUnit),
        value: (row) => row.values[item.key] ?? null,
        align: 'right',
        render: (row) => (row.values[item.key] === null || row.values[item.key] === undefined ? t('analytics.chart.gap') : (item.format ?? format)(row.values[item.key])),
      })),
    ],
    rows: times.map((time, index) => ({
      id: time,
      time,
      values: Object.fromEntries(series.map((item) => [item.key, item.values[index]])),
    })),
    rowId: (row) => row.id,
  };
}

/** A row of KPI tiles. */
export function KpiRow({ items }) {
  return (
    <div className="metric-grid analytics-kpis">
      {items.map((item) => (
        <Metric key={item.key} label={item.label} value={item.value} note={item.note ?? null} tone={item.tone ?? null} title={item.title} />
      ))}
    </div>
  );
}

/** A grid of panels, two across on wide screens. */
export function PanelGrid({ children, columns = 2 }) {
  return <div className={`analytics-grid is-${columns}`}>{children}</div>;
}

/** A two-state toggle rendered as a segmented control (`aria-pressed`). */
export function Toggle({ label, options, value, onChange }) {
  return (
    <div className="segmented" role="group" aria-label={label}>
      {options.map((option) => (
        <button
          key={option.value}
          type="button"
          className={option.value === value ? 'is-active' : undefined}
          aria-pressed={option.value === value}
          onClick={() => onChange(option.value)}
        >
          {option.label}
        </button>
      ))}
    </div>
  );
}

/** Horizontal share bars, for a mix (RESP command families, value types). */
export function ShareBars({ rows, label, formatValue }) {
  const formatters = useFormatters();
  const total = rows.reduce((sum, row) => sum + row.value, 0);
  return (
    <ul className="share-bars" aria-label={label}>
      {rows.map((row, index) => {
        const share = total ? row.value / total : 0;
        return (
          <li key={row.key} className="share-bar">
            <span className="share-bar-label">{row.label}</span>
            <span className="share-bar-track" aria-hidden="true">
              <span className="share-bar-fill" style={{ width: `${Math.max(0.5, share * 100)}%`, background: styleForSeries(row.key, index).color }} />
            </span>
            <span className="share-bar-value">
              {formatValue(row.value)} ({formatters.percentOne(share)})
            </span>
          </li>
        );
      })}
    </ul>
  );
}

/** The rows of a share-bar list as a table, for CSV downloads (`ChartFrame` finds it). */
ShareBars.csvTable = (props, t) => ({
  columns: [
    { key: 'label', label: t('analytics.columns.name') },
    { key: 'value', label: t('analytics.chart.count') },
    { key: 'share', label: t('analytics.columns.share'), unit: 'ratio', value: (row) => row.share },
  ],
  rows: (() => {
    const total = props.rows.reduce((sum, row) => sum + row.value, 0);
    return props.rows.map((row) => ({ label: row.label, value: row.value, share: total ? row.value / total : 0 }));
  })(),
});

/** A table header button that sorts by a column (`aria-sort` is set on the `th` by the caller's label). */
export function SortHeader({ label, column, sort, onSort }) {
  const { t } = useTranslation();
  const active = sort.column === column;
  return (
    <button
      type="button"
      className={`sort-header${active ? ' is-active' : ''}`}
      onClick={() => onSort(column)}
      aria-label={t('analytics.chart.sortBy', { column: label })}
    >
      {label}
      {active ? <span aria-hidden="true">{sort.descending ? ' ↓' : ' ↑'}</span> : null}
    </button>
  );
}
