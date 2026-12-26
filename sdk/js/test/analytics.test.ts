/**
 * Analytics (M25) tests.
 *
 * The unit tests need no node: they check request building and response parsing against the contract
 * fixtures in `sdk/fixtures/analytics`, through an injected fetch and an in-process WebSocket server.
 * The live tests (T-SDK-JS-61 to 72) run against `PEPPERX_URL` and skip until that node answers
 * `GET /v1.0/admin/analytics/catalog`; run them once against a Durable node and once against a Memory node.
 */

import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import WebSocket, { WebSocketServer } from 'ws';

import {
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  analyticsParams,
  analyticsPath,
  analyticsWebsocketBody,
  toAnalyticsBreakdown,
  toAnalyticsCatalog,
  toAnalyticsGauges,
  toAnalyticsHistogram,
  toAnalyticsLive,
  toAnalyticsSeries,
  toAnalyticsSlowRequests,
  toAnalyticsTopKeys,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';
import { settingsUpdateToWire, toServerSettings } from '../src/mappers.js';
import { liveClient, liveWs, probeLive } from './live.js';

const FIXTURES = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures', 'analytics');

function fixture(name: string): any {
  return JSON.parse(readFileSync(join(FIXTURES, name), 'utf8'));
}

const ROUTE_FIXTURES: Record<string, string> = {
  '/v1.0/admin/analytics/series': 'series-requests.json',
  '/v1.0/admin/analytics/breakdown': 'breakdown-operation.json',
  '/v1.0/admin/analytics/histogram': 'histogram.json',
  '/v1.0/admin/analytics/gauges': 'gauges.json',
  '/v1.0/admin/analytics/live': 'live.json',
  '/v1.0/admin/analytics/slow-requests': 'slow-requests.json',
  '/v1.0/admin/analytics/top-keys': 'top-keys.json',
  '/v1.0/admin/analytics/catalog': 'catalog.json',
};
const VIEW_FIXTURES: Record<string, string> = {
  Series: 'series-requests.json',
  Breakdown: 'breakdown-operation.json',
  Histogram: 'histogram.json',
  Gauges: 'gauges.json',
  Live: 'live.json',
  SlowRequests: 'slow-requests.json',
  TopKeys: 'top-keys.json',
  Catalog: 'catalog.json',
};

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });
}

function fixtureFetch(seen: string[]): typeof fetch {
  return (async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input));
    const method = init?.method ?? 'GET';
    seen.push(`${method} ${url.pathname}${url.search}`);
    if (method === 'DELETE') {
      return url.searchParams.get('confirm') === 'true'
        ? json(fixture('reset.json'))
        : json(fixture('error-confirmation-required.json'), 400);
    }
    if (url.searchParams.has('range') && url.searchParams.has('fromUtc')) {
      return json(fixture('error-range-and-window.json'), 400);
    }
    const name = ROUTE_FIXTURES[url.pathname];
    return name ? json(fixture(name)) : json({ Error: 'NotFound', Message: 'no route', StatusCode: 404 }, 404);
  }) as typeof fetch;
}

const hex = (bytes: Uint8Array | null): string => Array.from(bytes ?? []).map((b) => b.toString(16).padStart(2, '0')).join('');

describe('analytics request building', () => {
  it('renders each view with the contract names and casing', () => {
    expect(
      analyticsPath({
        view: 'Series',
        metric: 'latency',
        query: {
          range: 'day',
          protocols: ['Resp', 'McpHttp'],
          operations: ['GET', 'CONFIG|GET'],
          statusClass: 'ClientError',
          groupBy: 'commandFamily',
          top: 5,
          latency: 'ttfb',
          excludeBlocking: false,
        },
      }),
    ).toBe(
      '/v1.0/admin/analytics/series?metric=latency&range=day&protocol=Resp,McpHttp&operation=GET,CONFIG%7CGET' +
        '&statusClass=ClientError&groupBy=commandFamily&top=5&latency=ttfb&excludeBlocking=false',
    );
    expect(
      analyticsParams({
        view: 'Catalog',
        query: {
          fromUtc: new Date(Date.UTC(2026, 11, 6, 10)),
          toUtc: '2026-12-06T11:00:00Z',
          bucketMinutes: 15,
          container: 'cache',
          node: 'node-a',
        },
      }),
    ).toEqual([
      ['fromUtc', '2026-12-06T10:00:00.000Z'],
      ['toUtc', '2026-12-06T11:00:00Z'],
      ['bucketMinutes', '15'],
      ['container', 'cache'],
      ['node', 'node-a'],
    ]);
    expect(analyticsPath({ view: 'Breakdown', query: { groupBy: 'statusCode' }, orderBy: 'p99', limit: 50 })).toBe(
      '/v1.0/admin/analytics/breakdown?groupBy=statusCode&orderBy=p99&limit=50',
    );
    expect(analyticsPath({ view: 'Gauges', gauges: ['DiskFreeBytes', 'KeysByType'], query: { range: 'month', groupBy: 'valueType' } })).toBe(
      '/v1.0/admin/analytics/gauges?metric=DiskFreeBytes,KeysByType&range=month&groupBy=valueType',
    );
    expect(analyticsPath({ view: 'Histogram', measure: 'requestBytes' })).toBe('/v1.0/admin/analytics/histogram?measure=requestBytes');
    expect(analyticsPath({ view: 'Live', maxUploads: 10 })).toBe('/v1.0/admin/analytics/live?maxUploads=10');
    expect(analyticsPath({ view: 'TopKeys' })).toBe('/v1.0/admin/analytics/top-keys');
  });

  it('builds the WebSocket body with PascalCase names and typed values', () => {
    expect(
      analyticsWebsocketBody({
        view: 'Series',
        metric: 'requests',
        query: { range: 'hour', top: 3, excludeBlocking: true, groupBy: 'protocol', protocols: ['Rest'] },
      }),
    ).toEqual({ View: 'Series', Metric: 'requests', Range: 'hour', Protocol: 'Rest', GroupBy: 'protocol', Top: 3, ExcludeBlocking: true });
  });
});

describe('analytics REST client', () => {
  it('hits every route and parses the fixtures', async () => {
    const seen: string[] = [];
    const client = new PepperXClient('http://test', { fetch: fixtureFetch(seen) });
    const hour = { range: 'hour', groupBy: 'protocol' } as const;

    expect((await client.analyticsSeries('requests', hour)).series.length).toBe(3);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/series?metric=requests&range=hour&groupBy=protocol');
    expect((await client.analyticsBreakdown('operation', hour, 'count', 20)).rows[0].operation).toBe('GET');
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/breakdown?range=hour&groupBy=operation&orderBy=count&limit=20');
    expect(hour.groupBy).toBe('protocol');
    expect((await client.analyticsHistogram('total')).count).toBe(1003);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/histogram?measure=total');
    expect((await client.analyticsGauges(['Connections', 'DatabaseBytes'], { range: 'month' })).series.length).toBe(2);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/gauges?metric=Connections,DatabaseBytes&range=month');
    await expect(client.analyticsGauges([])).rejects.toThrow(/at least one gauge/);
    expect((await client.analyticsLive(5)).multipartUploadCount).toBe(2);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/live?maxUploads=5');
    expect((await client.analyticsSlowRequests(100)).entries.length).toBe(2);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/slow-requests?limit=100');
    expect((await client.analyticsTopKeys('cache', 20)).keys.length).toBe(3);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/top-keys?container=cache&limit=20');
    expect((await client.analyticsCatalog()).enabled).toBe(true);
    expect(seen.at(-1)).toBe('GET /v1.0/admin/analytics/catalog');

    expect((await client.resetAnalytics(true)).deletedRows).toBe(4821);
    expect(seen.at(-1)).toBe('DELETE /v1.0/admin/analytics?confirm=true');
    const unconfirmed = await client.resetAnalytics(false).catch((e: unknown) => e);
    expect(unconfirmed).toBeInstanceOf(PepperXError);
    expect((unconfirmed as PepperXError).statusCode).toBe(400);
    expect(seen.at(-1)).toBe('DELETE /v1.0/admin/analytics');

    const now = new Date();
    const both = await client
      .analyticsSeries('requests', { range: 'day', fromUtc: new Date(now.getTime() - 3600000), toUtc: now })
      .catch((e: unknown) => e);
    expect((both as PepperXError).statusCode).toBe(400);
    expect((both as PepperXError).errorType).toBe('BadRequest');
  });
});

describe('analytics models', () => {
  it('maps series, open and empty buckets, and summaries', () => {
    const series = toAnalyticsSeries(fixture('series-requests.json'));
    expect([series.mode, series.metric, series.latency, series.resolution, series.bucketMinutes, series.partial]).toEqual([
      'Durable',
      'requests',
      'total',
      'Minute',
      1,
      false,
    ]);
    expect(series.fromUtc?.toISOString()).toBe('2026-12-06T10:00:00.000Z');
    expect(series.nodes.map((n) => n.nodeId)).toEqual(['node-a', 'node-b']);
    expect([series.totals.count, series.totals.ttfbP99Ms, series.totals.totalMaxMs]).toEqual([12345, 2.4, 48.2]);
    const resp = series.series[0];
    expect([resp.protocol, resp.operation, resp.statusClass]).toEqual(['Resp', null, null]);
    expect([resp.points[0].count, resp.points[0].clientErrorCount, resp.points[0].open, resp.points[1].open]).toEqual([2400, 10, false, true]);
    expect(resp.points[0].p99Ms).toBeNull();
    expect([series.series[2].name, series.series[2].protocol]).toEqual(['(other)', null]);

    const latency = toAnalyticsSeries(fixture('series-latency.json'));
    expect([latency.resolution, latency.latency]).toEqual(['QuarterHour', 'ttfb']);
    expect([latency.series[0].points[0].p99Ms, latency.series[0].points[0].p999Ms]).toEqual([2.4, 9.8]);
    expect([latency.series[0].points[1].averageMs, latency.series[0].points[1].maxMs]).toEqual([null, null]);
  });

  it('maps breakdowns, histograms, gauges, and projections', () => {
    const breakdown = toAnalyticsBreakdown(fixture('breakdown-operation.json'));
    const get = breakdown.rows[0];
    expect([get.protocol, get.sharePercent, get.requestBytesP95, get.ttfb?.p99Ms, get.total?.maxMs]).toEqual(['Resp', 64.8, 16, 0.9, 9]);
    expect([get.totalMeasured, get.bytesMeasured]).toEqual([true, true]);
    expect([breakdown.rows[1].protocol, breakdown.rows[1].totalMeasured, breakdown.rows[1].bytesMeasured]).toEqual(['McpHttp', false, false]);
    const codes = toAnalyticsBreakdown(fixture('breakdown-status-code.json'));
    expect([codes.rows[0].value, codes.rows[0].count, codes.rows[0].ttfb]).toEqual(['404', 42, null]);
    expect(codes.rows.map((r) => r.value)).toEqual(['404', '409', '412', '304']);

    // S3 error kinds (S24.5): rows carry SuccessCount and ContainerId, the response BucketSeconds.
    const kinds = toAnalyticsBreakdown(fixture('breakdown-error-kind.json'));
    expect(kinds.rows.map((r) => r.value)).toEqual(['PreconditionFailed', 'AccessControlListNotSupported', 'InvalidPartNumber']);
    expect([kinds.rows[0].count, kinds.rows[0].clientErrorCount, kinds.rows[0].successCount, kinds.rows[0].containerId]).toEqual([3, 3, 0, null]);
    expect([kinds.bucketMinutes, kinds.mode]).toEqual([15, 'Memory']);

    const histogram = toAnalyticsHistogram(fixture('histogram.json'));
    expect([histogram.measure, histogram.unit, histogram.bins.length, histogram.bins[1].lowerBound, histogram.bins[1].count]).toEqual([
      'total',
      'ms',
      4,
      0.256,
      900,
    ]);

    const gauges = toAnalyticsGauges(fixture('gauges.json'));
    expect(gauges.resolution).toBe('SixHour');
    const connections = gauges.series[0];
    expect([connections.metric, connections.dimension, connections.points[0].max, connections.points[1].sampleCount, connections.projection]).toEqual([
      'Connections',
      'Resp',
      20,
      0,
      null,
    ]);
    const database = gauges.series[1];
    expect([database.nodeId, database.points[0].last, database.projection?.growthBytesPerDay]).toEqual([null, 536870912, 10485760.5]);
    expect(database.projection?.projectedFullUtc?.toISOString()).toBe('2027-03-01T00:00:00.000Z');
  });

  it('maps key, keyBase64, and keyBytes on uploads, slow requests, and top keys', () => {
    const live = toAnalyticsLive(fixture('live.json'));
    expect([live.connections[1].protocol, live.connections[0].peakLastHour, live.websocketSubscriptions]).toEqual(['Websocket', 20, 3]);
    expect([live.respClients[0].client, live.respClients[0].commandsPerSecond]).toEqual(['redis-py', 120.5]);
    const [text, binary] = live.multipartUploads;
    expect([text.key, new TextDecoder().decode(text.keyBytes!)]).toEqual(['videos/a.mp4', 'videos/a.mp4']);
    expect([binary.key, hex(binary.keyBytes), binary.expiresUtc]).toEqual([null, 'ff006162', null]);
    expect([live.capacity.diskTotalBytes, live.capacity.memoryLimitBytes, live.capacity.objectCount]).toEqual([1099511627776, null, 120000]);

    const slow = toAnalyticsSlowRequests(fixture('slow-requests.json'));
    const [first, second] = slow.entries;
    expect([first.protocol, first.operation, first.statusClass, first.totalMs, first.client]).toEqual([
      'Rest',
      'GET /v1.0/containers/{container}/object',
      'Success',
      412.7,
      'curl',
    ]);
    expect(first.createdUtc?.toISOString()).toBe('2026-12-06T10:15:02.123Z');
    expect([second.statusClass, hex(second.keyBytes), second.client]).toEqual(['ServerError', '000102', null]);

    const top = toAnalyticsTopKeys(fixture('top-keys.json'));
    expect([top.applicable, top.sampleRate]).toEqual([true, 100]);
    expect([top.keys[0].key, top.keys[0].estimatedCount, top.keys[0].errorBound]).toEqual(['session:42', 5300, 100]);
    expect([top.keys[1].key, hex(top.keys[1].keyBytes)]).toEqual([null, 'ff00']);
    expect([top.keys[2].key, top.keys[2].keyBytes?.length]).toEqual(['', 0]);
    const off = toAnalyticsTopKeys(fixture('top-keys-off.json'));
    expect([off.applicable, off.keys]).toEqual([false, []]);
  });

  it('maps the catalog and the settings block, and serializes the flat update', () => {
    const catalog = toAnalyticsCatalog(fixture('catalog.json'));
    expect([catalog.mode, catalog.enabled, catalog.protocols.length]).toEqual(['Memory', true, 8]);
    // FP14: NFS and SMB are protocols of their own, not unknown ones.
    expect(catalog.protocols.slice(-2)).toEqual(['Nfs', 'Smb']);
    expect(catalog.operations.filter((o) => o.protocol === 'Nfs' || o.protocol === 'Smb').map((o) => o.operation)).toEqual(['READ', 'CREATE']);
    expect([catalog.operations[0].protocol, catalog.operations[0].operation]).toEqual(['Resp', 'GET']);
    const s3Operations = catalog.operations.filter((o) => o.protocol === 'S3').map((o) => o.operation);
    expect(s3Operations).toEqual(
      expect.arrayContaining([
        'ObjectRead',
        'ObjectReadPart',
        'ObjectExists',
        'ObjectExistsPart',
        'ObjectWrite',
        'PostObject',
        'CreateMultipartUpload',
        'UploadPart',
        'GetBucketAcl',
        'GetObjectAcl',
        'GetBucketOwnershipControls',
      ]),
    );
    expect(catalog.containers).toEqual(['cache', 'media']);
    expect(catalog.tiers.map((t) => t.bucketMinutes)).toEqual([1, 15, 60, 360]);
    expect([catalog.tiers[0].retentionHours, catalog.tiers[2].oldestBucketUtc]).toEqual([26, null]);
    expect([catalog.maxBytes, catalog.seriesCount, catalog.overflowedSeries]).toEqual([67108864, 48, 0]);
    expect([catalog.settings.captureKeys, catalog.settings.excludePaths]).toEqual([true, ['/v1.0/admin/analytics*']]);
    expect(toAnalyticsCatalog({ Containers: [{ Name: 'a' }, { ContainerName: 'b' }, 'c'] }).containers).toEqual(['a', 'b', 'c']);

    const settings = toServerSettings(fixture('settings.json'));
    expect([settings.analytics.flushIntervalSeconds, settings.analytics.memoryMaxBytes]).toEqual([15, 67108864]);
    expect([settings.appliedLive, settings.restartRequired]).toEqual([['Analytics.CaptureKeys'], ['Analytics.RecorderStripes']]);
    const older = toServerSettings({ Mode: 'Durable' });
    expect([older.analytics.enabled, older.analytics.captureKeys, older.analytics.minuteRetentionHours]).toEqual([true, true, 26]);

    expect(
      settingsUpdateToWire({ analyticsCaptureKeys: false, analyticsSlowRequestThresholdMs: 250, analyticsExcludePaths: ['/v1.0/api/health'] }),
    ).toEqual({ AnalyticsCaptureKeys: false, AnalyticsSlowRequestThresholdMs: 250, AnalyticsExcludePaths: ['/v1.0/api/health'] });
  });

  it('reads unknown or numeric enum values as null', () => {
    const series = toAnalyticsSeries({
      Metric: 'REQUESTS',
      Resolution: 'Fortnight',
      Series: [{ Name: 'x', Protocol: 'Gopher', StatusClass: 2, Points: [] }],
    });
    expect([series.metric, series.resolution, series.series[0].protocol, series.series[0].statusClass]).toEqual(['requests', null, null, null]);
  });
});

describe('analytics WebSocket operation', () => {
  let server: WebSocketServer;
  let url = '';
  const received: any[] = [];

  beforeAll(async () => {
    server = new WebSocketServer({ host: '127.0.0.1', port: 0 });
    server.on('connection', (socket) => {
      socket.on('message', (raw) => {
        const request = JSON.parse(String(raw));
        received.push(request);
        const view: string = request.Body?.View ?? 'Catalog';
        socket.send(
          JSON.stringify({ RequestId: request.RequestId, Operation: 'Analytics', Success: true, StatusCode: 200, Result: fixture(VIEW_FIXTURES[view]) }),
        );
      });
    });
    await new Promise<void>((resolve) => server.on('listening', () => resolve()));
    const address = server.address();
    url = `ws://127.0.0.1:${typeof address === 'object' && address ? address.port : 0}/`;
  });

  afterAll(async () => {
    await new Promise<void>((resolve) => server.close(() => resolve()));
  });

  it('sends the Analytics operation and parses each view', async () => {
    const ws = new PepperXWebsocketClient(url, { WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike });
    await ws.connect();
    try {
      expect((await ws.analyticsSeries('throughput', { range: 'week', node: 'node-a' })).series.length).toBe(3);
      expect(received.at(-1).Operation).toBe('Analytics');
      expect(received.at(-1).Body).toEqual({ View: 'Series', Metric: 'throughput', Range: 'week', Node: 'node-a' });
      expect((await ws.analyticsBreakdown('operation')).rows.length).toBe(2);
      expect(received.at(-1).Body.GroupBy).toBe('operation');
      expect((await ws.analyticsHistogram('ttfb')).bins.length).toBe(4);
      expect((await ws.analyticsGauges('Connections')).series.length).toBe(2);
      expect(received.at(-1).Body.Metric).toBe('Connections');
      expect((await ws.analyticsLive(7)).multipartUploadCount).toBe(2);
      expect(received.at(-1).Body.MaxUploads).toBe(7);
      expect((await ws.analyticsSlowRequests()).entries.length).toBe(2);
      expect(hex((await ws.analyticsTopKeys()).keys[1].keyBytes)).toBe('ff00');
      expect((await ws.analyticsCatalog()).enabled).toBe(true);
      expect(received.at(-1).Body).toEqual({ View: 'Catalog' });
    } finally {
      await ws.close();
    }
  });
});

describe('analytics against a node (skips until the server supports M25)', () => {
  const client = liveClient({ timeoutMs: 30000 });
  let supported = false;
  let mode = '';

  beforeAll(async () => {
    try {
      if ((await probeLive(client, 'analytics live tests')) !== null) return;
      await client.analyticsCatalog();
      mode = await client.mode();
      supported = true;
    } catch {
      supported = false;
    }
  });

  it('series for each metric has every bucket and the range picks the tier', async (ctx) => {
    if (!supported) ctx.skip();
    await client.health();
    for (const metric of ['requests', 'errors', 'latency', 'throughput'] as const) {
      const hour = await client.analyticsSeries(metric, { range: 'hour', groupBy: 'protocol' });
      expect([hour.resolution, hour.bucketMinutes]).toEqual(['Minute', 1]);
      for (const s of hour.series) expect(s.points.length).toBeGreaterThanOrEqual(60);
    }
    expect((await client.analyticsSeries('requests', { range: 'month' })).bucketMinutes).toBe(360);
    // A reset discards the whole minute it happens in, so a count right after another suite's reset can be 0;
    // check the filter instead: only REST groups come back.
    const rest = await client.analyticsSeries('requests', { range: 'hour', protocols: ['Rest'], groupBy: 'protocol' });
    for (const s of rest.series) expect(s.protocol).toBe('Rest');
  });

  it('breakdown by operation sums to 100 and status-code rows carry a value', async (ctx) => {
    if (!supported) ctx.skip();
    const rows = (await client.analyticsBreakdown('operation', { range: 'day' }, 'count', 50)).rows;
    // `limit` caps the rows with no `(other)` row (clarification 2), so the shares reach 100 only when it cut none.
    const share = rows.reduce((a, r) => a + r.sharePercent, 0);
    expect(share).toBeLessThan(101);
    if (rows.length > 0 && rows.length < 50) expect(Math.abs(share - 100)).toBeLessThan(1);
    expect((await client.analyticsBreakdown('operation', { range: 'day' }, 'p99', 5)).rows.length).toBeLessThanOrEqual(5);
    for (const r of (await client.analyticsBreakdown('statusCode', { range: 'day' })).rows) expect(r.value).toBeTruthy();
    for (const r of (await client.analyticsBreakdown('errorKind', { range: 'day' })).rows) expect(r.value).toBeTruthy();
    const every = (await client.analyticsSeries('errors', { range: 'day' })).totals.count;
    expect((await client.analyticsSeries('errors', { range: 'day', excludeStatus: [404] })).totals.count).toBeLessThanOrEqual(every);
  });

  it('histograms have at most 120 bins and the right unit', async (ctx) => {
    if (!supported) ctx.skip();
    const total = await client.analyticsHistogram('total', { range: 'day' });
    expect(total.unit).toBe('ms');
    expect(total.bins.length).toBeLessThanOrEqual(120);
    expect((await client.analyticsHistogram('responseBytes')).unit).toBe('bytes');
  });

  it('connection and capacity gauges answer', async (ctx) => {
    if (!supported) ctx.skip();
    const connections = await client.analyticsGauges('Connections', { range: 'hour', groupBy: 'protocol' });
    for (const s of connections.series) expect(s.metric).toBe('Connections');
    await client.analyticsGauges([mode === 'Memory' ? 'MemoryUsedBytes' : 'DatabaseBytes', 'ObjectCount'], { range: 'day' });
  });

  it('live honors maxUploads and reports the capacity fields of the mode', async (ctx) => {
    if (!supported) ctx.skip();
    const live = await client.analyticsLive(10);
    expect(live.multipartUploads.length).toBeLessThanOrEqual(10);
    if (mode === 'Memory') expect(live.capacity.memoryLimitBytes).toBeGreaterThan(0);
    else expect(live.capacity.databaseBytes).toBeGreaterThan(0);
  });

  it('slow requests answer newest first', async (ctx) => {
    if (!supported) ctx.skip();
    const entries = (await client.analyticsSlowRequests(10)).entries;
    expect(entries.length).toBeLessThanOrEqual(10);
    for (let i = 1; i < entries.length; i++) expect(entries[i - 1].createdUtc!.getTime()).toBeGreaterThanOrEqual(entries[i].createdUtc!.getTime());
  });

  it('top keys follow CaptureKeys', async (ctx) => {
    if (!supported) ctx.skip();
    const settings = await client.readSettings();
    const top = await client.analyticsTopKeys(undefined, 20);
    expect(top.applicable).toBe(settings.analytics.captureKeys);
    if (!top.applicable) expect(top.keys).toEqual([]);
    for (const k of top.keys) expect(k.keyBytes).not.toBeNull();
  });

  it('the catalog lists four tiers', async (ctx) => {
    if (!supported) ctx.skip();
    const catalog = await client.analyticsCatalog();
    expect(catalog.tiers.map((t) => t.bucketMinutes)).toEqual([1, 15, 60, 360]);
    if (mode === 'Memory') expect(catalog.maxBytes).toBeGreaterThan(0);
  });

  it('the WebSocket Analytics operation answers with the REST body', async (ctx) => {
    if (!supported) ctx.skip();
    const ws = liveWs({ WebSocketImpl: WebSocket as unknown as new (url: string) => WebSocketLike });
    await ws.connect();
    try {
      expect((await ws.analyticsSeries('requests', { range: 'hour' })).bucketMinutes).toBe(1);
      expect((await ws.analyticsCatalog()).tiers.length).toBe(4);
    } finally {
      await ws.close();
    }
  });

  it('range with a window and an unconfirmed reset are refused with 400', async (ctx) => {
    if (!supported) ctx.skip();
    const now = new Date();
    const both = await client.analyticsSeries('requests', { range: 'day', fromUtc: new Date(now.getTime() - 7200000), toUtc: now }).catch((e) => e);
    expect((both as PepperXError).statusCode).toBe(400);
    const unconfirmed = await client.resetAnalytics(false).catch((e) => e);
    expect((unconfirmed as PepperXError).statusCode).toBe(400);
  });

  it('analytics settings round-trip through the settings API', async (ctx) => {
    if (!supported) ctx.skip();
    const original = (await client.readSettings()).analytics.slowRequestThresholdMs;
    try {
      const updated = await client.updateSettings({ analyticsSlowRequestThresholdMs: original + 1 });
      expect(updated.analytics.slowRequestThresholdMs).toBe(original + 1);
      expect(updated.appliedLive).toContain('Analytics.SlowRequestThresholdMs');
    } finally {
      await client.updateSettings({ analyticsSlowRequestThresholdMs: original });
    }
  });

  it('reset with confirmation clears stored analytics (runs last)', async (ctx) => {
    if (!supported) ctx.skip();
    expect((await client.resetAnalytics(true)).deletedRows).toBeGreaterThanOrEqual(0);
  });
});
