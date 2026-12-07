/**
 * Compile-time checks for the analytics (M25) types. Run with `npm run typecheck`; nothing here executes.
 */

import type {
  AnalyticsBreakdownResponse,
  AnalyticsCatalog,
  AnalyticsGauge,
  AnalyticsGaugeResponse,
  AnalyticsHistogramResponse,
  AnalyticsKeyFields,
  AnalyticsLiveResponse,
  AnalyticsQuery,
  AnalyticsRequest,
  AnalyticsResetResult,
  AnalyticsSeriesResponse,
  AnalyticsSettings,
  AnalyticsSlowRequestPage,
  AnalyticsTopKeysResponse,
  AnalyticsWindow,
  PepperXClient,
  PepperXWebsocketClient,
  ServerSettings,
  SettingsUpdateRequest,
} from '../src/index.js';

declare const rest: PepperXClient;
declare const ws: PepperXWebsocketClient;

const query: AnalyticsQuery = { range: 'day', protocols: ['Resp'], groupBy: 'commandFamily', latency: 'ttfb', excludeBlocking: true };
const request: AnalyticsRequest = { view: 'Gauges', gauges: ['Connections', 'DiskFreeBytes'], query };
const gauge: AnalyticsGauge = 'MultipartCompleted';

export async function check(): Promise<void> {
  const series: AnalyticsSeriesResponse = await rest.analyticsSeries('latency', query);
  const window: AnalyticsWindow = series;
  const breakdown: AnalyticsBreakdownResponse = await rest.analyticsBreakdown('statusCode', query, 'errorRate', 10);
  const histogram: AnalyticsHistogramResponse = await rest.analyticsHistogram('responseBytes');
  const gauges: AnalyticsGaugeResponse = await rest.analyticsGauges([gauge], query);
  const live: AnalyticsLiveResponse = await rest.analyticsLive(5);
  const slow: AnalyticsSlowRequestPage = await rest.analyticsSlowRequests(10, query);
  const top: AnalyticsTopKeysResponse = await rest.analyticsTopKeys('cache', 20, query);
  const catalog: AnalyticsCatalog = await rest.analyticsCatalog(query);
  const reset: AnalyticsResetResult = await rest.resetAnalytics(true);
  const key: AnalyticsKeyFields = top.keys[0];
  const bytes: Uint8Array | null = key.keyBytes;
  const settings: AnalyticsSettings = (await rest.readSettings()).analytics;
  const update: SettingsUpdateRequest = { analyticsCaptureKeys: false, analyticsExcludePaths: ['/x'] };
  const read: ServerSettings = await rest.updateSettings(update);
  const overWs: AnalyticsSeriesResponse = await ws.analyticsSeries('requests');
  const wsCatalog: AnalyticsCatalog = await ws.analyticsCatalog();
  void [window, breakdown, histogram, gauges, live, slow, catalog, reset, bytes, settings, read, overWs, wsCatalog, request];

  // @ts-expect-error: reset is REST only
  await ws.resetAnalytics(true);
  // @ts-expect-error: ranges are lower case on the wire
  const bad: AnalyticsQuery = { range: 'Day' };
  void bad;
}
