/**
 * Helpers shared by the Analytics tab panels: data hooks bound to the toolbar's query, conversions from
 * the M25.6 response shapes to chart input, the data-table rows behind each chart, and the summary
 * sentences the charts carry for screen readers.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { Metric } from '@components/PageHeader.jsx';
import { useAnalytics, useAnalyticsData } from '@components/analytics/AnalyticsContext.jsx';
import { gaugeBucketSum, gaugeValue, seriesName, styleForSeries } from '@utils/analytics.js';

/** `GET /series` for the toolbar's window and filters. */
export function useSeries(metric, extra = {}) {
  const { query } = useAnalytics();
  const request = query({ metric, ...extra });
  return useAnalyticsData((client) => client.analyticsSeries(request), ['series', request]);
}

export function useBreakdown(extra = {}) {
  const { query } = useAnalytics();
  const request = query(extra);
  return useAnalyticsData((client) => client.analyticsBreakdown(request), ['breakdown', request]);
}

export function useHistogram(measure, extra = {}) {
  const { query } = useAnalytics();
  const request = query({ measure, ...extra });
  return useAnalyticsData((client) => client.analyticsHistogram(request), ['histogram', request]);
}

/** `GET /gauges`. Gauges are sampled per node or cluster, so only the window and node filter apply. */
export function useGauges(metrics, extra = {}) {
  const { params, query } = useAnalytics();
  const base = query({ metric: metrics.join(','), ...extra });
  const request = { ...base, protocol: undefined, operation: undefined };
  if (!params.container) delete request.container;
  const clean = Object.fromEntries(Object.entries(request).filter(([, value]) => value !== undefined));
  return useAnalyticsData((client) => client.analyticsGauges(clean), ['gauges', clean]);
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
  const minutes = response?.BucketMinutes ?? window.bucketMinutes;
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

/** Data-table rows for a time chart: one row per bucket, one column per series. */
export function timeTable(times, series, format, t, formatters) {
  return {
    columns: [
      { key: 'time', label: t('analytics.chart.bucket'), render: (row) => formatters.dateTimeShort(row.time) },
      ...series.map((item) => ({
        key: item.key,
        label: item.label,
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
