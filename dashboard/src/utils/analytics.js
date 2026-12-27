/**
 * Analytics constants and pure helpers (Phase M25, D41).
 *
 * The page reads pre-aggregated rollups from `/v1.0/admin/analytics`. Everything here is pure so the
 * tabs, the toolbar, the mock data layer, and the tests agree on the same tab keys, protocol order,
 * colors, and window arithmetic.
 */

import { ANALYTICS_RANGES, BASE_RANGES, getTimeRange } from '@components/TimeRangeControl.jsx';

/** View (tab) keys in display order. `requests` is today's request history, embedded as the first tab. */
export const ANALYTICS_TABS = [
  'requests',
  'protocols',
  'latency',
  'errors',
  'throughput',
  'connections',
  'uploads',
  'capacity',
  'inventory',
  'keyspace',
  'hotspots',
];

/** The view selector's groups (owner decision: a grouped select instead of a row of 11 tabs). */
export const ANALYTICS_VIEW_GROUPS = [
  { key: 'traffic', views: ['requests', 'protocols', 'throughput'] },
  { key: 'performance', views: ['latency', 'errors'] },
  { key: 'resources', views: ['connections', 'uploads', 'capacity', 'inventory'] },
  { key: 'insights', views: ['keyspace', 'hotspots'] },
];

/** Where `/analytics` and an unknown tab land. */
export const DEFAULT_TAB = 'protocols';

/** `AnalyticsProtocolEnum`, in the order every chart and table lists them. */
export const PROTOCOLS = ['Rest', 'S3', 'Resp', 'Websocket', 'McpHttp', 'McpTcp', 'Nfs', 'Smb'];

/**
 * A fixed protocol-to-color map, so REST, S3, RESP, WebSocket, MCP HTTP, MCP TCP, NFS, and SMB keep
 * their color on every tab. Lines also differ by dash pattern, so color never carries meaning alone.
 */
export const PROTOCOL_STYLE = {
  Rest: { color: 'var(--color-chart-1)', dash: '' },
  S3: { color: 'var(--color-chart-2)', dash: '6,3' },
  Resp: { color: 'var(--color-chart-3)', dash: '2,3' },
  Websocket: { color: 'var(--color-chart-4)', dash: '8,3,2,3' },
  McpHttp: { color: 'var(--color-chart-5)', dash: '12,4' },
  McpTcp: { color: 'var(--color-chart-6)', dash: '3,6' },
  // NFS file operations (READ, WRITE, LOOKUP, GETATTR, OPEN, LOCK, ...).
  Nfs: { color: 'var(--color-chart-7)', dash: '1,4' },
  // SMB file operations, named by SMB command (CREATE, READ, WRITE, FLUSH, CLOSE, QUERY_INFO, ...).
  Smb: { color: 'var(--color-chart-8)', dash: '10,2' },
};

/** Colors for series that are not protocols (containers, value types, nodes), in order. */
export const SERIES_COLORS = [
  'var(--color-chart-1)',
  'var(--color-chart-2)',
  'var(--color-chart-3)',
  'var(--color-chart-4)',
  'var(--color-chart-5)',
  'var(--color-chart-6)',
  'var(--color-chart-7)',
  'var(--color-chart-8)',
];

export const SERIES_DASHES = ['', '6,3', '2,3', '8,3,2,3', '12,4', '3,6', '1,4', '10,2'];

/** The merged group the server returns past `top`. */
export const OTHER_GROUP = '(other)';

export function styleForSeries(name, index) {
  if (PROTOCOL_STYLE[name]) return PROTOCOL_STYLE[name];
  if (name === OTHER_GROUP) return { color: 'var(--color-text-muted)', dash: '1,3' };
  return { color: SERIES_COLORS[index % SERIES_COLORS.length], dash: SERIES_DASHES[index % SERIES_DASHES.length] };
}

export const LATENCY_MEASURES = ['total', 'ttfb'];
export const STATUS_CLASSES = ['Success', 'ClientError', 'ServerError'];

/** Bucket widths the server offers, in minutes, smallest first. */
export const BUCKET_MINUTES = [1, 15, 60, 360];

/**
 * The bucket the server would pick for a custom window: the smallest of 1, 15, 60, 360 minutes giving
 * at most 360 points (M25.6). The dashboard needs it for request history, which has no tiers.
 */
export function bucketForWindow(fromMs, toMs) {
  const minutes = Math.max(1, (toMs - fromMs) / 60_000);
  return BUCKET_MINUTES.find((bucket) => minutes / bucket <= 360) ?? 360;
}

/** Resolution name for a bucket width, as the server reports it. */
export function resolutionFor(bucketMinutes) {
  return { 1: 'Minute', 15: 'QuarterHour', 60: 'Hour', 360: 'SixHour' }[bucketMinutes] ?? 'Minute';
}

function validIso(value) {
  if (!value) return null;
  const time = new Date(value).getTime();
  return Number.isNaN(time) ? null : new Date(time).toISOString();
}

function list(value) {
  return String(value || '')
    .split(',')
    .map((entry) => entry.trim())
    .filter(Boolean);
}

/**
 * Parse the Analytics query string into params. Unknown values fall back to defaults rather than
 * erroring, so a hand-edited or stale link still opens a working page.
 */
export function parseAnalyticsParams(search) {
  const query = search instanceof URLSearchParams ? search : new URLSearchParams(search || '');
  const rangeValue = query.get('range');
  const range = ANALYTICS_RANGES.includes(rangeValue) ? rangeValue : 'day';
  let from = validIso(query.get('from'));
  let to = validIso(query.get('to'));
  if (!from || !to || new Date(from).getTime() >= new Date(to).getTime()) {
    from = null;
    to = null;
  }
  const latencyValue = (query.get('latency') || '').toLowerCase();
  return {
    range,
    rangeExplicit: Boolean(rangeValue) && range === rangeValue,
    from,
    to,
    protocol: list(query.get('protocol')).filter((value) => PROTOCOLS.includes(value)).join(','),
    operation: query.get('operation') || '',
    container: query.get('container') || '',
    node: query.get('node') || '',
    latency: LATENCY_MEASURES.includes(latencyValue) ? latencyValue : 'total',
  };
}

/** Keys the hook owns; anything else in the query string (for example `lang`) is left alone. */
export const PARAM_KEYS = ['range', 'from', 'to', 'protocol', 'operation', 'container', 'node', 'latency'];

/**
 * Write a patch onto an existing query string. Empty values remove the key; `latency=total` is the
 * default and is not written.
 */
export function writeAnalyticsParams(search, patch) {
  const next = new URLSearchParams(search instanceof URLSearchParams ? search.toString() : search || '');
  for (const [key, value] of Object.entries(patch)) {
    if (!PARAM_KEYS.includes(key)) continue;
    if (value === undefined || value === null || value === '' || (key === 'latency' && value === 'total')) {
      next.delete(key);
    } else {
      next.set(key, String(value));
    }
  }
  return next;
}

/**
 * The time window a set of params describes: the custom window when set, otherwise the range relative
 * to `now`, with the bucket width the server uses for it.
 */
export function windowFor(params, now = Date.now()) {
  if (params.from && params.to) {
    const fromMs = new Date(params.from).getTime();
    const toMs = new Date(params.to).getTime();
    return { custom: true, fromMs, toMs, bucketMinutes: bucketForWindow(fromMs, toMs) };
  }
  const range = getTimeRange(params.range);
  return { custom: false, fromMs: now - range.hours * 3_600_000, toMs: now, bucketMinutes: range.bucketMinutes, range };
}

/**
 * The common query parameters of M25.6 for a set of params: `range`, or `fromUtc` and `toUtc` (never
 * both, which the server answers with 400), plus the filters. `overrides` adds route-specific ones.
 */
export function analyticsQuery(params, overrides = {}, now = Date.now()) {
  const query = {};
  if (params.from && params.to) {
    query.fromUtc = params.from;
    query.toUtc = params.to;
  } else if (!params.range || BASE_RANGES.includes(params.range)) {
    query.range = params.range || 'day';
  } else {
    // A preset longer than the node's own `range` values (90 days): an explicit window in the
    // preset's buckets, ending where the open bucket ends, so the query stays the same until the
    // next bucket opens (it is part of every chart's load key).
    const range = getTimeRange(params.range);
    const step = range.bucketMinutes * 60_000;
    const toMs = Math.floor(now / step) * step + step;
    query.fromUtc = new Date(toMs - range.hours * 3_600_000).toISOString();
    query.toUtc = new Date(toMs).toISOString();
    query.bucketMinutes = range.bucketMinutes;
  }
  if (params.protocol) query.protocol = params.protocol;
  if (params.operation) query.operation = params.operation;
  if (params.container) query.container = params.container;
  if (params.node) query.node = params.node;
  return { ...query, ...overrides };
}

/**
 * A response's bucket width in minutes. Clarification 5 names the field `BucketSeconds`; the M25.6
 * body still says `BucketMinutes`, so both are read.
 */
export function bucketMinutesOf(response, fallback = 15) {
  if (response?.BucketSeconds) return response.BucketSeconds / 60;
  return response?.BucketMinutes ?? fallback;
}

/** Whether an analytics call failed because the node has no analytics routes (an older build). */
export function isAnalyticsUnavailable(error) {
  return Boolean(error) && (error.status === 404 || error.status === 405);
}

/** True when the server refused the caller (403): its role or credentials do not include reading analytics. */
export function isAnalyticsRefused(error) {
  return Boolean(error) && error.status === 403;
}

/**
 * A gauge point's total over its bucket. Counter gauges (opened, closed, hits, misses, ...) are stored
 * as deltas per sample, so the bucket total is the average times the sample count.
 */
export function gaugeBucketSum(point) {
  if (!point || !point.SampleCount) return null;
  if (point.Sum !== undefined && point.Sum !== null) return point.Sum;
  return (point.Average ?? 0) * point.SampleCount;
}

/** A gauge point's reading, or null for a gap (`SampleCount: 0`), which charts draw as a gap. */
export function gaugeValue(point, field = 'Last') {
  if (!point || !point.SampleCount) return null;
  const value = point[field];
  return value === undefined ? null : value;
}

/** Display name of a series: its grouped dimension, or the fallback for an ungrouped series. */
export function seriesName(series, fallback = '') {
  return (
    series?.Protocol ??
    series?.Operation ??
    series?.ContainerName ??
    series?.NodeId ??
    series?.StatusClass ??
    series?.Dimension ??
    fallback
  );
}

/** The key display rule of M24: a printable key as text, otherwise a binary badge over base64. */
export function formatKey(key, keyBase64) {
  if (key !== undefined && key !== null) {
    if (key === '') return { text: '', empty: true, binary: false };
    return { text: String(key), empty: false, binary: false };
  }
  if (keyBase64 !== undefined && keyBase64 !== null) {
    if (keyBase64 === '') return { text: '', empty: true, binary: false };
    return { text: String(keyBase64), empty: false, binary: true };
  }
  return null;
}

/** Index of the largest value, or -1. */
export function argMax(values) {
  let best = -1;
  let bestValue = -Infinity;
  values.forEach((value, index) => {
    if (value !== null && value !== undefined && value > bestValue) {
      bestValue = value;
      best = index;
    }
  });
  return best;
}
