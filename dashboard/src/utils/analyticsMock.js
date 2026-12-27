/**
 * Mock data layer for `/v1.0/admin/analytics` (M25.6), shaped exactly like the contract.
 *
 * Two users: the vitest suites, which answer their routed fetch with it, and the dev-only mock mode
 * (`localStorage['pepperx.analyticsMock']`, `?analyticsMock=1`, or `VITE_PEPPERX_ANALYTICS_MOCK=1`),
 * which lets the Analytics page be exercised against a node that does not have the routes yet. The
 * production build never imports this file: `ApiClient` loads it behind `import.meta.env.DEV`.
 *
 * Values are deterministic per bucket (a hash of the series and the bucket time), so an auto refresh
 * redraws the same history and only the open bucket moves.
 */

import { BUCKET_MINUTES, PROTOCOLS, OTHER_GROUP, bucketForWindow, resolutionFor } from './analytics.js';

const RANGE_BUCKET = { hour: 1, day: 15, week: 60, month: 360, ninetyDays: 360 };
const RANGE_HOURS = { hour: 1, day: 24, week: 168, month: 720, ninetyDays: 2160 };

/** Requests per minute per protocol at the daily mean. */
const BASE_RATE = { Rest: 42, S3: 16, Resp: 480, Websocket: 12, McpHttp: 3, McpTcp: 1.2, Nfs: 60, Smb: 8 };
/** Median total latency per protocol, in milliseconds. */
const BASE_LATENCY = { Rest: 3.1, S3: 6.4, Resp: 0.16, Websocket: 1.3, McpHttp: 9.5, McpTcp: 5.2, Nfs: 1.8, Smb: 2.4 };
const TTFB_SHARE = { Rest: 0.72, S3: 0.55, Resp: 0.62, Websocket: 0.8, McpHttp: 1, McpTcp: 1, Nfs: 0.9, Smb: 0.9 };
const BYTES_IN = { Rest: 2300, S3: 71000, Resp: 96, Websocket: 420, McpHttp: 900, McpTcp: 760, Nfs: 28000, Smb: 32000 };
const BYTES_OUT = { Rest: 5200, S3: 48000, Resp: 210, Websocket: 610, McpHttp: 2100, McpTcp: 1500, Nfs: 36000, Smb: 41000 };
const CLIENT_ERROR = { Rest: 0.031, S3: 0.012, Resp: 0.006, Websocket: 0.01, McpHttp: 0.02, McpTcp: 0.015, Nfs: 0.02, Smb: 0.008 };
const SERVER_ERROR = { Rest: 0.002, S3: 0.004, Resp: 0.0004, Websocket: 0.001, McpHttp: 0.003, McpTcp: 0.002, Nfs: 0.001, Smb: 0.001 };

export const MOCK_OPERATIONS = {
  Rest: [
    'GET /v1.0/containers/{container}/object',
    'PUT /v1.0/containers/{container}/object',
    'DELETE /v1.0/containers/{container}/object',
    'POST /v1.0/containers/{container}/enumerate',
    'GET /v1.0/admin/stats',
  ],
  // The operations S3_IMPROVEMENTS_PLAN.md added (S16, S20, S25.1) follow the older ones with the smallest weight:
  // part reads (`ObjectReadPart`, `ObjectExistsPart`), and the names a request refused before its operation runs is
  // recorded under (`CreateMultipartUpload`, `ObjectWriteTagging`, `UploadPart`, `PostObject`, not S3Server's
  // `ObjectCreateMultipartUpload`, `ObjectWriteTags`, `ObjectUploadPart`, `ObjectPost`).
  S3: [
    'ObjectRead', 'ObjectWrite', 'UploadPart', 'CompleteMultipartUpload', 'ListObjectsV2', 'ListObjectVersions', 'GetBucketVersioning',
    'PostObject', 'GetObjectAcl', 'GetBucketAcl', 'PutObjectAcl', 'GetBucketOwnershipControls',
    'ObjectReadPart', 'ObjectExistsPart', 'CreateMultipartUpload', 'ObjectWriteTagging',
  ],
  Resp: ['GET', 'SET', 'HGET', 'HSET', 'LPUSH', 'XADD', 'ZADD', 'EXPIRE', 'CONFIG|GET'],
  Websocket: ['ReadObject', 'WriteObject', 'Subscribe'],
  McpHttp: ['pepperx_read_object', 'pepperx_write_object'],
  McpTcp: ['pepperx_search'],
  Nfs: ['GETATTR', 'LOOKUP', 'READ', 'WRITE', 'READDIR', 'COMMIT', 'OPEN', 'CLOSE', 'LOCK'],
  Smb: ['READ', 'WRITE', 'CREATE', 'CLOSE', 'QUERY_INFO', 'QUERY_DIRECTORY', 'SET_INFO', 'FLUSH', 'DELETE', 'IOCTL'],
};

const OPERATION_WEIGHTS = [0.46, 0.27, 0.12, 0.09, 0.06, 0.05, 0.04, 0.03, 0.02];
const RESP_FAMILY = {
  GET: '@string', SET: '@string', HGET: '@hash', HSET: '@hash', LPUSH: '@list', XADD: '@stream',
  ZADD: '@sortedset', EXPIRE: '@keyspace', 'CONFIG|GET': '@admin',
};

export const MOCK_CONTAINERS = ['telemetry', 'sessions', 'media', 'orders', 'resp0', 'audit', 'thumbnails', 'cache', 'archive', 'scratch'];
const CONTAINER_WEIGHTS = [0.31, 0.22, 0.14, 0.1, 0.08, 0.05, 0.04, 0.03, 0.02, 0.01];
const VALUE_TYPES = ['String', 'Hash', 'List', 'Set', 'SortedSet', 'Stream', 'Json'];

function nodesFor(mode) {
  return mode === 'Memory' ? ['memory-1'] : ['node-a', 'node-b', 'node-c'];
}

/** Display names, and the node that has stopped flushing (not live) for its last two hours. */
const NODE_NAMES = { 'memory-1': 'memory-1', 'node-a': 'pepperx-a', 'node-b': 'pepperx-b', 'node-c': 'pepperx-c' };
const NOT_LIVE = 'node-c';
const NOT_LIVE_FOR_MS = 2 * 3_600_000;
/** Each node's disk usage relative to the base level, so the per-node charts differ. */
const NODE_DISK = { 'node-a': 1, 'node-b': 0.72, 'node-c': 1.3 };

/** Gauges sampled once for the cluster (M25.5 scope), which a node filter does not narrow. */
const CLUSTER_GAUGES = new Set([
  'MultipartUploadsActive', 'MultipartStagedBytes', 'ContainerCount', 'ObjectCount', 'ContainerObjects', 'ContainerBytes', 'ContainerNoncurrentVersions', 'ContainerNoncurrentBytes', 'ContainerDeleteMarkers', 'KeysByType', 'DatabaseBytes',
]);

/** The share of client errors that are 404s, so `excludeStatus=404` and the status code table agree. */
const NOT_FOUND_SHARE = 0.63;

/** Error kinds (`groupBy=errorKind`): RESP error prefixes and S3 error codes, with their share. */
const ERROR_KINDS = {
  Resp: [['WRONGTYPE', 0.52], ['ERR', 0.31], ['NOSCRIPT', 0.09], ['OOM', 0.05], ['BUSYGROUP', 0.03]],
  // With the S3 plan's codes (S23.6): conditional, integrity, metadata, compatibility, and signature failures.
  S3: [
    ['NoSuchKey', 0.4], ['AccessDenied', 0.11], ['PreconditionFailed', 0.08], ['NoSuchUpload', 0.07], ['NoSuchVersion', 0.05],
    ['InvalidRange', 0.04], ['BadDigest', 0.04], ['SignatureDoesNotMatch', 0.04], ['ConditionalRequestConflict', 0.03],
    ['InvalidDigest', 0.02], ['MetadataTooLarge', 0.02], ['AccessControlListNotSupported', 0.02], ['InvalidStorageClass', 0.02],
    ['SlowDown', 0.02], ['MethodNotAllowed', 0.02], ['IllegalVersioningConfigurationException', 0.02],
  ],
};

/** Status codes (`groupBy=statusCode`) with their share of requests; `304` is a conditional read that held. */
const STATUS_CODES = [['200', 0.8], ['201', 0.06], ['204', 0.04], ['304', 0.02], ['404', 0.045], ['409', 0.012], ['400', 0.01], ['412', 0.004], ['500', 0.002], ['503', 0.001]];

/** A stable pseudo-random number in [0, 1) for a string seed. */
export function noise(seed) {
  let hash = 2166136261;
  for (let index = 0; index < seed.length; index += 1) {
    hash ^= seed.charCodeAt(index);
    hash = Math.imul(hash, 16777619);
  }
  hash ^= hash >>> 13;
  hash = Math.imul(hash, 0x5bd1e995);
  hash ^= hash >>> 15;
  return (hash >>> 0) / 4294967296;
}

/** Daily traffic shape: busy in the UTC afternoon, quiet at night, with a short spike every day. */
function diurnal(ms) {
  const hour = (ms / 3_600_000) % 24;
  const wave = 0.65 + 0.45 * Math.sin(((hour - 8) / 24) * 2 * Math.PI);
  const spike = hour >= 14 && hour < 14.5 ? 1.8 : 1;
  return Math.max(0.15, wave) * spike;
}

function parseQuery(query) {
  const value = (name) => query.get(name) || '';
  const csv = (name) => value(name).split(',').map((entry) => entry.trim()).filter(Boolean);
  return {
    range: value('range') || 'day',
    fromUtc: value('fromUtc'),
    toUtc: value('toUtc'),
    bucketMinutes: Number(value('bucketMinutes')) || null,
    protocols: csv('protocol'),
    operations: csv('operation'),
    container: value('container'),
    node: value('node'),
    statusClass: value('statusClass'),
    excludeStatus: csv('excludeStatus'),
    groupBy: value('groupBy') || 'none',
    top: Math.min(50, Math.max(1, Number(value('top')) || 8)),
    latency: value('latency') === 'ttfb' ? 'ttfb' : 'total',
    metric: value('metric'),
    measure: value('measure'),
    orderBy: value('orderBy') || 'count',
    limit: Math.max(1, Number(value('limit')) || 50),
    maxUploads: value('maxUploads'),
  };
}

/** The aligned window and its buckets, as the server would answer it. */
function windowOf(params, now) {
  let toMs = now;
  let fromMs;
  let bucket;
  if (params.fromUtc && params.toUtc) {
    fromMs = new Date(params.fromUtc).getTime();
    toMs = Math.min(now, new Date(params.toUtc).getTime());
    bucket = params.bucketMinutes || bucketForWindow(fromMs, toMs);
  } else {
    // A preset range has a fixed point count (60, 96, 168, 120): the open bucket is the last one.
    const hours = RANGE_HOURS[params.range] ?? 24;
    bucket = params.bucketMinutes || RANGE_BUCKET[params.range] || 15;
    const presetStep = bucket * 60_000;
    fromMs = Math.floor(now / presetStep) * presetStep - (Math.round((hours * 60) / bucket) - 1) * presetStep;
  }
  if (!BUCKET_MINUTES.includes(bucket)) bucket = 15;
  const step = bucket * 60_000;
  const first = Math.floor(fromMs / step) * step;
  const last = Math.floor((toMs - 1) / step) * step;
  const buckets = [];
  for (let time = first; time <= last; time += step) buckets.push(time);
  return { fromMs: first, toMs: last + step, bucket, step, buckets, openBucket: Math.floor(now / step) * step };
}

function envelope(window, mode, scenario, now) {
  const nodes = nodesFor(mode).map((nodeId, index) => ({
    NodeId: nodeId,
    LastFlushUtc: new Date(Math.floor(now / 60_000) * 60_000 - index * 60_000 - (nodeId === NOT_LIVE ? NOT_LIVE_FOR_MS : 0)).toISOString(),
    IsAlive: nodeId !== NOT_LIVE,
  }));
  return {
    Mode: mode,
    FromUtc: new Date(window.fromMs).toISOString(),
    ToUtc: new Date(window.toMs).toISOString(),
    BucketMinutes: window.bucket,
    BucketSeconds: window.bucket * 60,
    Resolution: resolutionFor(window.bucket),
    Partial: scenario === 'partial',
    Nodes: nodes,
  };
}

/** Every (protocol, operation, container, node, statusClass) cell the filters keep, with its share. */
function cells(params, mode) {
  const protocols = params.protocols.length ? PROTOCOLS.filter((protocol) => params.protocols.includes(protocol)) : PROTOCOLS;
  const nodes = nodesFor(mode).filter((node) => !params.node || node === params.node);
  const result = [];
  for (const protocol of protocols) {
    const operations = MOCK_OPERATIONS[protocol].filter(
      (operation) => !params.operations.length || params.operations.some((wanted) => wanted.toLowerCase() === operation.toLowerCase()),
    );
    operations.forEach((operation) => {
      const opWeight = OPERATION_WEIGHTS[MOCK_OPERATIONS[protocol].indexOf(operation)] ?? 0.02;
      const containers = params.container ? [params.container] : [null];
      for (const container of containers) {
        const containerIndex = container ? Math.max(0, MOCK_CONTAINERS.indexOf(container)) : -1;
        const containerWeight = container ? CONTAINER_WEIGHTS[containerIndex] ?? 0.01 : 1;
        for (const node of nodes) {
          result.push({ protocol, operation, container, node, weight: opWeight * containerWeight / nodesFor(mode).length });
        }
      }
    });
  }
  return result;
}

/** One cell's raw numbers for one bucket. */
function cellBucket(cell, bucketMs, bucket, scenario, now, openBucket) {
  if (scenario === 'empty' || scenario === 'disabled') {
    return { count: 0, client: 0, server: 0, bytesIn: 0, bytesOut: 0, latencyScale: 1 };
  }
  const seed = `${cell.protocol}|${cell.operation}|${cell.node}|${cell.container ?? ''}|${bucketMs}`;
  const elapsed = bucketMs === openBucket ? Math.max(0.05, (now - bucketMs) / (bucket * 60_000)) : 1;
  const rate = BASE_RATE[cell.protocol] * cell.weight * diurnal(bucketMs) * (0.8 + 0.4 * noise(seed));
  const count = Math.round(rate * bucket * elapsed);
  const spike = noise(`${seed}|err`) > 0.97 ? 6 : 1;
  const client = Math.round(count * CLIENT_ERROR[cell.protocol] * spike * (0.5 + noise(`${seed}|c`)));
  const server = Math.round(count * SERVER_ERROR[cell.protocol] * spike * (0.5 + noise(`${seed}|s`)));
  const bytesIn = Math.round(count * BYTES_IN[cell.protocol] * (0.6 + 0.8 * noise(`${seed}|in`)));
  const bytesOut = Math.round(count * BYTES_OUT[cell.protocol] * (0.6 + 0.8 * noise(`${seed}|out`)));
  const latencyScale = (0.8 + 0.5 * noise(`${seed}|lat`)) * (diurnal(bucketMs) > 1.2 ? 1.6 : 1);
  return { count, client, server, bytesIn, bytesOut, latencyScale };
}

function latencyStats(protocol, scale, ttfb) {
  const base = BASE_LATENCY[protocol] * scale * (ttfb ? TTFB_SHARE[protocol] : 1);
  return {
    AverageMs: base * 1.32,
    P50Ms: base,
    P95Ms: base * 2.7,
    P99Ms: base * 4.9,
    P999Ms: base * 9.1,
    MaxMs: base * 15.3,
  };
}

/** Merge latency stats weighted by count (an approximation of the server's histogram merge). */
function mergeLatency(parts) {
  const total = parts.reduce((sum, part) => sum + part.count, 0);
  if (total === 0) return { AverageMs: null, P50Ms: null, P95Ms: null, P99Ms: null, P999Ms: null, MaxMs: null };
  const merged = {};
  for (const field of ['AverageMs', 'P50Ms', 'P95Ms', 'P99Ms', 'P999Ms']) {
    merged[field] = parts.reduce((sum, part) => sum + part.stats[field] * part.count, 0) / total;
  }
  merged.MaxMs = Math.max(...parts.filter((part) => part.count > 0).map((part) => part.stats.MaxMs));
  return merged;
}

function groupKey(cell, groupBy, statusClass) {
  switch (groupBy) {
    case 'protocol':
      return cell.protocol;
    case 'operation':
      return cell.operation;
    case 'container':
      return cell.container ?? MOCK_CONTAINERS[Math.floor(noise(cell.operation + cell.protocol) * 6)];
    case 'node':
      return cell.node;
    case 'statusClass':
      return statusClass;
    case 'commandFamily':
      return cell.protocol === 'Resp' ? RESP_FAMILY[cell.operation] ?? '@other' : null;
    default:
      return '';
  }
}

function seriesFields(groupBy, name) {
  return {
    Name: name || 'all',
    Value: name || null,
    Protocol: groupBy === 'protocol' ? name : null,
    Operation: groupBy === 'operation' ? name : null,
    ContainerName: groupBy === 'container' ? name : null,
    NodeId: groupBy === 'node' ? name : null,
    StatusClass: groupBy === 'statusClass' ? name : null,
  };
}

/**
 * Status filters, applied to a cell before aggregation as the server applies them: `excludeStatus=404`
 * drops the 404s (a fixed share of client errors), `statusClass` keeps one class.
 */
function filterStatus(part, params) {
  let result = part;
  if (params.excludeStatus.includes('404') && part.client > 0) {
    const notFound = Math.round(part.client * NOT_FOUND_SHARE);
    const keep = part.count ? (part.count - notFound) / part.count : 1;
    result = {
      ...part,
      count: part.count - notFound,
      client: part.client - notFound,
      bytesIn: Math.round(part.bytesIn * keep),
      bytesOut: Math.round(part.bytesOut * keep),
    };
  }
  if (params.statusClass) {
    const success = result.count - result.client - result.server;
    const kept = params.statusClass === 'ClientError' ? result.client : params.statusClass === 'ServerError' ? result.server : success;
    const share = result.count ? kept / result.count : 0;
    result = {
      ...result,
      count: kept,
      client: params.statusClass === 'ClientError' ? kept : 0,
      server: params.statusClass === 'ServerError' ? kept : 0,
      bytesIn: Math.round(result.bytesIn * share),
      bytesOut: Math.round(result.bytesOut * share),
    };
  }
  return result;
}

/** Accumulate cells into groups per bucket. */
function accumulate(params, mode, window, scenario, now) {
  const groups = new Map();
  const add = (name, bucketMs, part, cell) => {
    if (!groups.has(name)) groups.set(name, new Map());
    const buckets = groups.get(name);
    if (!buckets.has(bucketMs)) buckets.set(bucketMs, { count: 0, success: 0, client: 0, server: 0, bytesIn: 0, bytesOut: 0, latency: [] });
    const entry = buckets.get(bucketMs);
    entry.count += part.count;
    entry.client += part.client;
    entry.server += part.server;
    entry.success += part.count - part.client - part.server;
    entry.bytesIn += part.bytesIn;
    entry.bytesOut += part.bytesOut;
    entry.latency.push({ count: part.count, protocol: cell.protocol, scale: part.latencyScale });
  };

  for (const cell of cells(params, mode)) {
    for (const bucketMs of window.buckets) {
      const part = filterStatus(cellBucket(cell, bucketMs, window.bucket, scenario, now, window.openBucket), params);
      if (params.groupBy === 'statusClass') {
        const success = part.count - part.client - part.server;
        add('Success', bucketMs, { ...part, count: success, client: 0, server: 0 }, cell);
        add('ClientError', bucketMs, { ...part, count: part.client, client: part.client, server: 0 }, cell);
        add('ServerError', bucketMs, { ...part, count: part.server, client: 0, server: part.server }, cell);
        continue;
      }
      const name = groupKey(cell, params.groupBy);
      if (name === null) continue;
      add(name, bucketMs, part, cell);
    }
  }
  return groups;
}

/** Keep the `top` groups by count and merge the rest into `(other)`, so groups sum to the total. */
function topGroups(groups, top) {
  const ranked = [...groups.entries()]
    .map(([name, buckets]) => [name, buckets, [...buckets.values()].reduce((sum, entry) => sum + entry.count, 0)])
    .sort((a, b) => b[2] - a[2]);
  if (ranked.length <= top) return ranked.map(([name, buckets]) => [name, buckets]);
  const kept = ranked.slice(0, top).map(([name, buckets]) => [name, buckets]);
  const other = new Map();
  for (const [, buckets] of ranked.slice(top)) {
    for (const [bucketMs, entry] of buckets) {
      if (!other.has(bucketMs)) other.set(bucketMs, { count: 0, success: 0, client: 0, server: 0, bytesIn: 0, bytesOut: 0, latency: [] });
      const target = other.get(bucketMs);
      for (const field of ['count', 'success', 'client', 'server', 'bytesIn', 'bytesOut']) target[field] += entry[field];
      target.latency.push(...entry.latency);
    }
  }
  kept.push([OTHER_GROUP, other]);
  return kept;
}

function toPoint(bucketMs, entry, window, metric, ttfb) {
  const seconds = window.bucket * 60;
  const count = entry?.count ?? 0;
  const point = {
    BucketStartUtc: new Date(bucketMs).toISOString(),
    Count: count,
    SuccessCount: entry?.success ?? 0,
    ClientErrorCount: entry?.client ?? 0,
    ServerErrorCount: entry?.server ?? 0,
    ErrorRate: count ? ((entry.client + entry.server) / count) : 0,
    RequestsPerSecond: count / seconds,
    BytesIn: entry?.bytesIn ?? 0,
    BytesOut: entry?.bytesOut ?? 0,
    BytesInPerSecond: (entry?.bytesIn ?? 0) / seconds,
    BytesOutPerSecond: (entry?.bytesOut ?? 0) / seconds,
    Open: bucketMs === window.openBucket,
  };
  if (metric === 'latency') {
    const parts = (entry?.latency ?? []).map((part) => ({
      count: part.count,
      stats: latencyStats(part.protocol, part.scale, ttfb),
    }));
    Object.assign(point, count ? mergeLatency(parts) : mergeLatency([]));
  }
  return point;
}

function summaryOf(points, latencyParts) {
  const count = points.reduce((sum, point) => sum + point.Count, 0);
  const errors = points.reduce((sum, point) => sum + point.ClientErrorCount + point.ServerErrorCount, 0);
  const peakIndex = points.reduce((best, point, index) => (point.RequestsPerSecond > (points[best]?.RequestsPerSecond ?? -1) ? index : best), 0);
  const ttfb = mergeLatency(latencyParts.map((part) => ({ count: part.count, stats: latencyStats(part.protocol, part.scale, true) })));
  const total = mergeLatency(latencyParts.map((part) => ({ count: part.count, stats: latencyStats(part.protocol, part.scale, false) })));
  return {
    Count: count,
    ErrorRate: count ? errors / count : 0,
    PeakRequestsPerSecond: points[peakIndex]?.RequestsPerSecond ?? 0,
    PeakBucketStartUtc: points[peakIndex]?.BucketStartUtc ?? null,
    BytesIn: points.reduce((sum, point) => sum + point.BytesIn, 0),
    BytesOut: points.reduce((sum, point) => sum + point.BytesOut, 0),
    TtfbAverageMs: ttfb.AverageMs,
    TtfbP50Ms: ttfb.P50Ms,
    TtfbP95Ms: ttfb.P95Ms,
    TtfbP99Ms: ttfb.P99Ms,
    TtfbP999Ms: ttfb.P999Ms,
    TotalAverageMs: total.AverageMs,
    TotalP50Ms: total.P50Ms,
    TotalP95Ms: total.P95Ms,
    TotalP99Ms: total.P99Ms,
    TotalP999Ms: total.P999Ms,
    TotalMaxMs: total.MaxMs,
  };
}

function seriesResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  const metric = ['requests', 'errors', 'latency', 'throughput'].includes(params.metric) ? params.metric : 'requests';
  const ttfb = params.latency === 'ttfb';
  const groups = topGroups(accumulate(params, mode, window, scenario, now), params.top);
  const series = groups.map(([name, buckets]) => ({
    ...seriesFields(params.groupBy, params.groupBy === 'none' ? '' : name),
    Points: window.buckets.map((bucketMs) => toPoint(bucketMs, buckets.get(bucketMs), window, metric, ttfb)),
  }));
  const totalsGroups = params.groupBy === 'none' ? groups : topGroups(accumulate({ ...params, groupBy: 'none' }, mode, window, scenario, now), 1);
  const totalBuckets = totalsGroups[0]?.[1] ?? new Map();
  const totalPoints = window.buckets.map((bucketMs) => toPoint(bucketMs, totalBuckets.get(bucketMs), window, 'requests', false));
  const latencyParts = [...totalBuckets.values()].flatMap((entry) => entry.latency);
  return {
    ...envelope(window, mode, scenario, now),
    Metric: metric,
    Latency: params.latency,
    Totals: summaryOf(totalPoints, latencyParts),
    Series: scenario === 'empty' || scenario === 'disabled' ? series.slice(0, 1) : series,
  };
}

function breakdownResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  if (params.groupBy === 'errorKind') {
    // Error kinds exist for RESP and S3 only; each protocol's errors are split by its kinds.
    const byProtocol = accumulate({ ...params, groupBy: 'protocol' }, mode, window, scenario, now);
    const counts = new Map();
    for (const [protocol, kinds] of Object.entries(ERROR_KINDS)) {
      const errors = [...(byProtocol.get(protocol)?.values() ?? [])].reduce((sum, entry) => sum + entry.client + entry.server, 0);
      for (const [kind, share] of kinds) counts.set(kind, (counts.get(kind) ?? 0) + Math.round(errors * share));
    }
    const rows = [...counts.entries()].filter(([, count]) => count > 0).sort((a, b) => b[1] - a[1]).map(([value, count]) => ({ Value: value, Count: count }));
    return { ...envelope(window, mode, scenario, now), Rows: rows.slice(0, Math.min(params.limit, 50)) };
  }
  if (params.groupBy === 'statusCode' || params.groupBy === 'client') {
    const values = params.groupBy === 'client'
      ? [['redis-py', 0.41], ['go-redis', 0.27], ['Jedis', 0.12], ['curl', 0.08], ['PepperX.Sdk', 0.07], ['unknown', 0.05]]
      : STATUS_CODES;
    const groups = accumulate({ ...params, groupBy: 'none' }, mode, window, scenario, now);
    const total = [...(groups.get('')?.values() ?? [])].reduce((sum, entry) => sum + entry.count, 0);
    return {
      ...envelope(window, mode, scenario, now),
      Rows: total === 0 ? [] : values.map(([value, share]) => ({ Value: value, Count: Math.round(total * share) })),
    };
  }
  const groups = accumulate(params, mode, window, scenario, now);
  const grandTotal = [...groups.values()].reduce((sum, buckets) => sum + [...buckets.values()].reduce((inner, entry) => inner + entry.count, 0), 0);
  let rows = [...groups.entries()].map(([name, buckets]) => {
    const entries = [...buckets.values()];
    const count = entries.reduce((sum, entry) => sum + entry.count, 0);
    const client = entries.reduce((sum, entry) => sum + entry.client, 0);
    const server = entries.reduce((sum, entry) => sum + entry.server, 0);
    const bytesIn = entries.reduce((sum, entry) => sum + entry.bytesIn, 0);
    const bytesOut = entries.reduce((sum, entry) => sum + entry.bytesOut, 0);
    const parts = entries.flatMap((entry) => entry.latency);
    const protocol = parts[0]?.protocol ?? 'Rest';
    const isMcp = protocol === 'McpHttp' || protocol === 'McpTcp';
    return {
      Value: name,
      Protocol: params.groupBy === 'protocol' || params.groupBy === 'operation' || params.groupBy === 'commandFamily' ? protocol : null,
      Operation: params.groupBy === 'operation' ? name : null,
      ContainerName: params.groupBy === 'container' ? name : null,
      NodeId: params.groupBy === 'node' ? name : null,
      StatusClass: params.groupBy === 'statusClass' ? name : null,
      Count: count,
      SharePercent: grandTotal ? (count / grandTotal) * 100 : 0,
      ClientErrorCount: client,
      ServerErrorCount: server,
      ErrorRate: count ? (client + server) / count : 0,
      BytesIn: bytesIn,
      BytesOut: bytesOut,
      RequestBytesAverage: count ? bytesIn / count : null,
      RequestBytesP95: count ? (bytesIn / count) * 2.4 : null,
      ResponseBytesAverage: count ? bytesOut / count : null,
      ResponseBytesP95: count ? (bytesOut / count) * 2.9 : null,
      Ttfb: mergeLatency(parts.map((part) => ({ count: part.count, stats: latencyStats(part.protocol, part.scale, true) }))),
      Total: mergeLatency(parts.map((part) => ({ count: part.count, stats: latencyStats(part.protocol, part.scale, false) }))),
      TotalMeasured: !isMcp,
      BytesMeasured: protocol !== 'McpTcp',
    };
  });
  rows = rows.filter((row) => row.Count > 0);
  const sorters = {
    count: (row) => row.Count,
    errors: (row) => row.ClientErrorCount + row.ServerErrorCount,
    errorRate: (row) => row.ErrorRate,
    p99: (row) => row.Total.P99Ms ?? 0,
    bytes: (row) => row.BytesIn + row.BytesOut,
  };
  const sorter = sorters[params.orderBy] ?? sorters.count;
  rows.sort((a, b) => sorter(b) - sorter(a));
  return { ...envelope(window, mode, scenario, now), Rows: rows.slice(0, Math.min(params.limit, 50)) };
}

function histogramResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  const measure = ['ttfb', 'total', 'requestBytes', 'responseBytes'].includes(params.measure) ? params.measure : 'total';
  const unit = measure === 'ttfb' || measure === 'total' ? 'ms' : 'bytes';
  const groups = accumulate({ ...params, groupBy: 'protocol' }, mode, window, scenario, now);
  const bins = [];
  let total = 0;
  // Log-linear bins: four per octave, from 1 µs (or 16 bytes) up.
  const start = unit === 'ms' ? 0.001 : 16;
  const octaves = unit === 'ms' ? 24 : 22;
  for (let index = 0; index < octaves * 4; index += 1) {
    const lower = start * 2 ** (index / 4);
    const upper = start * 2 ** ((index + 1) / 4);
    let count = 0;
    for (const [protocol, buckets] of groups) {
      const n = [...buckets.values()].reduce((sum, entry) => sum + entry.count, 0);
      const center = unit === 'ms'
        ? BASE_LATENCY[protocol] * (measure === 'ttfb' ? TTFB_SHARE[protocol] : 1)
        : measure === 'requestBytes' ? BYTES_IN[protocol] : BYTES_OUT[protocol];
      const z = (Math.log2((lower + upper) / 2) - Math.log2(center)) / 0.9;
      count += Math.round(n * 0.25 * Math.exp(-0.5 * z * z) * 0.44);
    }
    if (count > 0) bins.push({ LowerBound: lower, UpperBound: upper, Count: count });
    total += count;
  }
  return { ...envelope(window, mode, scenario, now), Measure: measure, Unit: unit, Count: total, Bins: bins.slice(0, 120) };
}

const MEMORY_ONLY = new Set(['MemoryLimitBytes', 'MemoryUsedBytes', 'MemoryRssBytes', 'KeyspaceHits', 'KeyspaceMisses', 'EvictedKeys', 'ExpiredKeys', 'ExpiredFields', 'OomRejections']);
const DURABLE_ONLY = new Set(['DiskTotalBytes', 'DiskFreeBytes', 'DatabaseBytes', 'CacheHits', 'CacheMisses', 'CacheEvictions', 'ExpirySwept', 'ExpiredOnRead']);
const COUNTERS = new Set([
  'ConnectionsOpened', 'ConnectionsClosed', 'MultipartInitiated', 'MultipartCompleted', 'MultipartAborted', 'MultipartExpired',
  'KeyspaceHits', 'KeyspaceMisses', 'EvictedKeys', 'ExpiredKeys', 'ExpiredFields', 'OomRejections', 'CacheHits', 'CacheMisses',
  'CacheEvictions', 'ExpirySwept', 'ExpiredOnRead',
]);

/** The dimensions a gauge is split by for a groupBy, with a weight each. */
function gaugeDimensions(metric, groupBy, mode) {
  if (groupBy === 'protocol' && metric.startsWith('Connections')) {
    return [['Resp', 0.58], ['Rest', 0.14], ['Websocket', 0.12], ['S3', 0.07], ['McpHttp', 0.03], ['McpTcp', 0.02], ['Nfs', 0.02], ['Smb', 0.02]];
  }
  if (groupBy === 'container') {
    const kept = MOCK_CONTAINERS.slice(0, 8).map((name, index) => [name, CONTAINER_WEIGHTS[index]]);
    return [...kept, [OTHER_GROUP, 0.03]];
  }
  if (groupBy === 'valueType') return VALUE_TYPES.map((type, index) => [type, [0.48, 0.2, 0.1, 0.08, 0.06, 0.05, 0.03][index]]);
  if (groupBy === 'node') return nodesFor(mode).map((node) => [node, 1]);
  return [['', 1]];
}

/** The level (or per-sample delta) of a gauge at a bucket. */
function gaugeLevel(metric, bucketMs, now) {
  const days = (bucketMs - (now - 30 * 86_400_000)) / 86_400_000;
  const growth = 1 + Math.max(0, days) * 0.012;
  const d = diurnal(bucketMs);
  switch (metric) {
    case 'Connections': return 140 * d;
    case 'ConnectionsPeak': return 190 * d;
    case 'ConnectionsOpened': return 9 * d;
    case 'ConnectionsClosed': return 8.6 * d;
    case 'WebsocketSubscriptions': return 24 * d;
    case 'MultipartUploadsActive': return 6 + 5 * d;
    case 'MultipartStagedBytes': return (6 + 5 * d) * 38_000_000;
    case 'MultipartInitiated': return 1.4 * d;
    case 'MultipartCompleted': return 1.2 * d;
    case 'MultipartAborted': return 0.12 * d;
    case 'MultipartExpired': return 0.04;
    case 'ContainerCount': return Math.round(10 + days / 6);
    case 'ObjectCount': return 1_250_000 * growth;
    case 'ContainerObjects': return 1_250_000 * growth;
    case 'ContainerBytes': return 41_000_000_000 * growth;
    case 'KeysByType': return 1_250_000 * growth;
    case 'DiskTotalBytes': return 500_000_000_000;
    case 'DiskFreeBytes': return 500_000_000_000 - 61_000_000_000 * growth;
    case 'DatabaseBytes': return 2_400_000_000 * growth;
    case 'MemoryLimitBytes': return 4_294_967_296;
    case 'MemoryUsedBytes': return 2_300_000_000 * growth * (0.97 + 0.03 * d);
    case 'MemoryRssBytes': return 2_750_000_000 * growth;
    case 'KeyspaceHits': return 2_600 * d;
    case 'KeyspaceMisses': return 310 * d;
    case 'EvictedKeys': return 4 * d;
    case 'ExpiredKeys': return 38 * d;
    case 'ExpiredFields': return 6 * d;
    case 'OomRejections': return d > 1.5 ? 2 : 0;
    case 'CacheHits': return 1_900 * d;
    case 'CacheMisses': return 420 * d;
    case 'CacheEvictions': return 22 * d;
    case 'ExpirySwept': return 30 * d;
    case 'ExpiredOnRead': return 5 * d;
    default: return 0;
  }
}

function gaugesResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  const keepNode = (node) => !params.node || node === params.node;
  const metrics = params.metric.split(',').map((entry) => entry.trim()).filter(Boolean);
  const series = [];
  // A short stretch with no readings a third of the way in: a restart, drawn as a gap.
  const gapStart = window.buckets[Math.floor(window.buckets.length / 3)];
  const gapEnd = window.buckets[Math.min(window.buckets.length - 1, Math.floor(window.buckets.length / 3) + 2)];
  for (const metric of metrics) {
    if ((mode === 'Durable' && MEMORY_ONLY.has(metric)) || (mode === 'Memory' && DURABLE_ONLY.has(metric))) continue;
    const perNode = params.groupBy === 'node';
    let dimensions = perNode ? nodesFor(mode).filter(keepNode).map((node) => [node, 1]) : gaugeDimensions(metric, params.groupBy, mode);
    if (!perNode && params.groupBy === 'container' && params.container) {
      const found = dimensions.find(([name]) => name === params.container);
      dimensions = [[params.container, found ? found[1] : 0.01]];
    }
    // A node filter on a node-scoped gauge leaves that node's share.
    const nodeShare = !perNode && params.node && mode === 'Durable' && !CLUSTER_GAUGES.has(metric) ? 1 / nodesFor(mode).length : 1;
    for (const [dimension, weight] of dimensions) {
      const points = window.buckets.map((bucketMs) => {
        const stopped = perNode && dimension === NOT_LIVE && bucketMs > now - NOT_LIVE_FOR_MS;
        const gap = stopped || scenario === 'empty' || scenario === 'disabled' || (bucketMs >= gapStart && bucketMs <= gapEnd && window.buckets.length > 6);
        const samples = gap ? 0 : bucketMs === window.openBucket ? 1 : Math.max(1, window.bucket);
        if (samples === 0) {
          return { BucketStartUtc: new Date(bucketMs).toISOString(), Last: null, Min: null, Max: null, Average: null, SampleCount: 0 };
        }
        const level = gaugeLevel(metric, bucketMs, now) * weight * nodeShare * (perNode ? NODE_DISK[dimension] ?? 1 : 1) * (0.92 + 0.16 * noise(`${metric}|${dimension}|${bucketMs}`));
        const value = COUNTERS.has(metric) ? level : Math.round(level);
        return {
          BucketStartUtc: new Date(bucketMs).toISOString(),
          Last: Math.round(value),
          Min: Math.round(value * (COUNTERS.has(metric) ? 0.4 : 0.9)),
          Max: Math.round(value * (COUNTERS.has(metric) ? 2.2 : 1.12)),
          Average: value,
          Sum: value * samples,
          SampleCount: samples,
        };
      });
      const containerDimension = params.groupBy === 'container' && !perNode;
      series.push({
        Metric: metric,
        Dimension: dimension || null,
        NodeId: perNode ? dimension : null,
        ContainerId: containerDimension && dimension !== OTHER_GROUP ? `ctr-${dimension}` : null,
        ContainerName: containerDimension ? dimension : null,
        Points: points,
      });
    }
  }
  const capacity = metrics.some((metric) => ['DiskFreeBytes', 'DatabaseBytes', 'MemoryUsedBytes', 'ContainerBytes'].includes(metric));
  const response = { ...envelope(window, mode, scenario, now), Series: series };
  if (capacity) {
    response.Projection = scenario === 'empty' || scenario === 'disabled'
      ? null
      : { GrowthBytesPerDay: mode === 'Memory' ? 27_600_000 : 730_000_000, ProjectedFullUtc: new Date(now + (mode === 'Memory' ? 71 : 604) * 86_400_000).toISOString() };
  }
  return response;
}

function liveResponse(params, mode, scenario, now) {
  const window = windowOf({ ...params, range: 'hour' }, now);
  const maxUploads = Math.min(100, Math.max(1, Number(params.maxUploads) || 20));
  const empty = scenario === 'empty' || scenario === 'disabled';
  const connections = [];
  for (const node of nodesFor(mode)) {
    for (const [protocol, share] of [['Resp', 0.58], ['Rest', 0.14], ['Websocket', 0.12], ['S3', 0.07], ['McpHttp', 0.03], ['McpTcp', 0.02], ['Nfs', 0.02], ['Smb', 0.02]]) {
      const current = empty ? 0 : Math.round(150 * share * (0.7 + 0.6 * noise(`${node}|${protocol}`)));
      connections.push({ Protocol: protocol, NodeId: node, Current: current, PeakLastHour: Math.round(current * 1.4) });
    }
  }
  const uploads = empty ? [] : Array.from({ length: 7 }, (_, index) => ({
    UploadId: `upl-${(index + 1).toString().padStart(4, '0')}-${Math.floor(noise(`u${index}`) * 1e8).toString(16)}`,
    ContainerName: MOCK_CONTAINERS[index % 4],
    Key: index === 5 ? null : `videos/2026/12/clip-${index + 1}.mp4`,
    KeyBase64: index === 5 ? 'AAECAwQF/w==' : null,
    InitiatedUtc: new Date(now - (index + 1) * 2_100_000).toISOString(),
    ExpiresUtc: new Date(now + (7 * 86_400_000) - (index + 1) * 2_100_000).toISOString(),
    PartCount: 3 + index * 2,
    StagedBytes: (3 + index * 2) * 8_388_608,
  }));
  const { Mode, Nodes } = envelope(window, mode, scenario, now);
  return {
    Mode,
    Nodes,
    AsOfUtc: new Date(now).toISOString(),
    RequestHistoryBytes: mode === 'Memory' ? (empty ? 0 : 3_400_000) : null,
    AnalyticsBytes: mode === 'Memory' ? 18_400_000 : null,
    Connections: connections,
    WebsocketSubscriptions: empty ? 0 : 23,
    RespClients: empty ? [] : [
      { Client: 'redis-py', Connections: 41, CommandsPerSecond: 312.5 },
      { Client: 'go-redis', Connections: 26, CommandsPerSecond: 188.1 },
      { Client: 'Jedis', Connections: 9, CommandsPerSecond: 42.7 },
      { Client: 'unknown', Connections: 4, CommandsPerSecond: 1.2 },
    ],
    MultipartUploads: uploads.slice(0, maxUploads),
    MultipartUploadCount: uploads.length,
    Capacity: {
      DiskTotalBytes: mode === 'Durable' ? 500_000_000_000 : null,
      DiskFreeBytes: mode === 'Durable' ? 421_000_000_000 : null,
      DatabaseBytes: mode === 'Durable' ? 2_900_000_000 : null,
      MemoryLimitBytes: mode === 'Memory' ? 4_294_967_296 : null,
      MemoryUsedBytes: mode === 'Memory' ? 2_680_000_000 : null,
      LogicalBytes: empty ? 0 : 52_300_000_000,
      ContainerCount: empty ? 0 : 15,
      ObjectCount: empty ? 0 : 1_694_221,
    },
  };
}

function slowRequestsResponse(params, mode, scenario, now) {
  const empty = scenario === 'empty' || scenario === 'disabled';
  const nodes = nodesFor(mode);
  // A pool of candidates, filtered exactly as the server filters (protocol, operation, container, node).
  const pool = empty ? [] : Array.from({ length: 72 }, (_, index) => {
    const protocol = PROTOCOLS[index % PROTOCOLS.length];
    const operation = MOCK_OPERATIONS[protocol][Math.floor(index / PROTOCOLS.length) % MOCK_OPERATIONS[protocol].length];
    const total = 120 + noise(`slow${index}`) * 2400;
    return {
      Id: `slow-${index + 1}`,
      NodeId: nodes[index % nodes.length],
      CreatedUtc: new Date(now - index * 410_000).toISOString(),
      Protocol: protocol,
      Operation: operation,
      ContainerName: MOCK_CONTAINERS[index % 5],
      ContainerId: `ctr-${MOCK_CONTAINERS[index % 5]}`,
      Key: index === 3 ? '' : `orders/${1000 + index}`,
      KeyBase64: null,
      StatusClass: index === 4 ? 'ServerError' : index === 7 ? 'ClientError' : 'Success',
      StatusCode: index === 4 ? 503 : index === 7 ? 409 : 200,
      TtfbMs: total * 0.6,
      TotalMs: total,
      BytesIn: Math.round(noise(`in${index}`) * 900_000),
      BytesOut: Math.round(noise(`out${index}`) * 4_000_000),
      Client: ['redis-py', 'curl', 'PepperX.Sdk', null][index % 4],
    };
  });
  const entries = pool
    .filter((entry) => !params.protocols.length || params.protocols.includes(entry.Protocol))
    .filter((entry) => !params.operations.length || params.operations.some((wanted) => wanted.toLowerCase() === entry.Operation.toLowerCase()))
    .filter((entry) => !params.container || entry.ContainerName === params.container)
    .filter((entry) => !params.node || entry.NodeId === params.node)
    .sort((a, b) => b.TotalMs - a.TotalMs)
    .slice(0, Math.min(params.limit, 50));
  return { ...envelope(windowOf(params, now), mode, scenario, now), Entries: entries };
}

function topKeysResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  const base = { ...envelope(window, mode, scenario, now), SampleRate: 100 };
  const empty = scenario === 'empty' || scenario === 'disabled';
  if (scenario === 'nokeys') return { ...base, Applicable: false, Keys: [] };
  const containers = params.container ? [params.container] : MOCK_CONTAINERS.slice(0, 4);
  // Keys touched by the protocols and operations the filters keep, counted from those requests only.
  const selected = cells(params, mode);
  const share = selected.length ? selected.reduce((sum, cell) => sum + cell.weight * BASE_RATE[cell.protocol], 0) / cells({ ...params, protocols: [], operations: [], node: '', container: params.container }, mode).reduce((sum, cell) => sum + cell.weight * BASE_RATE[cell.protocol], 0) : 0;
  const prefix = params.protocols.length === 1 ? `${params.protocols[0].toLowerCase()}:` : '';
  const count = Math.min(params.limit, 20);
  const keys = empty || share === 0 ? [] : Array.from({ length: count }, (_, index) => ({
    ContainerName: containers[index % containers.length],
    ContainerId: `ctr-${containers[index % containers.length]}`,
    Key: index === 6 ? null : `${prefix}session:${(48213 + index * 7).toString(16)}`,
    KeyBase64: index === 6 ? '3q2+7w==' : null,
    EstimatedCount: Math.max(1, Math.round((84_000 * share) / (index + 1))),
    ErrorBound: Math.max(1, Math.round((310 * share) / (index + 1))),
  }));
  return { ...base, Applicable: true, Keys: keys };
}

function catalogResponse(params, mode, scenario, now) {
  const window = windowOf(params, now);
  const empty = scenario === 'empty' || scenario === 'disabled';
  return {
    ...envelope(window, mode, scenario, now),
    Enabled: scenario !== 'disabled',
    Protocols: PROTOCOLS,
    Operations: empty
      ? []
      : PROTOCOLS.flatMap((protocol) => MOCK_OPERATIONS[protocol].map((operation, index) => ({
        Protocol: protocol,
        Operation: operation,
        Count: Math.round(BASE_RATE[protocol] * 1440 * (OPERATION_WEIGHTS[index] ?? 0.02)),
      }))),
    Containers: MOCK_CONTAINERS.map((name) => ({ Id: `ctr-${name}`, Name: name })),
    Nodes: nodesFor(mode).map((id) => ({ Id: id, Name: NODE_NAMES[id] ?? id, Live: id !== NOT_LIVE })),
    Tiers: [
      { BucketMinutes: 1, RetentionHours: 26, OldestBucketUtc: new Date(now - 26 * 3_600_000).toISOString() },
      { BucketMinutes: 15, RetentionHours: 192, OldestBucketUtc: new Date(now - 8 * 86_400_000).toISOString() },
      { BucketMinutes: 60, RetentionHours: 840, OldestBucketUtc: new Date(now - 35 * 86_400_000).toISOString() },
      { BucketMinutes: 360, RetentionHours: 2160, OldestBucketUtc: new Date(now - 90 * 86_400_000).toISOString() },
    ],
    StoredBytes: 18_400_000,
    MaxBytes: mode === 'Memory' ? 67_108_864 : null,
    SeriesCount: 212,
    OverflowedSeries: 0,
    Settings: { ...MOCK_SETTINGS, Enabled: scenario !== 'disabled' },
  };
}

/** `AnalyticsSettingsView` with the M25.8 defaults. */
export const MOCK_SETTINGS = {
  Enabled: true,
  FlushIntervalSeconds: 15,
  SampleIntervalSeconds: 60,
  MinuteRetentionHours: 26,
  QuarterHourRetentionDays: 8,
  HourRetentionDays: 35,
  SixHourRetentionDays: 90,
  MemoryMaxBytes: 67108864,
  MaxSeries: 2000,
  MaxContainers: 500,
  RecorderStripes: 0,
  ExcludePaths: ['/v1.0/admin/analytics*'],
  SlowRequestThresholdMs: 100,
  SlowRequestMaxPerMinute: 60,
  SlowRequestRetentionDays: 7,
  CaptureKeys: true,
  KeySampleRate: 100,
  TopKeysPerContainer: 32,
  CaptureClients: true,
};

/**
 * Answer one analytics request. `path` includes the query string, as `ApiClient` builds it. Returns
 * `{ status, body }`; a `400` uses the server's error shape.
 */
export function mockAnalyticsResponse(method, path, { mode = 'Durable', scenario = 'data', now = Date.now() } = {}) {
  const [route, search = ''] = String(path).split('?');
  const query = new URLSearchParams(search);
  const params = parseQuery(query);
  const sub = route.replace(/^\/v1\.0\/admin\/analytics\/?/, '');

  if (query.get('range') && (query.get('fromUtc') || query.get('toUtc'))) {
    return { status: 400, body: { Error: 'BadRequest', Message: 'Use range or fromUtc and toUtc, not both.' } };
  }
  if (method === 'DELETE' && sub === '') {
    if (query.get('confirm') !== 'true') return { status: 400, body: { Error: 'BadRequest', Message: 'Pass confirm=true to clear analytics.' } };
    return { status: 200, body: { DeletedRows: 48213 } };
  }
  if (method !== 'GET') return { status: 404, body: { Error: 'NotFound', Message: 'No matching route.' } };

  switch (sub) {
    case 'series': return { status: 200, body: seriesResponse(params, mode, scenario, now) };
    case 'breakdown': return { status: 200, body: breakdownResponse(params, mode, scenario, now) };
    case 'histogram': return { status: 200, body: histogramResponse(params, mode, scenario, now) };
    case 'gauges':
      // Clarification 22: gauges have no protocol or operation; asking for one is a 400.
      if (params.protocols.length || params.operations.length) {
        return { status: 400, body: { Error: 'BadRequest', Message: 'Gauges accept only the container and node filters.' } };
      }
      return { status: 200, body: gaugesResponse(params, mode, scenario, now) };
    case 'live': return { status: 200, body: liveResponse(params, mode, scenario, now) };
    case 'slow-requests': return { status: 200, body: slowRequestsResponse(params, mode, scenario, now) };
    case 'top-keys': return { status: 200, body: topKeysResponse(params, mode, scenario, now) };
    case 'catalog': return { status: 200, body: catalogResponse(params, mode, scenario, now) };
    default: return { status: 404, body: { Error: 'NotFound', Message: 'No matching route.' } };
  }
}
