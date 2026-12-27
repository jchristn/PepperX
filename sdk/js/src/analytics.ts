/**
 * Analytics (`/v1.0/admin/analytics`): types, request building, and response mappers.
 *
 * The REST and WebSocket clients expose `analyticsSeries` and the other reads; each takes an optional
 * {@link AnalyticsQuery} (window and filters) plus the view's own parameters. See `docs/ANALYTICS.md` for
 * what each view measures.
 */

import { base64ToBytes } from './values.js';

/** A protocol PepperX records analytics for. */
export type AnalyticsProtocol = 'Rest' | 'S3' | 'Resp' | 'Websocket' | 'McpHttp' | 'McpTcp' | 'Nfs' | 'Smb';

/** A preset time range; each reads one rollup tier (1, 15, 60, or 360-minute buckets). */
export type AnalyticsRange = 'hour' | 'day' | 'week' | 'month';

/** What the series view reports per bucket. */
export type AnalyticsMetric = 'requests' | 'errors' | 'latency' | 'throughput';

/** How results are grouped. `statusCode` and `client` apply to the breakdown, `valueType` to gauges. */
export type AnalyticsGroupBy =
  | 'none'
  | 'protocol'
  | 'operation'
  | 'container'
  | 'node'
  | 'statusClass'
  | 'commandFamily'
  | 'statusCode'
  | 'client'
  | 'valueType'
  | 'errorKind';

/** The outcome class of a request. */
export type AnalyticsStatusClass = 'Success' | 'ClientError' | 'ServerError';

/** Which duration latency figures use: time to first byte or total time. */
export type AnalyticsLatencyMeasure = 'ttfb' | 'total';

/** The rollup tier a response was read from. */
export type AnalyticsResolution = 'Minute' | 'QuarterHour' | 'Hour' | 'SixHour';

/** The quantity a distribution is built over. */
export type AnalyticsHistogramMeasure = 'ttfb' | 'total' | 'requestBytes' | 'responseBytes';

/** Sort order of breakdown rows. */
export type AnalyticsOrderBy = 'count' | 'errors' | 'errorRate' | 'p99' | 'bytes';

/** An analytics view, as the WebSocket `Analytics` operation names it. */
export type AnalyticsView =
  | 'Series'
  | 'Breakdown'
  | 'Histogram'
  | 'Gauges'
  | 'Live'
  | 'SlowRequests'
  | 'TopKeys'
  | 'Catalog';

/** A sampled gauge. */
export type AnalyticsGauge =
  | 'Connections'
  | 'ConnectionsPeak'
  | 'ConnectionsOpened'
  | 'ConnectionsClosed'
  | 'WebsocketSubscriptions'
  | 'MultipartUploadsActive'
  | 'MultipartStagedBytes'
  | 'MultipartInitiated'
  | 'MultipartCompleted'
  | 'MultipartAborted'
  | 'MultipartExpired'
  | 'ContainerCount'
  | 'ObjectCount'
  | 'ContainerObjects'
  | 'ContainerBytes'
  | 'KeysByType'
  | 'DiskTotalBytes'
  | 'DiskFreeBytes'
  | 'DatabaseBytes'
  | 'MemoryLimitBytes'
  | 'MemoryUsedBytes'
  | 'MemoryRssBytes'
  | 'KeyspaceHits'
  | 'KeyspaceMisses'
  | 'EvictedKeys'
  | 'ExpiredKeys'
  | 'ExpiredFields'
  | 'OomRejections'
  | 'CacheHits'
  | 'CacheMisses'
  | 'CacheEvictions'
  | 'ExpirySwept'
  | 'ExpiredOnRead'
  | 'ContainerNoncurrentVersions'
  | 'ContainerNoncurrentBytes'
  | 'ContainerDeleteMarkers';

const PROTOCOLS: readonly AnalyticsProtocol[] = ['Rest', 'S3', 'Resp', 'Websocket', 'McpHttp', 'McpTcp', 'Nfs', 'Smb'];
const STATUS_CLASSES: readonly AnalyticsStatusClass[] = ['Success', 'ClientError', 'ServerError'];
const RESOLUTIONS: readonly AnalyticsResolution[] = ['Minute', 'QuarterHour', 'Hour', 'SixHour'];
const METRICS: readonly AnalyticsMetric[] = ['requests', 'errors', 'latency', 'throughput'];
const LATENCY_MEASURES: readonly AnalyticsLatencyMeasure[] = ['ttfb', 'total'];
const HISTOGRAM_MEASURES: readonly AnalyticsHistogramMeasure[] = ['ttfb', 'total', 'requestBytes', 'responseBytes'];

// ---------------------------------------------------------------------------------- requests

/**
 * The window and filters shared by every analytics read. Set either `range` or both `fromUtc` and
 * `toUtc`; the server refuses both at once with 400. Unset fields take the server's defaults (range
 * `day`, top 8, latency `total`, blocking RESP commands excluded from latency).
 */
export interface AnalyticsQuery {
  /** A preset range. */
  range?: AnalyticsRange;
  /** Start of a custom window. */
  fromUtc?: Date | string;
  /** End of a custom window. */
  toUtc?: Date | string;
  /** Bucket width override: 1, 15, 60, or 360 minutes. */
  bucketMinutes?: number;
  /** Only these protocols. */
  protocols?: AnalyticsProtocol[];
  /** Only these operations (case-insensitive for RESP commands). */
  operations?: string[];
  /** Only this container, by name. */
  container?: string;
  /** Only this node (Durable mode). */
  node?: string;
  /** Only this status class. */
  statusClass?: AnalyticsStatusClass;
  /** How to group series, breakdown rows, or gauges. */
  groupBy?: AnalyticsGroupBy;
  /** Most groups, 1 to 50 (server default 8); the rest merge into `(other)`. */
  top?: number;
  /** Which duration latency figures use (server default `total`). */
  latency?: AnalyticsLatencyMeasure;
  /** Whether blocking RESP commands leave latency percentiles (server default true). */
  excludeBlocking?: boolean;
  /** Status codes left out before aggregation, for example `[404]` (series route). */
  excludeStatus?: number[];
}

/** One analytics read: the view, the query, and the view's own parameters. */
export interface AnalyticsRequest {
  /** The view. */
  view: AnalyticsView;
  /** The window and filters. */
  query?: AnalyticsQuery;
  /** Series: the metric. */
  metric?: AnalyticsMetric;
  /** Gauges: the gauges to read. */
  gauges?: AnalyticsGauge[];
  /** Histogram: the measure. */
  measure?: AnalyticsHistogramMeasure;
  /** Breakdown: the row order. */
  orderBy?: AnalyticsOrderBy;
  /** Breakdown, slow requests, top keys: the most rows. */
  limit?: number;
  /** Live: the most multipart uploads to list, 1 to 100 (server default 20). */
  maxUploads?: number;
}

const ROUTES: Record<AnalyticsView, string> = {
  Series: '/v1.0/admin/analytics/series',
  Breakdown: '/v1.0/admin/analytics/breakdown',
  Histogram: '/v1.0/admin/analytics/histogram',
  Gauges: '/v1.0/admin/analytics/gauges',
  Live: '/v1.0/admin/analytics/live',
  SlowRequests: '/v1.0/admin/analytics/slow-requests',
  TopKeys: '/v1.0/admin/analytics/top-keys',
  Catalog: '/v1.0/admin/analytics/catalog',
};

const NUMERIC = new Set(['bucketMinutes', 'top', 'limit', 'maxUploads']);

function wireTime(value: Date | string): string {
  return value instanceof Date ? value.toISOString() : value;
}

/** The query parameters of an analytics read, in REST form and a fixed order (not yet URL-encoded). */
export function analyticsParams(request: AnalyticsRequest): [string, string][] {
  const q = request.query ?? {};
  const out: [string, string][] = [];
  if (request.metric) out.push(['metric', request.metric]);
  if (request.gauges && request.gauges.length > 0) out.push(['metric', request.gauges.join(',')]);
  if (request.measure) out.push(['measure', request.measure]);
  if (q.range) out.push(['range', q.range]);
  if (q.fromUtc != null) out.push(['fromUtc', wireTime(q.fromUtc)]);
  if (q.toUtc != null) out.push(['toUtc', wireTime(q.toUtc)]);
  if (q.bucketMinutes != null) out.push(['bucketMinutes', String(q.bucketMinutes)]);
  if (q.protocols && q.protocols.length > 0) out.push(['protocol', q.protocols.join(',')]);
  if (q.operations && q.operations.length > 0) out.push(['operation', q.operations.join(',')]);
  if (q.container) out.push(['container', q.container]);
  if (q.node) out.push(['node', q.node]);
  if (q.statusClass) out.push(['statusClass', q.statusClass]);
  if (q.groupBy) out.push(['groupBy', q.groupBy]);
  if (q.top != null) out.push(['top', String(q.top)]);
  if (q.latency) out.push(['latency', q.latency]);
  if (q.excludeBlocking != null) out.push(['excludeBlocking', q.excludeBlocking ? 'true' : 'false']);
  if (q.excludeStatus && q.excludeStatus.length > 0) out.push(['excludeStatus', q.excludeStatus.join(',')]);
  if (request.orderBy) out.push(['orderBy', request.orderBy]);
  if (request.limit != null) out.push(['limit', String(request.limit)]);
  if (request.maxUploads != null) out.push(['maxUploads', String(request.maxUploads)]);
  return out;
}

/** The REST path and query string of an analytics read, relative to the node's base URL. */
export function analyticsPath(request: AnalyticsRequest): string {
  const query = analyticsParams(request)
    .map(([name, value]) => `${name}=${encodeURIComponent(value).replace(/%2C/g, ',')}`)
    .join('&');
  return ROUTES[request.view] + (query ? '?' + query : '');
}

/** The body of the WebSocket `Analytics` operation: `View` plus each set parameter in PascalCase. */
export function analyticsWebsocketBody(request: AnalyticsRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { View: request.view };
  for (const [name, value] of analyticsParams(request)) {
    const wire = name[0].toUpperCase() + name.slice(1);
    if (NUMERIC.has(name)) body[wire] = Number(value);
    else if (name === 'excludeBlocking') body[wire] = value === 'true';
    else body[wire] = value;
  }
  return body;
}

// ---------------------------------------------------------------------------------- models

/** One node that contributed to a response. */
export interface AnalyticsNodeStatus {
  nodeId: string;
  /** The newest 1-minute bucket this node has written, or null. */
  lastFlushUtc: Date | null;
  isAlive: boolean;
}

/** Fields every analytics response carries. */
export interface AnalyticsWindow {
  /** `Durable` or `Memory`. */
  mode: string | null;
  /** Start of the window, aligned to the bucket width. */
  fromUtc: Date | null;
  /** End of the window, aligned to the bucket width. */
  toUtc: Date | null;
  /** Bucket width in minutes: 1, 15, 60, or 360. */
  bucketMinutes: number;
  /** The tier read, or null when the server sent a value this SDK does not know. */
  resolution: AnalyticsResolution | null;
  /** True when a live node's last flush is stale or the window starts before the tier's retention. */
  partial: boolean;
  nodes: AnalyticsNodeStatus[];
}

/** Latency statistics in milliseconds; percentiles within 3.2%, average and maximum exact. */
export interface AnalyticsLatencyStats {
  averageMs: number | null;
  p50Ms: number | null;
  p95Ms: number | null;
  p99Ms: number | null;
  p999Ms: number | null;
  maxMs: number | null;
}

/** One bucket of a series; empty buckets have zero counts and null latency. */
export interface AnalyticsPoint extends AnalyticsLatencyStats {
  bucketStartUtc: Date | null;
  count: number;
  successCount: number;
  clientErrorCount: number;
  serverErrorCount: number;
  errorRate: number;
  requestsPerSecond: number;
  bytesIn: number;
  bytesOut: number;
  bytesInPerSecond: number;
  bytesOutPerSecond: number;
  /** True for the last bucket while it is still filling. */
  open: boolean;
}

/** One series; a field is set only when the request was grouped by it. */
export interface AnalyticsSeries {
  name: string;
  protocol: AnalyticsProtocol | null;
  operation: string | null;
  containerName: string | null;
  nodeId: string | null;
  statusClass: AnalyticsStatusClass | null;
  points: AnalyticsPoint[];
}

/** Totals over the whole window of a series response. */
export interface AnalyticsSummary {
  count: number;
  errorRate: number;
  peakRequestsPerSecond: number;
  peakBucketStartUtc: Date | null;
  bytesIn: number;
  bytesOut: number;
  ttfbAverageMs: number | null;
  ttfbP50Ms: number | null;
  ttfbP95Ms: number | null;
  ttfbP99Ms: number | null;
  ttfbP999Ms: number | null;
  totalAverageMs: number | null;
  totalP50Ms: number | null;
  totalP95Ms: number | null;
  totalP99Ms: number | null;
  totalP999Ms: number | null;
  totalMaxMs: number | null;
}

/** A time series from `GET /v1.0/admin/analytics/series`. */
export interface AnalyticsSeriesResponse extends AnalyticsWindow {
  metric: AnalyticsMetric | null;
  latency: AnalyticsLatencyMeasure | null;
  totals: AnalyticsSummary;
  series: AnalyticsSeries[];
}

/** One breakdown row; `statusCode` and `client` breakdowns set only `value` and `count`. */
export interface AnalyticsBreakdownRow {
  value: string | null;
  protocol: AnalyticsProtocol | null;
  operation: string | null;
  /** The container's ID, when grouped by container (null otherwise, and from older servers). */
  containerId: string | null;
  containerName: string | null;
  nodeId: string | null;
  statusClass: AnalyticsStatusClass | null;
  count: number;
  /** Share of all requests in the selection, 0 to 100. */
  sharePercent: number;
  /** Successful requests (0 from older servers, which do not send it). */
  successCount: number;
  clientErrorCount: number;
  serverErrorCount: number;
  errorRate: number;
  bytesIn: number;
  bytesOut: number;
  requestBytesAverage: number;
  requestBytesP95: number;
  responseBytesAverage: number;
  responseBytesP95: number;
  ttfb: AnalyticsLatencyStats | null;
  total: AnalyticsLatencyStats | null;
  /** False when total time could not be measured separately (some MCP paths). */
  totalMeasured: boolean;
  /** False when sizes were not observable (some MCP paths). */
  bytesMeasured: boolean;
}

/** Totals per group from `GET /v1.0/admin/analytics/breakdown`. */
export interface AnalyticsBreakdownResponse extends AnalyticsWindow {
  rows: AnalyticsBreakdownRow[];
}

/** One bin of a distribution, in the response's unit. */
export interface AnalyticsHistogramBin {
  lowerBound: number;
  upperBound: number;
  count: number;
}

/** A distribution from `GET /v1.0/admin/analytics/histogram` (at most 120 bins). */
export interface AnalyticsHistogramResponse extends AnalyticsWindow {
  measure: AnalyticsHistogramMeasure | null;
  /** `ms` or `bytes`. */
  unit: string;
  count: number;
  bins: AnalyticsHistogramBin[];
}

/** One bucket of a gauge; `sampleCount` 0 means no reading (a gap), not a zero. */
export interface AnalyticsGaugePoint {
  bucketStartUtc: Date | null;
  last: number;
  min: number;
  max: number;
  average: number;
  sampleCount: number;
}

/** Growth estimate for a capacity gauge. */
export interface AnalyticsCapacityProjection {
  growthBytesPerDay: number;
  /** Null when flat or shrinking. */
  projectedFullUtc: Date | null;
}

/** One gauge series. */
export interface AnalyticsGaugeSeries {
  /** The gauge, as the server names it. */
  metric: string;
  /** Protocol, container, or value type; empty when none. */
  dimension: string;
  nodeId: string | null;
  points: AnalyticsGaugePoint[];
  projection: AnalyticsCapacityProjection | null;
}

/** Sampled gauges from `GET /v1.0/admin/analytics/gauges`. */
export interface AnalyticsGaugeResponse extends AnalyticsWindow {
  series: AnalyticsGaugeSeries[];
}

/** Open connections of one protocol on one node. */
export interface AnalyticsConnectionCount {
  protocol: AnalyticsProtocol | null;
  nodeId: string;
  current: number;
  peakLastHour: number;
}

/** RESP connections that share a client library name (`unknown` when not set). */
export interface AnalyticsClientGroup {
  client: string;
  connections: number;
  commandsPerSecond: number;
}

/** The key fields of an analytics model (M24): `key` is null for a binary key. */
export interface AnalyticsKeyFields {
  key: string | null;
  keyBase64: string | null;
  /** The key as bytes: from `keyBase64` when set, else the UTF-8 of `key`; null when neither. */
  keyBytes: Uint8Array | null;
}

/** A multipart upload in progress. */
export interface AnalyticsUploadInfo extends AnalyticsKeyFields {
  uploadId: string;
  containerName: string;
  initiatedUtc: Date | null;
  expiresUtc: Date | null;
  partCount: number;
  stagedBytes: number;
}

/** Capacity read now; mode-specific fields are null in the other mode. */
export interface AnalyticsCapacityNow {
  diskTotalBytes: number | null;
  diskFreeBytes: number | null;
  databaseBytes: number | null;
  memoryLimitBytes: number | null;
  memoryUsedBytes: number | null;
  logicalBytes: number;
  containerCount: number;
  objectCount: number;
}

/** Current state from `GET /v1.0/admin/analytics/live`. */
export interface AnalyticsLiveResponse extends AnalyticsWindow {
  connections: AnalyticsConnectionCount[];
  websocketSubscriptions: number;
  respClients: AnalyticsClientGroup[];
  multipartUploads: AnalyticsUploadInfo[];
  multipartUploadCount: number;
  capacity: AnalyticsCapacityNow;
}

/** One request over `Analytics.SlowRequestThresholdMs`; keys only with `CaptureKeys` on. */
export interface AnalyticsSlowRequest extends AnalyticsKeyFields {
  id: string;
  nodeId: string;
  createdUtc: Date | null;
  protocol: AnalyticsProtocol | null;
  operation: string;
  containerName: string | null;
  statusClass: AnalyticsStatusClass | null;
  statusCode: number;
  ttfbMs: number;
  totalMs: number;
  bytesIn: number;
  bytesOut: number;
  client: string | null;
}

/** Recent slow requests, newest first. */
export interface AnalyticsSlowRequestPage extends AnalyticsWindow {
  entries: AnalyticsSlowRequest[];
}

/** One of the most requested keys; the estimate overstates by at most `errorBound`. */
export interface AnalyticsTopKey extends AnalyticsKeyFields {
  containerName: string;
  estimatedCount: number;
  errorBound: number;
}

/** The most requested keys; `applicable` is false while `Analytics.CaptureKeys` is off. */
export interface AnalyticsTopKeysResponse extends AnalyticsWindow {
  applicable: boolean;
  sampleRate: number;
  keys: AnalyticsTopKey[];
}

/** The `Analytics` settings block (also the catalog's `settings`). */
export interface AnalyticsSettings {
  enabled: boolean;
  flushIntervalSeconds: number;
  sampleIntervalSeconds: number;
  minuteRetentionHours: number;
  quarterHourRetentionDays: number;
  hourRetentionDays: number;
  sixHourRetentionDays: number;
  memoryMaxBytes: number;
  maxSeries: number;
  maxContainers: number;
  recorderStripes: number;
  excludePaths: string[];
  slowRequestThresholdMs: number;
  slowRequestMaxPerMinute: number;
  slowRequestRetentionDays: number;
  captureKeys: boolean;
  keySampleRate: number;
  topKeysPerContainer: number;
  captureClients: boolean;
}

/** An operation seen in the catalog window. */
export interface AnalyticsOperationCount {
  protocol: AnalyticsProtocol | null;
  operation: string;
  count: number;
}

/** One rollup tier. */
export interface AnalyticsTierInfo {
  bucketMinutes: number;
  retentionHours: number;
  oldestBucketUtc: Date | null;
}

/** What analytics holds, from `GET /v1.0/admin/analytics/catalog`. */
export interface AnalyticsCatalog extends AnalyticsWindow {
  enabled: boolean;
  protocols: string[];
  operations: AnalyticsOperationCount[];
  containers: string[];
  tiers: AnalyticsTierInfo[];
  storedBytes: number;
  /** The Memory-mode bound; null in Durable mode. */
  maxBytes: number | null;
  /** Series recorded (the wire field `Series`). */
  seriesCount: number;
  overflowedSeries: number;
  settings: AnalyticsSettings;
}

/** The result of `DELETE /v1.0/admin/analytics?confirm=true`. */
export interface AnalyticsResetResult {
  deletedRows: number;
}

// ---------------------------------------------------------------------------------- mappers

type Wire = Record<string, any>;

function oneOf<T extends string>(values: readonly T[], value: unknown): T | null {
  if (typeof value !== 'string' || !value) return null;
  const lowered = value.toLowerCase();
  return values.find((v) => v.toLowerCase() === lowered) ?? null;
}

function date(value: unknown): Date | null {
  if (typeof value !== 'string' || !value) return null;
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? null : parsed;
}

function num(value: unknown, fallback = 0): number {
  return typeof value === 'number' ? value : fallback;
}

function optNum(value: unknown): number | null {
  return typeof value === 'number' ? value : null;
}

function list(value: unknown): Wire[] {
  return Array.isArray(value) ? value.filter((v) => v && typeof v === 'object') : [];
}

function keyFields(d: Wire): AnalyticsKeyFields {
  const key = typeof d.Key === 'string' ? d.Key : null;
  const keyBase64 = typeof d.KeyBase64 === 'string' && d.KeyBase64 ? d.KeyBase64 : null;
  const keyBytes = keyBase64 != null ? base64ToBytes(keyBase64) : key != null ? new TextEncoder().encode(key) : null;
  return { key, keyBase64, keyBytes };
}

function latencyStats(d: Wire): AnalyticsLatencyStats {
  return {
    averageMs: optNum(d.AverageMs),
    p50Ms: optNum(d.P50Ms),
    p95Ms: optNum(d.P95Ms),
    p99Ms: optNum(d.P99Ms),
    p999Ms: optNum(d.P999Ms),
    maxMs: optNum(d.MaxMs),
  };
}

function window(d: Wire): AnalyticsWindow {
  return {
    mode: typeof d.Mode === 'string' ? d.Mode : null,
    fromUtc: date(d.FromUtc),
    toUtc: date(d.ToUtc),
    bucketMinutes: num(d.BucketMinutes),
    resolution: oneOf(RESOLUTIONS, d.Resolution),
    partial: d.Partial === true,
    nodes: list(d.Nodes).map((n) => ({
      nodeId: n.NodeId ?? '',
      lastFlushUtc: date(n.LastFlushUtc),
      isAlive: n.IsAlive === true,
    })),
  };
}

/** Map a series response. */
export function toAnalyticsSeries(d: Wire): AnalyticsSeriesResponse {
  const t: Wire = d.Totals ?? {};
  return {
    ...window(d),
    metric: oneOf(METRICS, d.Metric),
    latency: oneOf(LATENCY_MEASURES, d.Latency),
    totals: {
      count: num(t.Count),
      errorRate: num(t.ErrorRate),
      peakRequestsPerSecond: num(t.PeakRequestsPerSecond),
      peakBucketStartUtc: date(t.PeakBucketStartUtc),
      bytesIn: num(t.BytesIn),
      bytesOut: num(t.BytesOut),
      ttfbAverageMs: optNum(t.TtfbAverageMs),
      ttfbP50Ms: optNum(t.TtfbP50Ms),
      ttfbP95Ms: optNum(t.TtfbP95Ms),
      ttfbP99Ms: optNum(t.TtfbP99Ms),
      ttfbP999Ms: optNum(t.TtfbP999Ms),
      totalAverageMs: optNum(t.TotalAverageMs),
      totalP50Ms: optNum(t.TotalP50Ms),
      totalP95Ms: optNum(t.TotalP95Ms),
      totalP99Ms: optNum(t.TotalP99Ms),
      totalP999Ms: optNum(t.TotalP999Ms),
      totalMaxMs: optNum(t.TotalMaxMs),
    },
    series: list(d.Series).map((s) => ({
      name: s.Name ?? '',
      protocol: oneOf(PROTOCOLS, s.Protocol),
      operation: s.Operation ?? null,
      containerName: s.ContainerName ?? null,
      nodeId: s.NodeId ?? null,
      statusClass: oneOf(STATUS_CLASSES, s.StatusClass),
      points: list(s.Points).map((p) => ({
        bucketStartUtc: date(p.BucketStartUtc),
        count: num(p.Count),
        successCount: num(p.SuccessCount),
        clientErrorCount: num(p.ClientErrorCount),
        serverErrorCount: num(p.ServerErrorCount),
        errorRate: num(p.ErrorRate),
        requestsPerSecond: num(p.RequestsPerSecond),
        bytesIn: num(p.BytesIn),
        bytesOut: num(p.BytesOut),
        bytesInPerSecond: num(p.BytesInPerSecond),
        bytesOutPerSecond: num(p.BytesOutPerSecond),
        ...latencyStats(p),
        open: p.Open === true,
      })),
    })),
  };
}

/** Map a breakdown response. */
export function toAnalyticsBreakdown(d: Wire): AnalyticsBreakdownResponse {
  return {
    ...window(d),
    rows: list(d.Rows).map((r) => ({
      value: r.Value == null ? null : String(r.Value),
      protocol: oneOf(PROTOCOLS, r.Protocol),
      operation: r.Operation ?? null,
      containerId: r.ContainerId ?? null,
      containerName: r.ContainerName ?? null,
      nodeId: r.NodeId ?? null,
      statusClass: oneOf(STATUS_CLASSES, r.StatusClass),
      count: num(r.Count),
      sharePercent: num(r.SharePercent),
      successCount: num(r.SuccessCount),
      clientErrorCount: num(r.ClientErrorCount),
      serverErrorCount: num(r.ServerErrorCount),
      errorRate: num(r.ErrorRate),
      bytesIn: num(r.BytesIn),
      bytesOut: num(r.BytesOut),
      requestBytesAverage: num(r.RequestBytesAverage),
      requestBytesP95: num(r.RequestBytesP95),
      responseBytesAverage: num(r.ResponseBytesAverage),
      responseBytesP95: num(r.ResponseBytesP95),
      ttfb: r.Ttfb && typeof r.Ttfb === 'object' ? latencyStats(r.Ttfb) : null,
      total: r.Total && typeof r.Total === 'object' ? latencyStats(r.Total) : null,
      totalMeasured: r.TotalMeasured !== false,
      bytesMeasured: r.BytesMeasured !== false,
    })),
  };
}

/** Map a histogram response. */
export function toAnalyticsHistogram(d: Wire): AnalyticsHistogramResponse {
  return {
    ...window(d),
    measure: oneOf(HISTOGRAM_MEASURES, d.Measure),
    unit: d.Unit ?? '',
    count: num(d.Count),
    bins: list(d.Bins).map((b) => ({ lowerBound: num(b.LowerBound), upperBound: num(b.UpperBound), count: num(b.Count) })),
  };
}

/** Map a gauges response. */
export function toAnalyticsGauges(d: Wire): AnalyticsGaugeResponse {
  return {
    ...window(d),
    series: list(d.Series).map((s) => ({
      metric: s.Metric ?? '',
      dimension: s.Dimension ?? '',
      nodeId: s.NodeId ?? null,
      points: list(s.Points).map((p) => ({
        bucketStartUtc: date(p.BucketStartUtc),
        last: num(p.Last),
        min: num(p.Min),
        max: num(p.Max),
        average: num(p.Average),
        sampleCount: num(p.SampleCount),
      })),
      projection:
        s.Projection && typeof s.Projection === 'object'
          ? { growthBytesPerDay: num(s.Projection.GrowthBytesPerDay), projectedFullUtc: date(s.Projection.ProjectedFullUtc) }
          : null,
    })),
  };
}

/** Map a live response. */
export function toAnalyticsLive(d: Wire): AnalyticsLiveResponse {
  const c: Wire = d.Capacity ?? {};
  return {
    ...window(d),
    connections: list(d.Connections).map((x) => ({
      protocol: oneOf(PROTOCOLS, x.Protocol),
      nodeId: x.NodeId ?? '',
      current: num(x.Current),
      peakLastHour: num(x.PeakLastHour),
    })),
    websocketSubscriptions: num(d.WebsocketSubscriptions),
    respClients: list(d.RespClients).map((x) => ({
      client: x.Client ?? '',
      connections: num(x.Connections),
      commandsPerSecond: num(x.CommandsPerSecond),
    })),
    multipartUploads: list(d.MultipartUploads).map((u) => ({
      uploadId: u.UploadId ?? '',
      containerName: u.ContainerName ?? '',
      ...keyFields(u),
      initiatedUtc: date(u.InitiatedUtc),
      expiresUtc: date(u.ExpiresUtc),
      partCount: num(u.PartCount),
      stagedBytes: num(u.StagedBytes),
    })),
    multipartUploadCount: num(d.MultipartUploadCount),
    capacity: {
      diskTotalBytes: optNum(c.DiskTotalBytes),
      diskFreeBytes: optNum(c.DiskFreeBytes),
      databaseBytes: optNum(c.DatabaseBytes),
      memoryLimitBytes: optNum(c.MemoryLimitBytes),
      memoryUsedBytes: optNum(c.MemoryUsedBytes),
      logicalBytes: num(c.LogicalBytes),
      containerCount: num(c.ContainerCount),
      objectCount: num(c.ObjectCount),
    },
  };
}

/** Map a slow-request page. */
export function toAnalyticsSlowRequests(d: Wire): AnalyticsSlowRequestPage {
  return {
    ...window(d),
    entries: list(d.Entries).map((e) => ({
      id: e.Id ?? '',
      nodeId: e.NodeId ?? '',
      createdUtc: date(e.CreatedUtc),
      protocol: oneOf(PROTOCOLS, e.Protocol),
      operation: e.Operation ?? '',
      containerName: e.ContainerName ?? null,
      ...keyFields(e),
      statusClass: oneOf(STATUS_CLASSES, e.StatusClass),
      statusCode: num(e.StatusCode),
      ttfbMs: num(e.TtfbMs),
      totalMs: num(e.TotalMs),
      bytesIn: num(e.BytesIn),
      bytesOut: num(e.BytesOut),
      client: e.Client ?? null,
    })),
  };
}

/** Map a top-keys response. */
export function toAnalyticsTopKeys(d: Wire): AnalyticsTopKeysResponse {
  return {
    ...window(d),
    applicable: d.Applicable !== false,
    sampleRate: num(d.SampleRate),
    keys: list(d.Keys).map((k) => ({
      containerName: k.ContainerName ?? '',
      ...keyFields(k),
      estimatedCount: num(k.EstimatedCount),
      errorBound: num(k.ErrorBound),
    })),
  };
}

/** Map the `Analytics` settings block; absent fields keep the server's defaults. */
export function toAnalyticsSettings(value: unknown): AnalyticsSettings {
  const s: Wire = value && typeof value === 'object' ? (value as Wire) : {};
  return {
    enabled: s.Enabled ?? true,
    flushIntervalSeconds: s.FlushIntervalSeconds ?? 15,
    sampleIntervalSeconds: s.SampleIntervalSeconds ?? 60,
    minuteRetentionHours: s.MinuteRetentionHours ?? 26,
    quarterHourRetentionDays: s.QuarterHourRetentionDays ?? 8,
    hourRetentionDays: s.HourRetentionDays ?? 35,
    sixHourRetentionDays: s.SixHourRetentionDays ?? 90,
    memoryMaxBytes: s.MemoryMaxBytes ?? 67108864,
    maxSeries: s.MaxSeries ?? 2000,
    maxContainers: s.MaxContainers ?? 500,
    recorderStripes: s.RecorderStripes ?? 0,
    excludePaths: Array.isArray(s.ExcludePaths) ? s.ExcludePaths : ['/v1.0/admin/analytics*'],
    slowRequestThresholdMs: s.SlowRequestThresholdMs ?? 100,
    slowRequestMaxPerMinute: s.SlowRequestMaxPerMinute ?? 60,
    slowRequestRetentionDays: s.SlowRequestRetentionDays ?? 7,
    captureKeys: s.CaptureKeys ?? true,
    keySampleRate: s.KeySampleRate ?? 100,
    topKeysPerContainer: s.TopKeysPerContainer ?? 32,
    captureClients: s.CaptureClients ?? true,
  };
}

/** Map a catalog. */
export function toAnalyticsCatalog(d: Wire): AnalyticsCatalog {
  const containers: string[] = [];
  for (const c of Array.isArray(d.Containers) ? d.Containers : []) {
    if (typeof c === 'string') containers.push(c);
    else if (c && typeof c === 'object' && (c.Name || c.ContainerName)) containers.push(c.Name ?? c.ContainerName);
  }
  return {
    ...window(d),
    enabled: d.Enabled === true,
    protocols: Array.isArray(d.Protocols) ? d.Protocols.map(String) : [],
    operations: list(d.Operations).map((o) => ({
      protocol: oneOf(PROTOCOLS, o.Protocol),
      operation: o.Operation ?? '',
      count: num(o.Count),
    })),
    containers,
    tiers: list(d.Tiers).map((t) => ({
      bucketMinutes: num(t.BucketMinutes),
      retentionHours: num(t.RetentionHours),
      oldestBucketUtc: date(t.OldestBucketUtc),
    })),
    storedBytes: num(d.StoredBytes),
    maxBytes: optNum(d.MaxBytes),
    seriesCount: num(d.Series),
    overflowedSeries: num(d.OverflowedSeries),
    settings: toAnalyticsSettings(d.Settings),
  };
}

/** Map a reset result. */
export function toAnalyticsReset(d: Wire): AnalyticsResetResult {
  return { deletedRows: num(d?.DeletedRows) };
}

/** Flat settings-update names for the Analytics block (M25.8), camelCase to wire. */
export const analyticsSettingsUpdateNames = {
  analyticsEnabled: 'AnalyticsEnabled',
  analyticsFlushIntervalSeconds: 'AnalyticsFlushIntervalSeconds',
  analyticsSampleIntervalSeconds: 'AnalyticsSampleIntervalSeconds',
  analyticsMinuteRetentionHours: 'AnalyticsMinuteRetentionHours',
  analyticsQuarterHourRetentionDays: 'AnalyticsQuarterHourRetentionDays',
  analyticsHourRetentionDays: 'AnalyticsHourRetentionDays',
  analyticsSixHourRetentionDays: 'AnalyticsSixHourRetentionDays',
  analyticsMemoryMaxBytes: 'AnalyticsMemoryMaxBytes',
  analyticsMaxSeries: 'AnalyticsMaxSeries',
  analyticsMaxContainers: 'AnalyticsMaxContainers',
  analyticsRecorderStripes: 'AnalyticsRecorderStripes',
  analyticsExcludePaths: 'AnalyticsExcludePaths',
  analyticsSlowRequestThresholdMs: 'AnalyticsSlowRequestThresholdMs',
  analyticsSlowRequestMaxPerMinute: 'AnalyticsSlowRequestMaxPerMinute',
  analyticsSlowRequestRetentionDays: 'AnalyticsSlowRequestRetentionDays',
  analyticsCaptureKeys: 'AnalyticsCaptureKeys',
  analyticsKeySampleRate: 'AnalyticsKeySampleRate',
  analyticsTopKeysPerContainer: 'AnalyticsTopKeysPerContainer',
  analyticsCaptureClients: 'AnalyticsCaptureClients',
} as const;

/** The flat Analytics fields of a settings update; only the fields that are set are sent. */
export interface AnalyticsSettingsUpdate {
  analyticsEnabled?: boolean;
  analyticsFlushIntervalSeconds?: number;
  analyticsSampleIntervalSeconds?: number;
  analyticsMinuteRetentionHours?: number;
  analyticsQuarterHourRetentionDays?: number;
  analyticsHourRetentionDays?: number;
  analyticsSixHourRetentionDays?: number;
  analyticsMemoryMaxBytes?: number;
  analyticsMaxSeries?: number;
  analyticsMaxContainers?: number;
  analyticsRecorderStripes?: number;
  analyticsExcludePaths?: string[];
  analyticsSlowRequestThresholdMs?: number;
  analyticsSlowRequestMaxPerMinute?: number;
  analyticsSlowRequestRetentionDays?: number;
  analyticsCaptureKeys?: boolean;
  analyticsKeySampleRate?: number;
  analyticsTopKeysPerContainer?: number;
  analyticsCaptureClients?: boolean;
}

// ---------------------------------------------------------------------------------- request factories

/** Read a time series. */
export function seriesRequest(metric: AnalyticsMetric, query?: AnalyticsQuery): AnalyticsRequest {
  return { view: 'Series', query: { ...query }, metric };
}

/** Read totals per group; `groupBy` overrides `query.groupBy`. */
export function breakdownRequest(
  groupBy: AnalyticsGroupBy,
  query?: AnalyticsQuery,
  orderBy?: AnalyticsOrderBy,
  limit?: number,
): AnalyticsRequest {
  return { view: 'Breakdown', query: { ...query, groupBy }, orderBy, limit };
}

/** Read a distribution. */
export function histogramRequest(measure: AnalyticsHistogramMeasure, query?: AnalyticsQuery): AnalyticsRequest {
  return { view: 'Histogram', query: { ...query }, measure };
}

/** Read sampled gauges; at least one. */
export function gaugesRequest(metrics: AnalyticsGauge | AnalyticsGauge[], query?: AnalyticsQuery): AnalyticsRequest {
  const gauges = Array.isArray(metrics) ? [...metrics] : [metrics];
  if (gauges.length === 0) throw new Error('Name at least one gauge.');
  return { view: 'Gauges', query: { ...query }, gauges };
}

/** Read the current state. */
export function liveRequest(maxUploads?: number): AnalyticsRequest {
  return { view: 'Live', maxUploads };
}

/** Read recent slow requests. */
export function slowRequestsRequest(limit?: number, query?: AnalyticsQuery): AnalyticsRequest {
  return { view: 'SlowRequests', query: { ...query }, limit };
}

/** Read the most requested keys; `container` overrides `query.container` when set. */
export function topKeysRequest(container?: string, limit?: number, query?: AnalyticsQuery): AnalyticsRequest {
  return { view: 'TopKeys', query: { ...query, ...(container ? { container } : {}) }, limit };
}

/** Read the catalog. */
export function catalogRequest(query?: AnalyticsQuery): AnalyticsRequest {
  return { view: 'Catalog', query: { ...query } };
}
